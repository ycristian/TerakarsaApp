// Prompt 102: pelurusan kamera 360 (fisheye plafon) di browser -- 5 potongan lurus dalam satu kotak
// (2 atas + 3 bawah, "Quintile"). WebGL murni, tanpa library.
//
// - Sumber = <video> yang sudah diputar cctvPlayer (satu decoder per kamera). Satu <canvas> disisipkan
//   tepat setelah <video> dan menutupinya; satu tekstur video, lima viewport.
// - Rumus SAMA dengan filter v360 mosaik TV (TerakarsaApp.API/Services/CctvFisheyeFilter.cs):
//     kamera: x kanan gambar, y bawah gambar, z sumbu lensa (ke lantai)
//     depan f = (sin t cos p, sin t sin p, cos t), kanan R = (-sin p, cos p, 0),
//     bawah D = (-cos t cos p, -cos t sin p, sin t)  -> "atas" potongan mengarah ke luar lingkaran
//     sinar = f + sx*tan(hfov/2)*R + sy*tan(vfov/2)*D   (sx kanan, sy bawah)
//     fisheye equidistant: jarak dari pusat = r * theta / (lensFov/2)
//   pan/tilt/fov dalam derajat (lihat TerakarsaApp.Shared/Cctv/CctvFisheyeModels.cs -- bawaan & batas di sana;
//   halaman selalu mengirim pengaturan lengkap).
// - Menggambar hanya saat ada frame baru (requestVideoFrameCallback, cadangan requestAnimationFrame) dan
//   berhenti saat video berhenti, kotak tidak terlihat, atau tab disembunyikan.
// - WebGL tidak ada / context hilang -> video bulat asli + teks kecil (kotak tidak pernah hitam).
// - Interaktif (layar penuh Live, Playback, popup Lihat CCTV, Atur 5 arah): klik potongan = memenuhi
//   kotak; seret = menoleh; roda mouse / cubit = zoom (fov 30-110); "Kembali ke 5 arah".
//   Arah hasil seret hanya berlaku sementara (memori halaman ini), kecuali disimpan lewat Atur 5 arah.
window.cctvFisheye = (function () {
    'use strict';

    var FOV_MIN = 30, FOV_MAX = 110, TILT_MIN = 0, TILT_MAX = 90;
    var TOP_ROW = 0.55;          // tinggi baris atas (CctvFisheye.TopRowFraction)
    var GAP_CSS = 2;             // garis pemisah antar potongan (px CSS)
    var DPR_GRID = 1;            // grid 12 kamera: hemat
    var DPR_FULL = 2;            // interaktif / layar penuh
    var MAX_PIXELS = 1920 * 1200 * 2;
    var CLICK_MOVE = 6;          // px; lebih kecil = klik
    var DEG = Math.PI / 180;
    var NOTE_TEXT = 'Tampilan 360 tidak didukung di perangkat ini';

    var items = {};              // videoId -> state
    var memory = {};             // videoId -> { base, views } arah sementara selama halaman terbuka
    var swallowUntil = 0;

    var VS = 'attribute vec2 a;varying vec2 v;void main(){v=a;gl_Position=vec4(a,0.0,1.0);}';
    var FS = [
        '#ifdef GL_FRAGMENT_PRECISION_HIGH',
        'precision highp float;',
        '#else',
        'precision mediump float;',
        '#endif',
        'varying vec2 v;',
        'uniform sampler2D uTex;',
        'uniform vec3 uF; uniform vec3 uR; uniform vec3 uD;',
        'uniform vec2 uTan;',      // tan(hfov/2), tan(vfov/2)
        'uniform vec3 uLens;',     // cx, cy, r
        'uniform float uAsp;',     // lebar/tinggi video
        'uniform float uTmax;',    // setengah sudut lensa (radian)
        'void main(){',
        '  vec3 d = normalize(uF + v.x * uTan.x * uR - v.y * uTan.y * uD);',
        '  float th = acos(clamp(d.z, -1.0, 1.0));',
        '  float h = length(d.xy);',
        '  vec2 dir = h > 1e-6 ? d.xy / h : vec2(0.0);',
        '  float rr = uLens.z * th / uTmax;',
        '  vec2 uv = vec2(uLens.x + rr * dir.x, uLens.y + rr * uAsp * dir.y);',
        '  if (th > uTmax || uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) gl_FragColor = vec4(0.0, 0.0, 0.0, 1.0);',
        '  else gl_FragColor = texture2D(uTex, uv);',
        '}'
    ].join('\n');

    // ---------- matematika arah (sama dengan CctvFisheyeFilter) ----------

    function basis(view) {
        var p = view.pan * DEG, t = view.tilt * DEG;
        var sp = Math.sin(p), cp = Math.cos(p), st = Math.sin(t), ct = Math.cos(t);
        return {
            f: [st * cp, st * sp, ct],
            r: [-sp, cp, 0],
            d: [-ct * cp, -ct * sp, st]
        };
    }

    function clamp(x, a, b) { return Math.min(b, Math.max(a, x)); }
    function normPan(p) { p = p % 360; return p < 0 ? p + 360 : p; }

    function salinCfg(cfg) {
        return {
            cx: +cfg.cx, cy: +cfg.cy, r: +cfg.r, fov: +cfg.fov,
            views: (cfg.views || []).map(function (v) { return { pan: +v.pan, tilt: +v.tilt, fov: +v.fov }; })
        };
    }

    function kunciCfg(cfg) { return JSON.stringify(salinCfg(cfg)); }

    // ---------- WebGL ----------

    function webglSupported() {
        try {
            var c = document.createElement('canvas');
            return !!(window.WebGLRenderingContext && (c.getContext('webgl') || c.getContext('experimental-webgl')));
        } catch (e) { return false; }
    }

    function shader(gl, type, src) {
        var s = gl.createShader(type);
        gl.shaderSource(s, src);
        gl.compileShader(s);
        if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error('shader');
        return s;
    }

    function siapkanGl(st) {
        var opt = { alpha: false, antialias: false, depth: false, stencil: false,
                    preserveDrawingBuffer: false, powerPreference: 'low-power' };
        var gl = st.canvas.getContext('webgl', opt) || st.canvas.getContext('experimental-webgl', opt);
        if (!gl) return false;
        var prog = gl.createProgram();
        gl.attachShader(prog, shader(gl, gl.VERTEX_SHADER, VS));
        gl.attachShader(prog, shader(gl, gl.FRAGMENT_SHADER, FS));
        gl.linkProgram(prog);
        if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) return false;
        gl.useProgram(prog);

        var buf = gl.createBuffer();
        gl.bindBuffer(gl.ARRAY_BUFFER, buf);
        gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
        var loc = gl.getAttribLocation(prog, 'a');
        gl.enableVertexAttribArray(loc);
        gl.vertexAttribPointer(loc, 2, gl.FLOAT, false, 0, 0);

        var tex = gl.createTexture();
        gl.bindTexture(gl.TEXTURE_2D, tex);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
        gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);   // baris atas gambar = t 0 (sama dengan v360)

        st.gl = gl;
        st.u = {};
        ['uTex', 'uF', 'uR', 'uD', 'uTan', 'uLens', 'uAsp', 'uTmax'].forEach(function (n) {
            st.u[n] = gl.getUniformLocation(prog, n);
        });
        gl.uniform1i(st.u.uTex, 0);
        gl.clearColor(0.07, 0.09, 0.11, 1);   // warna garis pemisah
        return true;
    }

    // ---------- tata letak (px canvas) ----------

    function rects(st) {
        var W = st.canvas.width, H = st.canvas.height;
        if (st.focus >= 0) return [{ i: st.focus, x: 0, y: 0, w: W, h: H }];
        var g = Math.max(1, Math.round(GAP_CSS * st.scale));
        var th = Math.round(H * TOP_ROW);
        var by = th + g, bh = Math.max(1, H - by);
        var w2 = Math.floor((W - g) / 2);
        var w3 = Math.floor((W - 2 * g) / 3);
        return [
            { i: 0, x: 0, y: 0, w: w2, h: th },
            { i: 1, x: w2 + g, y: 0, w: W - w2 - g, h: th },
            { i: 2, x: 0, y: by, w: w3, h: bh },
            { i: 3, x: w3 + g, y: by, w: w3, h: bh },
            { i: 4, x: 2 * (w3 + g), y: by, w: W - 2 * (w3 + g), h: bh }
        ];
    }

    function ukur(st) {
        var box = st.box;
        var cw = box.clientWidth, ch = box.clientHeight;
        if (cw <= 0 || ch <= 0) return false;
        var dpr = Math.min(window.devicePixelRatio || 1, st.interactive ? DPR_FULL : DPR_GRID);
        if (cw * ch * dpr * dpr > MAX_PIXELS) dpr = Math.sqrt(MAX_PIXELS / (cw * ch));
        var w = Math.max(1, Math.round(cw * dpr)), h = Math.max(1, Math.round(ch * dpr));
        st.scale = dpr;
        if (st.canvas.width !== w || st.canvas.height !== h) {
            st.canvas.width = w;
            st.canvas.height = h;
        }
        return true;
    }

    // ---------- menggambar ----------

    function gambar(st, upload) {
        var gl = st.gl, v = st.video;
        if (!gl || st.dead || st.lost) return;
        if (!ukur(st)) return;
        if (upload || !st.hasTex) {
            if (v.readyState < 2 || !v.videoWidth) return;
            try {
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGB, gl.RGB, gl.UNSIGNED_BYTE, v);
                st.hasTex = true;
                st.vw = v.videoWidth;
                st.vh = v.videoHeight;
            } catch (e) {
                return;   // frame belum siap / lintas asal -- coba di frame berikutnya
            }
        }
        var H = st.canvas.height;
        gl.viewport(0, 0, st.canvas.width, H);
        gl.clear(gl.COLOR_BUFFER_BIT);

        var cfg = st.cfg;
        gl.uniform3f(st.u.uLens, cfg.cx, cfg.cy, cfg.r);
        gl.uniform1f(st.u.uAsp, st.vh > 0 ? st.vw / st.vh : 1);
        gl.uniform1f(st.u.uTmax, cfg.fov * DEG / 2);

        var rs = rects(st);
        st.lastRects = rs;
        for (var k = 0; k < rs.length; k++) {
            var r = rs[k], view = st.views[r.i];
            if (!view || r.w <= 0 || r.h <= 0) continue;
            var b = basis(view);
            var tx = Math.tan(view.fov * DEG / 2);
            gl.viewport(r.x, H - r.y - r.h, r.w, r.h);
            gl.uniform3f(st.u.uF, b.f[0], b.f[1], b.f[2]);
            gl.uniform3f(st.u.uR, b.r[0], b.r[1], b.r[2]);
            gl.uniform3f(st.u.uD, b.d[0], b.d[1], b.d[2]);
            gl.uniform2f(st.u.uTan, tx, tx * r.h / r.w);
            gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
        }
    }

    function bolehJalan(st) {
        var v = st.video;
        return !st.dead && !st.lost && !document.hidden && st.visible && !v.paused && !v.ended && v.readyState >= 2;
    }

    function jadwal(st) {
        var v = st.video;
        if (typeof v.requestVideoFrameCallback === 'function') {
            st.vfc = v.requestVideoFrameCallback(function () { st.vfc = null; putaran(st, true); });
        } else {
            st.raf = requestAnimationFrame(function () {
                st.raf = null;
                // tanpa rVFC: unggah hanya kalau posisi video berubah (frame baru)
                var t = v.currentTime;
                var baru = t !== st.lastTime;
                st.lastTime = t;
                putaran(st, baru);
            });
        }
    }

    function putaran(st, frameBaru) {
        if (!bolehJalan(st)) { st.running = false; return; }
        if (frameBaru || st.dirty) {
            st.dirty = false;
            gambar(st, frameBaru);
        }
        jadwal(st);
    }

    function mulaiLoop(st) {
        if (st.running || !bolehJalan(st)) return;
        st.running = true;
        st.dirty = true;
        jadwal(st);
    }

    function hentikanLoop(st) {
        if (st.vfc != null && st.video.cancelVideoFrameCallback) { try { st.video.cancelVideoFrameCallback(st.vfc); } catch (e) { } }
        if (st.raf != null) cancelAnimationFrame(st.raf);
        st.vfc = st.raf = null;
        st.running = false;
    }

    // Gambar ulang sekali (seret / resize / video dijeda) -- frame terakhir tetap dipakai.
    function gambarUlang(st) {
        if (st.dead || st.lost) return;
        if (st.running) { st.dirty = true; return; }
        if (st.redrawRaf) return;
        st.redrawRaf = requestAnimationFrame(function () {
            st.redrawRaf = null;
            if (!document.hidden && st.visible) gambar(st, st.video.paused || !st.hasTex);
        });
    }

    // ---------- cadangan: tanpa WebGL ----------

    function cadangan(st) {
        hentikanLoop(st);
        st.lost = true;
        if (st.canvas && st.canvas.parentNode) st.canvas.parentNode.removeChild(st.canvas);
        if (st.ui) { st.ui.remove(); st.ui = null; }
        st.box.classList.remove('cc-fe-on', 'cc-fe-interactive');
        st.box.classList.add('cc-fe-fallback');
        if (!st.note) {
            var n = document.createElement('div');
            n.className = 'cc-fe-note';
            n.textContent = NOTE_TEXT;
            n.style.cssText = 'position:absolute;left:50%;top:8px;transform:translateX(-50%);z-index:3;' +
                'background:rgba(0,0,0,.65);color:#E6EDF3;font-size:11px;padding:2px 8px;border-radius:4px;' +
                'white-space:nowrap;pointer-events:none;';
            st.box.appendChild(n);
            st.note = n;
        }
    }

    // ---------- interaksi ----------

    function titik(st, e) {
        var r = st.canvas.getBoundingClientRect();
        return { x: e.clientX - r.left, y: e.clientY - r.top, w: r.width, h: r.height };
    }

    // potongan di bawah titik (px CSS) -> { i, w, h } (ukuran potongan dalam px CSS)
    function potonganDi(st, p) {
        var s = st.scale || 1, rs = st.lastRects || rects(st);
        var x = p.x * s, y = p.y * s;
        for (var k = 0; k < rs.length; k++) {
            var r = rs[k];
            if (x >= r.x && x < r.x + r.w && y >= r.y && y < r.y + r.h) return { i: r.i, w: r.w / s, h: r.h / s };
        }
        // celah garis pemisah -> potongan terdekat
        var best = rs[0];
        for (var j = 1; j < rs.length; j++) {
            var a = rs[j];
            if (Math.abs(a.x + a.w / 2 - x) + Math.abs(a.y + a.h / 2 - y) <
                Math.abs(best.x + best.w / 2 - x) + Math.abs(best.y + best.h / 2 - y)) best = a;
        }
        return { i: best.i, w: best.w / s, h: best.h / s };
    }

    function simpanMemori(st) {
        memory[st.id] = { base: st.base, views: st.views.map(function (v) { return { pan: v.pan, tilt: v.tilt, fov: v.fov }; }) };
    }

    function onDown(st, e) {
        if (!st.interactive || (e.pointerType === 'mouse' && e.button !== 0)) return;
        e.preventDefault();
        try { st.canvas.setPointerCapture(e.pointerId); } catch (err) { }
        var p = titik(st, e);
        st.ptrs[e.pointerId] = p;
        var ids = Object.keys(st.ptrs);
        if (ids.length === 1) {
            var hit = potonganDi(st, p);
            st.drag = { id: e.pointerId, x0: p.x, y0: p.y, lx: p.x, ly: p.y, i: hit.i, w: hit.w, h: hit.h, moved: false };
            st.pinch = null;
        } else if (ids.length === 2) {
            var a = st.ptrs[ids[0]], b = st.ptrs[ids[1]];
            var i = st.drag ? st.drag.i : potonganDi(st, a).i;
            st.pinch = { d0: Math.hypot(a.x - b.x, a.y - b.y) || 1, fov0: st.views[i].fov, i: i };
            if (st.drag) st.drag.moved = true;   // cubit = bukan klik
        }
    }

    function onMove(st, e) {
        if (!st.ptrs[e.pointerId]) return;
        var p = titik(st, e);
        st.ptrs[e.pointerId] = p;
        var ids = Object.keys(st.ptrs);

        if (st.pinch && ids.length >= 2) {
            var a = st.ptrs[ids[0]], b = st.ptrs[ids[1]];
            var d = Math.hypot(a.x - b.x, a.y - b.y) || 1;
            st.views[st.pinch.i].fov = clamp(st.pinch.fov0 * st.pinch.d0 / d, FOV_MIN, FOV_MAX);
            simpanMemori(st);
            gambarUlang(st);
            return;
        }

        var g = st.drag;
        if (!g || g.id !== e.pointerId) return;
        if (!g.moved && Math.abs(p.x - g.x0) < CLICK_MOVE && Math.abs(p.y - g.y0) < CLICK_MOVE) return;
        g.moved = true;
        var view = st.views[g.i];
        var hfov = view.fov;
        var vfov = 2 * Math.atan(Math.tan(hfov * DEG / 2) * g.h / g.w) / DEG;
        // "pegang gambar": seret ke kanan = melihat ke kiri; seret ke bawah = melihat ke atas (ke dinding)
        view.pan = normPan(view.pan - (p.x - g.lx) / g.w * hfov);
        view.tilt = clamp(view.tilt + (p.y - g.ly) / g.h * vfov, TILT_MIN, TILT_MAX);
        g.lx = p.x;
        g.ly = p.y;
        simpanMemori(st);
        gambarUlang(st);
    }

    function onUp(st, e) {
        if (!st.ptrs[e.pointerId]) return;
        delete st.ptrs[e.pointerId];
        try { st.canvas.releasePointerCapture(e.pointerId); } catch (err) { }
        // klik / seret di canvas BUKAN klik kotak (mis. Live: klik = keluar layar penuh)
        swallowUntil = Date.now() + 400;
        var g = st.drag;
        if (Object.keys(st.ptrs).length === 0) {
            st.drag = null;
            st.pinch = null;
            if (g && g.id === e.pointerId && !g.moved && st.focus < 0 && e.type === 'pointerup') {
                fokus(st, g.i);   // klik satu potongan -> memenuhi kotak
            }
        }
    }

    function onWheel(st, e) {
        if (!st.interactive) return;
        e.preventDefault();
        var i = st.focus >= 0 ? st.focus : potonganDi(st, titik(st, e)).i;
        var f = e.deltaY < 0 ? 1 / 1.12 : 1.12;
        st.views[i].fov = clamp(st.views[i].fov * f, FOV_MIN, FOV_MAX);
        simpanMemori(st);
        gambarUlang(st);
    }

    function fokus(st, i) {
        st.focus = i;
        tulisUi(st);
        gambarUlang(st);
    }

    function buatUi(st) {
        var ui = document.createElement('div');
        ui.className = 'cc-fe-ui';
        var info = document.createElement('span');
        info.className = 'cc-fe-info';
        var back = tombol('Kembali ke 5 arah', function () { fokus(st, -1); });
        back.className += ' cc-fe-back';
        ui.appendChild(info);
        ui.appendChild(back);
        if (st.onExit) {
            var keluar = tombol('✕ Keluar', function () { st.onExit(); });
            ui.appendChild(keluar);
        }
        // klik tombol jangan sampai ke kotak / canvas
        ui.addEventListener('pointerdown', function (e) { e.stopPropagation(); });
        st.box.appendChild(ui);
        st.ui = ui;
        st.uiInfo = info;
        st.uiBack = back;
        tulisUi(st);
    }

    function tombol(text, fn) {
        var b = document.createElement('button');
        b.type = 'button';
        b.className = 'cc-fe-btn';
        b.textContent = text;
        b.addEventListener('click', function (e) {
            e.stopPropagation();
            e.preventDefault();
            fn();
        });
        return b;
    }

    function tulisUi(st) {
        if (!st.ui) return;
        st.uiInfo.textContent = st.focus >= 0
            ? 'Seret untuk menoleh · roda mouse / cubit untuk zoom'
            : (st.hint || 'Klik satu potongan untuk memperbesar');
        st.uiBack.style.display = st.focus >= 0 ? '' : 'none';
    }

    function pasangInteraksi(st) {
        if (st.h) return;
        st.h = {
            down: function (e) { onDown(st, e); },
            move: function (e) { onMove(st, e); },
            up: function (e) { onUp(st, e); },
            wheel: function (e) { onWheel(st, e); }
        };
        var c = st.canvas;
        c.addEventListener('pointerdown', st.h.down);
        c.addEventListener('pointermove', st.h.move);
        c.addEventListener('pointerup', st.h.up);
        c.addEventListener('pointercancel', st.h.up);
        c.addEventListener('wheel', st.h.wheel, { passive: false });
    }

    function lepasInteraksi(st) {
        if (!st.h || !st.canvas) return;
        var c = st.canvas;
        c.removeEventListener('pointerdown', st.h.down);
        c.removeEventListener('pointermove', st.h.move);
        c.removeEventListener('pointerup', st.h.up);
        c.removeEventListener('pointercancel', st.h.up);
        c.removeEventListener('wheel', st.h.wheel);
        st.h = null;
        st.ptrs = {};
        st.drag = st.pinch = null;
    }

    // ---------- publik ----------

    // Pasang pelurusan di <video id=videoId>. cfg = {cx,cy,r,fov,views:[5x{pan,tilt,fov}]} (lengkap, dari server).
    // Dipanggil ulang dengan cfg sama -> tidak berubah (arah sementara tetap).
    function attach(videoId, cfg, opts) {
        if (!cfg || !cfg.views || cfg.views.length === 0) { detach(videoId); return false; }
        var v = document.getElementById(videoId);
        if (!v || !v.parentElement) return false;
        var base = kunciCfg(cfg);
        var lama = items[videoId];
        if (lama && lama.video === v && lama.base === base) {
            // mis. Playback ganti potongan rekaman: potongan yang diperbesar & arah tetap
            if (opts && typeof opts.interactive === 'boolean' && opts.interactive !== lama.interactive)
                setInteractive(videoId, opts.interactive, opts);
            return !lama.lost;
        }
        detach(videoId);

        var box = v.parentElement;
        if (getComputedStyle(box).position === 'static') box.style.position = 'relative';
        var mem = memory[videoId];
        var c = salinCfg(cfg);
        var st = {
            id: videoId, video: v, box: box, base: base, cfg: c,
            views: mem && mem.base === base ? mem.views.map(function (x) { return { pan: x.pan, tilt: x.tilt, fov: x.fov }; }) : c.views,
            focus: -1, interactive: false, visible: true, running: false, dirty: true, hasTex: false,
            ptrs: {}, drag: null, pinch: null, lastRects: null, scale: 1, lastTime: -1
        };
        items[videoId] = st;

        var canvas = document.createElement('canvas');
        canvas.className = 'cc-fe-canvas';
        // tepat setelah <video>: lapisan di atasnya (LIVE, pesan, nama kamera) tetap tampil di atas canvas
        canvas.style.cssText = 'position:absolute;left:0;top:0;width:100%;height:100%;display:block;pointer-events:none;';
        v.insertAdjacentElement('afterend', canvas);
        st.canvas = canvas;

        var ok = false;
        try { ok = siapkanGl(st); } catch (e) { ok = false; }
        if (!ok) {
            cadangan(st);
            return false;
        }
        box.classList.add('cc-fe-on');

        st.onLost = function (e) { e.preventDefault(); cadangan(st); };
        canvas.addEventListener('webglcontextlost', st.onLost);

        st.onVideo = function () { mulaiLoop(st); gambarUlang(st); };
        ['playing', 'play', 'loadeddata', 'seeked', 'resize'].forEach(function (n) { v.addEventListener(n, st.onVideo); });
        st.onVis = function () { if (!document.hidden) { mulaiLoop(st); gambarUlang(st); } };
        document.addEventListener('visibilitychange', st.onVis);

        if (window.ResizeObserver) {
            st.ro = new ResizeObserver(function () { gambarUlang(st); });
            st.ro.observe(box);
        }
        if (window.IntersectionObserver) {
            st.io = new IntersectionObserver(function (en) {
                st.visible = en.some(function (x) { return x.isIntersecting; });
                if (st.visible) { mulaiLoop(st); gambarUlang(st); }
            });
            st.io.observe(box);
        }

        if (opts && opts.interactive) setInteractive(videoId, true, opts);
        mulaiLoop(st);
        gambarUlang(st);
        return true;
    }

    function detach(videoId) {
        var st = items[videoId];
        if (!st) return;
        delete items[videoId];
        st.dead = true;
        hentikanLoop(st);
        if (st.redrawRaf) cancelAnimationFrame(st.redrawRaf);
        lepasInteraksi(st);
        if (st.ro) st.ro.disconnect();
        if (st.io) st.io.disconnect();
        if (st.onVideo) ['playing', 'play', 'loadeddata', 'seeked', 'resize'].forEach(function (n) { st.video.removeEventListener(n, st.onVideo); });
        if (st.onVis) document.removeEventListener('visibilitychange', st.onVis);
        if (st.canvas) {
            if (st.onLost) st.canvas.removeEventListener('webglcontextlost', st.onLost);
            if (st.gl && !st.lost) {
                var ext = st.gl.getExtension('WEBGL_lose_context');
                if (ext) { try { ext.loseContext(); } catch (e) { } }
            }
            if (st.canvas.parentNode) st.canvas.parentNode.removeChild(st.canvas);
        }
        if (st.ui) st.ui.remove();
        if (st.note) st.note.remove();
        st.box.classList.remove('cc-fe-on', 'cc-fe-interactive', 'cc-fe-fallback');
    }

    // opts: { onExit: fungsi (tombol Keluar), hint: teks bantuan saat 5 arah }
    function setInteractive(videoId, on, opts) {
        var st = items[videoId];
        if (!st || st.lost) return false;
        on = !!on;
        st.onExit = opts && typeof opts.onExit === 'function' ? opts.onExit : null;
        st.hint = opts && opts.hint ? opts.hint : null;
        if (st.ui) { st.ui.remove(); st.ui = null; }
        st.interactive = on;
        st.focus = -1;
        st.canvas.style.pointerEvents = on ? 'auto' : 'none';
        st.canvas.style.touchAction = on ? 'none' : '';
        st.canvas.style.cursor = on ? 'grab' : '';
        st.box.classList.toggle('cc-fe-interactive', on);
        if (on) { pasangInteraksi(st); buatUi(st); } else lepasInteraksi(st);
        gambarUlang(st);
        return true;
    }

    function has(videoId) { return !!items[videoId] && !items[videoId].lost; }

    // Arah yang sedang tampil (untuk Simpan di Atur 5 arah).
    function getConfig(videoId) {
        var st = items[videoId];
        if (!st) return null;
        var c = salinCfg(st.cfg);
        c.views = st.views.map(function (v) {
            return { pan: Math.round(normPan(v.pan) * 10) / 10, tilt: Math.round(v.tilt * 10) / 10, fov: Math.round(v.fov * 10) / 10 };
        });
        return c;
    }

    // Ganti pengaturan (mis. "Kembalikan ke bawaan" / setelah disimpan). Arah sementara ikut diganti.
    function setConfig(videoId, cfg) {
        var st = items[videoId];
        if (!st || !cfg) return;
        st.cfg = salinCfg(cfg);
        st.base = kunciCfg(cfg);
        st.views = st.cfg.views;
        delete memory[videoId];
        st.focus = -1;
        tulisUi(st);
        gambarUlang(st);
    }

    function focusView(videoId, i) {
        var st = items[videoId];
        if (st && !st.lost) fokus(st, typeof i === 'number' ? i : -1);
    }

    // Tangkapan canvas (PNG data URL) -- untuk membandingkan dengan hasil v360 (laporan Prompt 102).
    function snapshot(videoId) {
        var st = items[videoId];
        if (!st || st.lost) return null;
        gambar(st, true);
        try { return st.canvas.toDataURL('image/png'); } catch (e) { return null; }
    }

    // Klik yang menyusul seret / klik di canvas jangan sampai diproses halaman (fase capture, sebelum Blazor).
    window.addEventListener('click', function (e) {
        if (Date.now() > swallowUntil) return;
        if (!e.target || !e.target.classList || !e.target.classList.contains('cc-fe-canvas')) return;
        swallowUntil = 0;
        e.stopPropagation();
        e.preventDefault();
    }, true);

    return {
        supported: webglSupported, attach: attach, detach: detach, has: has, setInteractive: setInteractive,
        getConfig: getConfig, setConfig: setConfig, focus: focusView, snapshot: snapshot
    };
})();
