// Prompt 98: halaman tampilan TV CCTV (/cctv-tv/). JS biasa, tanpa Blazor / library baru.
// - Identitas TV: jembatan app Android (window.TerakarsaTv.getDevice()) atau, di browser biasa
//   (untuk uji), uid + rahasia acak di localStorage. Dikirim lewat header X-Tv-Device / X-Tv-Secret.
// - TV meminta otorisasi (register), admin menerima di Terakarsa -> CCTV -> TV.
// - Live: grid 1 / 2x2 / 3x3, halaman berganti tiap rotateSeconds. Pemutar = cctvPlayer.js yang
//   sama dengan halaman Live (WHEP lalu HLS); TIDAK ada pemutar kedua di sini.
// - Hanya live. Tanpa audio. Tanpa elemen yang butuh mouse. Remote: kiri/kanan = halaman, OK = jeda
//   + pilih kamera, OK lagi = layar penuh, Back = mundur satu langkah (lihat bagian "remote").
(function () {
    'use strict';

    var POLL_PENDING_MS = 5000;     // menunggu persetujuan
    var POLL_SLOW_MS = 30000;       // ditolak / dicabut / nonaktif / luar pabrik
    var POLL_LIVE_MS = 30000;       // live: pengaturan berlaku dalam +-30 detik
    var POLL_ERROR_MS = 10000;      // server tidak terjangkau
    var LIVE_FAILS_BEFORE_SCREEN = 3;   // live tetap jalan selama gagal poll < 3x berturut-turut
    var FETCH_TIMEOUT_MS = 10000;
    // 2026-11-25: hitungan halaman mulai setelah SEMUA kamera online di halaman itu tampil (atau
    // menyerah: tidak ada sinyal / tidak didukung), paling lambat 20 detik setelah halaman dibuka.
    // Dulu: video pertama / 8 detik -- di TV kamera lain masih "Menyambung…" saat halaman sudah ganti.
    var PAGE_WAIT_MAX_MS = 20000;
    var TOKEN_CHECK_MS = 30000;
    var TOKEN_REFRESH_BEFORE_MS = 2 * 60 * 1000;   // sama dengan Live.razor
    var RELOAD_AFTER_MS = 6 * 60 * 60 * 1000;      // muat ulang tiap 6 jam (memori WebView)
    // 2026-11-25: halaman berikutnya disiapkan (stream tersambung di belakang layar) 5 detik sebelum
    // ganti -> tanpa jeda "Menyambung…". Selama itu stream bertumpuk (halaman ini + berikutnya),
    // 3x3 = 18 stream. Kamera yang belum tersambung saat ganti (mis. decoder TV penuh) tetap
    // dicoba ulang cctvPlayer.js dan muncul menyusul setelah halaman lama dihentikan.
    var PRELOAD_MS = 5000;
    var PRELOAD_MAX_STREAMS = 18;
    // Prompt 100: video gabungan dijalankan server saat diminta; ffmpeg membuka kamera satu per satu.
    // Diukur di TKA001 (Quick Sync): 2x2 siap +-9 detik, 3x3 +-14 detik -> disiapkan lebih awal.
    var PRELOAD_MOSAIC_MS = 12000;
    var PRELOAD_MOSAIC_3X3_MS = 18000;
    // API menunggu video gabungan menyala (maks 20 detik) sebelum memberi token.
    var MOSAIC_TOKEN_TIMEOUT_MS = 30000;

    var loadedAt = Date.now();
    var api = apiBase();
    var dev = identitas();
    var network = 'INTERNET';

    var el = {
        msg: document.getElementById('tv-msg'),
        msgTitle: document.getElementById('tv-msg-title'),
        msgText: document.getElementById('tv-msg-text'),
        msgCode: document.getElementById('tv-msg-code'),
        msgFoot: document.getElementById('tv-msg-foot'),
        live: document.getElementById('tv-live'),
        stage: document.getElementById('tv-stage'),
        barName: document.getElementById('tv-bar-name'),
        barPage: document.getElementById('tv-bar-page'),
        barClock: document.getElementById('tv-bar-clock')
    };

    // ---------- alamat API: aturan sama dengan TerakarsaApp.Client/Program.cs ResolveApiBaseUrl ----------
    // *.terakarsa.id -> https://api.terakarsa.id; selain itu host sama, port 5281 (http) / 7130 (https).
    function apiBase() {
        var host = location.hostname;
        if (/terakarsa\.id$/i.test(host)) return 'https://api.terakarsa.id';
        var https = location.protocol === 'https:';
        return location.protocol + '//' + host + ':' + (https ? 7130 : 5281);
    }

    // ---------- identitas perangkat ----------
    function acak(n) {
        var b = new Uint8Array(n);
        window.crypto.getRandomValues(b);
        return b;
    }
    function hex(b) {
        var s = '';
        for (var i = 0; i < b.length; i++) s += (b[i] < 16 ? '0' : '') + b[i].toString(16);
        return s;
    }
    function b64url(b) {
        var s = '';
        for (var i = 0; i < b.length; i++) s += String.fromCharCode(b[i]);
        return btoa(s).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
    }
    function lsGet(k) { try { return localStorage.getItem(k); } catch (e) { return null; } }
    function lsSet(k, v) { try { localStorage.setItem(k, v); } catch (e) { } }

    function identitas() {
        try {
            if (window.TerakarsaTv && typeof window.TerakarsaTv.getDevice === 'function') {
                var d = JSON.parse(window.TerakarsaTv.getDevice());
                if (d && d.uid && d.secret) {
                    return { uid: String(d.uid).toLowerCase(), secret: String(d.secret), info: d.info || 'Android TV' };
                }
            }
        } catch (e) { /* jembatan rusak -> mode browser */ }

        var uid = lsGet('cctvTv.uid');
        var secret = lsGet('cctvTv.secret');
        if (!/^[0-9a-f]{32}$/.test(uid || '') || !secret || secret.length < 16) {
            uid = hex(acak(16));
            secret = b64url(acak(32));
            lsSet('cctvTv.uid', uid);
            lsSet('cctvTv.secret', secret);
        }
        return { uid: uid, secret: secret, info: 'Browser' };
    }

    // ---------- HTTP ----------
    // Hasil: { status, ok, data } -- data = JSON atau teks. Gagal jaringan / timeout = reject.
    // timeoutMs opsional: token video gabungan menunggu server menyalakan videonya (Prompt 100).
    function panggil(method, path, body, timeoutMs) {
        var ctl = typeof AbortController === 'function' ? new AbortController() : null;
        var timer = ctl ? setTimeout(function () { ctl.abort(); }, timeoutMs || FETCH_TIMEOUT_MS) : null;
        var opt = {
            method: method,
            headers: { 'X-Tv-Device': dev.uid, 'X-Tv-Secret': dev.secret },
            cache: 'no-store'
        };
        if (ctl) opt.signal = ctl.signal;
        if (body !== undefined) {
            opt.headers['Content-Type'] = 'application/json';
            opt.body = JSON.stringify(body);
        }
        return fetch(api + path, opt).then(function (res) {
            return res.text().then(function (txt) {
                if (timer) clearTimeout(timer);
                var data = null;
                try { data = txt ? JSON.parse(txt) : null; } catch (e) { data = txt; }
                return { status: res.status, ok: res.ok, data: data };
            });
        }, function (err) {
            if (timer) clearTimeout(timer);
            throw err;
        });
    }

    // Pesan SP berprefix (DITOLAK|...) -> teks setelah '|'.
    function pesan(data) {
        var s = typeof data === 'string' ? data : '';
        var i = s.indexOf('|');
        return (i >= 0 ? s.substring(i + 1) : s).trim();
    }

    // ---------- layar ----------
    var mode = null;   // loading | pending | rejected | revoked | nonaktif | luar | offline | denied | live

    function tampilPesan(m, title, text, code, foot, warn) {
        mode = m;
        el.live.hidden = true;
        el.msg.hidden = false;
        el.msg.classList.toggle('is-warn', !!warn);
        el.msgTitle.textContent = title;
        el.msgText.textContent = text || '';
        el.msgText.hidden = !text;
        el.msgCode.textContent = code || '';
        el.msgCode.hidden = !code;
        el.msgFoot.textContent = foot || '';
    }

    function layarStatus(st, kode) {
        switch (st) {
            case 'PENDING':
                tampilPesan('pending', 'Menunggu persetujuan',
                    'TV ini belum terdaftar. Buka Terakarsa → CCTV → TV, lalu terima permintaan dengan kode di bawah.',
                    kode, 'Layar ini berganti sendiri ke CCTV setelah diterima.');
                return POLL_PENDING_MS;
            case 'REJECTED':
                tampilPesan('rejected', 'Permintaan ditolak', 'Permintaan TV ini ditolak dari Terakarsa.',
                    null, 'Tekan OK pada remote untuk meminta ulang.', true);
                return POLL_SLOW_MS;
            case 'REVOKED':
                tampilPesan('revoked', 'Izin TV ini dicabut', 'Izin menampilkan CCTV untuk TV ini sudah dicabut dari Terakarsa.',
                    null, 'Tekan OK pada remote untuk meminta ulang.', true);
                return POLL_SLOW_MS;
            case 'NONAKTIF':
                tampilPesan('nonaktif', 'TV dinonaktifkan', 'TV ini dinonaktifkan dari Terakarsa.',
                    null, 'Layar ini berganti sendiri ke CCTV setelah diaktifkan lagi.', true);
                return POLL_SLOW_MS;
            case 'LUAR_DITOLAK':
                tampilPesan('luar', 'Di luar jaringan pabrik', 'TV ini hanya boleh dibuka di jaringan pabrik.',
                    null, 'Layar ini berganti sendiri ke CCTV setelah diizinkan atau kembali ke jaringan pabrik.', true);
                return POLL_SLOW_MS;
            default:
                tampilPesan('offline', 'Status TV tidak dikenal', 'Server mengirim status yang tidak dikenal halaman ini.',
                    null, 'Mencoba lagi…', true);
                return POLL_SLOW_MS;
        }
    }

    // ---------- polling state (satu request pada satu waktu) ----------
    var pollTimer = null;
    var polling = false;
    var gagalBeruntun = 0;

    function jadwalPoll(ms) {
        clearTimeout(pollTimer);
        pollTimer = setTimeout(poll, ms);
    }

    function poll() {
        if (polling) return;
        polling = true;
        clearTimeout(pollTimer);
        panggil('GET', '/api/cctv/tv/state')
            .then(function (r) {
                if (r.status === 401) return daftar();      // TV belum dikenal -> minta otorisasi
                if (!r.ok || !r.data || typeof r.data !== 'object') { gagal(); return; }
                gagalBeruntun = 0;
                terapkan(r.data);
            })
            .catch(function () { gagal(); })
            .then(function () { polling = false; });
    }

    function gagal() {
        gagalBeruntun++;
        // Live tetap berjalan bila hanya sesekali gagal (stream bisa saja masih lancar).
        if (live && gagalBeruntun < LIVE_FAILS_BEFORE_SCREEN) {
            jadwalPoll(POLL_ERROR_MS);
            return;
        }
        hentikanLive();
        tampilPesan('offline', 'Tidak bisa terhubung ke server', 'Mencoba lagi…', null, '', true);
        jadwalPoll(POLL_ERROR_MS);
    }

    var mendaftar = false;
    function daftar() {
        if (mendaftar) return Promise.resolve();
        mendaftar = true;
        return panggil('POST', '/api/cctv/tv/register', { deviceInfo: dev.info })
            .then(function (r) {
                if (r.ok && r.data && typeof r.data === 'object') {
                    gagalBeruntun = 0;
                    if (r.data.status === 'PENDING') {
                        hentikanLive();
                        jadwalPoll(layarStatus('PENDING', r.data.displayCode));
                    } else {
                        jadwalPoll(1000);   // TV sudah dikenal (buka ulang app) -> ambil state lengkap
                    }
                    return;
                }
                if (r.status === 400) {
                    hentikanLive();
                    tampilPesan('denied', 'Permintaan belum bisa diterima', pesan(r.data) || 'Server menolak permintaan TV ini.',
                        null, 'Mencoba lagi otomatis…', true);
                    jadwalPoll(POLL_SLOW_MS);
                    return;
                }
                gagal();
            })
            .catch(function () { gagal(); })
            .then(function () { mendaftar = false; });
    }

    function terapkan(s) {
        network = s.network === 'LAN' ? 'LAN' : 'INTERNET';
        if (s.status === 'OK') {
            tampilLive(s);
            jadwalPoll(POLL_LIVE_MS);
            return;
        }
        // status berubah dari OK -> hentikan semua stream dulu, baru pindah layar
        hentikanLive();
        jadwalPoll(layarStatus(s.status, s.displayCode));
    }

    // Tombol OK di layar ditolak / dicabut = minta ulang.
    function mintaUlang() {
        if (mendaftar) return;
        el.msgFoot.textContent = 'Mengirim permintaan…';
        clearTimeout(pollTimer);
        daftar();
    }

    // ---------- live ----------
    // Satu "view" = satu halaman kamera dalam satu elemen grid sendiri. Yang tampil = live.view.
    // Halaman berikutnya disiapkan (live.next) PRELOAD_MS sebelum waktunya ganti, di grid tak
    // terlihat (opacity 0) di bawah grid yang tampil: stream-nya sudah tersambung saat ditukar,
    // jadi tidak ada jeda "Menyambung…" ketika halaman berganti.
    var live = null;
    var genSeq = 0;

    function perHalaman(layout) {
        return layout === '1' ? 1 : layout === '1X2' ? 2 : layout === '3X3' ? 9 : 4;
    }

    function tampilLive(s) {
        if (!live || live.version !== s.configVersion) {
            mulaiLive(s);
            return;
        }
        // Pengaturan sama: perbarui status online. Kamera yang baru online -> mulai.
        var baru = {};
        (s.cameras || []).forEach(function (c) { baru[c.cameraId] = c; });
        live.cams.forEach(function (c) { if (baru[c.cameraId]) c.online = !!baru[c.cameraId].online; });

        // Prompt 100: path mosaik berganti kalau kamera di halaman itu online/offline -> susun ulang
        // halaman yang tampil (jeda / layar penuh dipertahankan); halaman yang disiapkan dibuang.
        if (live.mosaic && Array.isArray(s.mosaics)) {
            live.mosaics = s.mosaics;
            if (live.next && live.next.mosaicPath !== pathMosaik(live, live.next.page)) {
                buangView(live.next);
                live.next = null;
            }
            if (live.view && live.view.mosaicPath !== pathMosaik(live, live.view.page)) {
                bukaHalaman(live.view.page, false);
                return;
            }
        }

        mulaiYangBelum(live.view);
        if (live.next) mulaiYangBelum(live.next);
        if (!live.paused && semuaSiap(live.view)) mulaiHitung(live.view.gen);   // kamera yang ditunggu jadi offline

        // Tidak pernah berganti halaman -> muat ulang 6 jam dilakukan di sini.
        if (live.pages.length <= 1 && Date.now() - loadedAt > RELOAD_AFTER_MS) location.reload();
    }

    function mulaiLive(s) {
        hentikanLive();
        var per = perHalaman(s.layout);
        var cams = (s.cameras || []).map(function (c) {
            // Prompt 102: fisheye = pengaturan kamera 360 (null = kamera biasa)
            return { cameraId: c.cameraId, name: c.name, online: !!c.online, fisheye: c.fisheye || null };
        });
        var pages = [];
        for (var i = 0; i < cams.length; i += per) pages.push(cams.slice(i, i + per));
        if (pages.length === 0) pages.push([]);

        // Prompt 100: video gabungan -- satu video per halaman (pembagian halaman sama dengan server).
        var mosaic = !!s.mosaic && Array.isArray(s.mosaics) && s.mosaics.length === pages.length;

        live = {
            mosaic: mosaic,
            mosaics: mosaic ? s.mosaics : [],
            preloadMs: !mosaic ? PRELOAD_MS : per === 9 ? PRELOAD_MOSAIC_3X3_MS : PRELOAD_MOSAIC_MS,
            version: s.configVersion,
            name: s.name || '',
            per: per,
            cols: per === 1 ? 1 : per === 9 ? 3 : 2,
            rows: per <= 2 ? 1 : per === 9 ? 3 : 2,          // 1X2 = 2 kolom x 1 baris
            hlsOnly: s.streamMode === 'HLS',                 // jalur video dari pengaturan TV
            rotateMs: Math.max(10, s.rotateSeconds || 15) * 1000,
            cams: cams,
            pages: pages,
            // persiapan halaman berikutnya hanya kalau total stream saat bertumpuk masih wajar
            // (video gabungan: 1 video per halaman, jadi selalu muat)
            preload: s.preloadNext !== false && pages.length > 1 && (mosaic || per * 2 <= PRELOAD_MAX_STREAMS),
            view: null,
            next: null,
            // remote: OK = jeda + sorot kamera (sel = indeks di halaman), OK lagi = layar penuh
            paused: false,
            sel: 0,
            full: false,
            counting: false,
            firstTimer: null,
            rotateTimer: null,
            preloadTimer: null,
            tokenTimer: setInterval(perbaruiToken, TOKEN_CHECK_MS),
            switchAt: null,                         // kapan halaman berganti (hitung mundur)
            barTimer: setInterval(function () { tulisBar(); }, 1000)
        };

        mode = 'live';
        el.msg.hidden = true;
        el.live.hidden = false;
        el.barName.textContent = live.name;
        bukaHalaman(0, false);
    }

    function hentikanLive() {
        if (!live) return;
        clearTimeout(live.firstTimer);
        clearTimeout(live.rotateTimer);
        clearTimeout(live.preloadTimer);
        clearInterval(live.tokenTimer);
        clearInterval(live.barTimer);
        live = null;
        try { window.cctvPlayer.stopAll(); } catch (e) { }
        el.stage.innerHTML = '';
    }

    function buatView(L, page, siap) {
        var v = {
            gen: ++genSeq,
            page: page,
            cams: L.pages[page],
            started: {},
            requesting: {},
            expiry: {},
            playing: false,
            ready: {},          // kamera yang sudah tampil / menyerah (untuk mulai hitungan)
            mosaicPath: L.mosaic ? pathMosaik(L, page) : null,   // Prompt 100
            fullCam: null,      // Prompt 100: kamera layar penuh yang diputar sendiri (kunci 'f')
            el: document.createElement('div')
        };
        v.el.className = 'tv-grid tv-cols-' + L.cols + (v.mosaicPath ? ' is-mosaic' : '') + (siap ? ' is-prep' : '');
        v.el.style.setProperty('--tv-cols', String(L.cols));
        v.el.style.setProperty('--tv-rows', String(L.rows));
        renderGrid(L, v);
        el.stage.appendChild(v.el);
        return v;
    }

    function buangView(v) {
        if (!v) return;
        v.cams.map(function (c) { return c.cameraId; }).concat(['m', 'f']).forEach(function (k) {
            try { window.cctvPlayer.stop(videoId(v, k)); } catch (e) { }
        });
        if (v.el.parentNode) v.el.parentNode.removeChild(v.el);
    }

    // Kunci pemutar: id kamera (biasa), 'm' (video gabungan), 'f' (kamera layar penuh di mode gabungan).
    function videoId(v, id) { return 'tvv-' + v.gen + '-' + id; }
    function msgId(v, id) { return 'tvm-' + v.gen + '-' + id; }

    function pathMosaik(L, page) {
        for (var i = 0; i < L.mosaics.length; i++) if (L.mosaics[i].page === page) return L.mosaics[i].path;
        return null;
    }

    function viewDariGen(gen) {
        if (!live) return null;
        if (live.view && live.view.gen === gen) return live.view;
        if (live.next && live.next.gen === gen) return live.next;
        return null;
    }

    // Tampilkan halaman i. Kalau halaman itu sudah disiapkan (live.next) -> tinggal ditukar.
    // Stream halaman lama dihentikan SETELAH halaman baru tampil.
    function bukaHalaman(i, gantiHalaman) {
        var L = live;
        if (!L) return;
        if (gantiHalaman && Date.now() - loadedAt > RELOAD_AFTER_MS) {
            try { window.cctvPlayer.stopAll(); } catch (e) { }
            location.reload();
            return;
        }

        clearTimeout(L.firstTimer);
        clearTimeout(L.rotateTimer);
        clearTimeout(L.preloadTimer);
        L.counting = false;
        L.switchAt = null;

        var lama = L.view;
        var v;
        if (L.next && L.next.page === i) {
            v = L.next;
            v.el.classList.remove('is-prep');
        } else {
            buangView(L.next);
            v = buatView(L, i, false);
        }
        L.next = null;
        L.view = v;
        buangView(lama);

        mulaiYangBelum(v);
        tandai();
        if (L.pages.length > 1 && !L.paused) {
            if (semuaSiap(v)) {
                mulaiHitung(v.gen);   // halaman yang disiapkan sudah tampil semua gambarnya
            } else {
                var gen = v.gen;
                L.firstTimer = setTimeout(function () { mulaiHitung(gen); }, PAGE_WAIT_MAX_MS);
            }
        }
    }

    // Siapkan halaman berikutnya di grid tak terlihat (dipanggil PRELOAD_MS sebelum ganti).
    function siapkanBerikut() {
        var L = live;
        if (!L || !L.preload || L.next || !L.view) return;
        var n = L.pages.length;
        L.next = buatView(L, (L.view.page + 1) % n, true);
        mulaiYangBelum(L.next);
    }

    function renderGrid(L, v) {
        var cams = v.cams;
        var html = [];
        for (var k = 0; k < L.per; k++) {
            var c = cams[k];
            if (!c) {
                var kosong = k === 0 && cams.length === 0
                    ? '<div class="tv-cell-msg">Belum ada kamera untuk TV ini. Atur di Terakarsa → CCTV → TV.</div>' : '';
                html.push('<div class="tv-cell is-empty">' + kosong + '</div>');
                continue;
            }
            html.push(
                '<div class="tv-cell">' +
                (v.mosaicPath ? '' :
                    '<video id="' + videoId(v, c.cameraId) + '" muted autoplay playsinline disablepictureinpicture></video>') +
                '<div class="tv-cell-msg" id="' + msgId(v, c.cameraId) + '"></div>' +
                '<div class="tv-cell-name">' + esc(c.name) + '</div>' +
                '</div>');
        }
        // Prompt 100: satu video gabungan di bawah semua kotak (kotak hanya label / pesan).
        if (v.mosaicPath) {
            html.push('<video id="' + videoId(v, 'm') + '" class="tv-mos-video" muted autoplay playsinline disablepictureinpicture></video>');
        }
        v.el.innerHTML = html.join('');
    }

    function esc(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, function (ch) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[ch];
        });
    }

    function setCellMsg(v, id, text, off) {
        var m = document.getElementById(msgId(v, id));
        if (!m) return;
        m.textContent = text || '';
        m.hidden = !text;
        m.classList.toggle('is-off', !!off);
    }

    // Kamera di view ini yang online tapi belum diputar -> minta token (satu request) lalu putar.
    function mulaiYangBelum(v) {
        var L = live;
        if (!L || !v) return;
        if (v.mosaicPath) { mulaiMosaik(v); return; }
        var ids = [];
        v.cams.forEach(function (c) {
            if (v.started[c.cameraId] || v.requesting[c.cameraId]) return;
            if (!c.online) {
                setCellMsg(v, c.cameraId, 'Kamera tidak terhubung', true);   // tidak diminta stream-nya
                return;
            }
            setCellMsg(v, c.cameraId, 'Menyambung…', false);
            ids.push(c.cameraId);
        });
        if (ids.length === 0) return;

        ids.forEach(function (id) { v.requesting[id] = true; });
        panggil('POST', '/api/cctv/tv/stream-tokens', { cameraIds: ids })
            .then(function (r) {
                ids.forEach(function (id) { delete v.requesting[id]; });
                if (live !== L || viewDariGen(v.gen) !== v) return;
                if (r.status === 401 || r.status === 403) { poll(); return; }   // status TV berubah
                if (!r.ok || !Array.isArray(r.data)) return;   // dicoba lagi pada poll berikutnya
                r.data.forEach(function (t) { mulaiStream(v, t); });
            })
            .catch(function () {
                ids.forEach(function (id) { delete v.requesting[id]; });
            });
    }

    // Prompt 100: video gabungan halaman ini. Kotak kamera offline = hitam + "Kamera tidak terhubung".
    function mulaiMosaik(v) {
        var L = live;
        v.cams.forEach(function (c) {
            if (!c.online) setCellMsg(v, c.cameraId, 'Kamera tidak terhubung', true);
            else if (!v.ready.m) setCellMsg(v, c.cameraId, 'Menyambung…', false);
            else setCellMsg(v, c.cameraId, null);
        });
        if (v.started.m || v.requesting.m) return;

        v.requesting.m = true;
        panggil('POST', '/api/cctv/tv/stream-tokens', { mosaicPaths: [v.mosaicPath] }, MOSAIC_TOKEN_TIMEOUT_MS)
            .then(function (r) {
                delete v.requesting.m;
                if (live !== L || viewDariGen(v.gen) !== v) return;
                if (r.status === 401 || r.status === 403) { poll(); return; }   // status / path berubah
                if (!r.ok || !Array.isArray(r.data) || !r.data[0]) return;    // dicoba lagi pada poll berikutnya
                mulaiStream(v, r.data[0], 'm');
            })
            .catch(function () { delete v.requesting.m; });
    }

    // Prompt 100: layar penuh di mode gabungan. Kotak di video gabungan langsung diperbesar (CSS, seketika),
    // lalu stream kamera itu sendiri (decoder ke-2) menimpanya begitu tampil -> tajam.
    function fullSync(v) {
        var L = live;
        if (!L || !v.mosaicPath) return;
        var want = L.full && v === L.view ? (v.cams[L.sel] || null) : null;
        var wantId = want ? want.cameraId : null;

        var mv = document.getElementById(videoId(v, 'm'));
        if (mv) {
            var col = L.sel % L.cols, row = Math.floor(L.sel / L.cols);
            mv.style.transform = want
                ? 'scale(' + L.cols + ') translate(' + (-col * 100 / L.cols) + '%,' + (-row * 100 / L.cols) + '%)'
                : '';
        }
        if (v.fullCam === wantId) return;

        try { window.cctvPlayer.stop(videoId(v, 'f')); } catch (e) { }
        var lama = document.getElementById(videoId(v, 'f'));
        if (lama && lama.parentNode) lama.parentNode.removeChild(lama);
        delete v.started.f;
        delete v.expiry.f;
        v.fullCam = wantId;
        if (!want || !want.online) return;

        var cell = v.el.querySelectorAll('.tv-cell')[L.sel];
        if (!cell) return;
        cell.insertAdjacentHTML('afterbegin', '<video id="' + videoId(v, 'f') +
            '" class="tv-full-video" muted autoplay playsinline disablepictureinpicture></video>');

        panggil('POST', '/api/cctv/tv/stream-tokens', { cameraIds: [wantId] })
            .then(function (r) {
                if (live !== L || viewDariGen(v.gen) !== v || v.fullCam !== wantId) return;
                if (!r.ok || !Array.isArray(r.data) || !r.data[0]) return;   // tetap tampil kotak yang diperbesar
                mulaiStream(v, r.data[0], 'f');
            })
            .catch(function () { });
    }

    function mulaiStream(v, t, kunci) {
        var id = kunci || t.cameraId;
        var vid = videoId(v, id);
        if (!document.getElementById(vid)) return;
        v.started[id] = true;
        v.expiry[id] = Date.parse(t.expiresAt) || (Date.now() + 5 * 60 * 1000);
        var path = encodeURIComponent(t.path);
        var hlsUrl = api + '/api/cctv/hls/' + path + '/index.m3u8';
        // WebRTC hanya di jaringan pabrik (media WebRTC langsung TV <-> server); dari luar langsung HLS.
        var whep = network === 'LAN' && !live.hlsOnly ? api + '/api/cctv/whep/' + path : null;
        window.cctvPlayer.start(vid, hlsUrl, t.token, jembatan(v.gen), id, whep, fisheyeKamera(v, id));
    }

    // Prompt 102: kamera 360 -> diluruskan 5 arah di kotaknya (juga saat layar penuh di mode gabungan).
    // Video gabungan ('m') sudah lurus dari server.
    function fisheyeKamera(v, id) {
        var camId = id === 'f' ? v.fullCam : id;
        if (id === 'm' || camId == null) return null;
        for (var i = 0; i < v.cams.length; i++) {
            if (v.cams[i].cameraId === camId) return v.cams[i].fisheye || null;
        }
        return null;
    }

    // cctvPlayer.js melapor ke ".NET" lewat invokeMethodAsync('OnPlayerState', key, state);
    // di halaman ini diganti objek JS kecil yang meneruskan ke onPlayer().
    function jembatan(gen) {
        return {
            invokeMethodAsync: function (method, key, state) {
                if (method === 'OnPlayerState') onPlayer(gen, key, state);
                return Promise.resolve();
            }
        };
    }

    function onPlayer(gen, id, state) {
        var v = viewDariGen(gen);
        if (!v) return;
        if (id === 'm') { onMosaik(v, state); return; }
        if (id === 'f') {
            var fv = document.getElementById(videoId(v, 'f'));
            if (fv) fv.classList.toggle('is-on', state === 'playing');
            return;
        }
        if (state === 'playing') {
            setCellMsg(v, id, null);
            v.playing = true;
            v.ready[id] = true;
        } else if (state === 'retrying') {
            setCellMsg(v, id, 'Menyambung ulang…', false);
        } else if (state === 'nosignal') {
            setCellMsg(v, id, 'Kamera tidak terhubung', true);
            v.ready[id] = true;   // menyerah dulu -- jangan menahan pergantian halaman
        } else if (state === 'unsupported') {
            setCellMsg(v, id, 'Video tidak didukung perangkat ini', true);
            v.ready[id] = true;
        }
        if (v === live.view && semuaSiap(v)) mulaiHitung(gen);
    }

    // Prompt 100: status video gabungan -> pesan di kotak kamera yang online.
    function onMosaik(v, state) {
        var teks = state === 'playing' ? null
            : state === 'retrying' ? 'Menyambung ulang…'
            : state === 'unsupported' ? 'Video tidak didukung perangkat ini'
            : 'Video gabungan tidak tersambung';
        if (state === 'playing' || state === 'nosignal' || state === 'unsupported') v.ready.m = true;
        if (state === 'playing') v.playing = true;
        v.cams.forEach(function (c) {
            if (c.online) setCellMsg(v, c.cameraId, teks, state !== 'playing' && state !== 'retrying');
        });
        if (v === live.view && semuaSiap(v)) mulaiHitung(v.gen);
    }

    // Semua kamera online di view ini sudah tampil (atau menyerah). Kamera offline tidak ditunggu.
    function semuaSiap(v) {
        if (v.mosaicPath) return !!v.ready.m;
        for (var i = 0; i < v.cams.length; i++) {
            var c = v.cams[i];
            if (c.online && !v.ready[c.cameraId]) return false;
        }
        return true;
    }

    // Hitungan waktu halaman: mulai saat semua kamera tampil, paling lambat PAGE_WAIT_MAX_MS.
    // Halaman berikutnya disiapkan PRELOAD_MS sebelum waktunya ganti.
    function mulaiHitung(gen) {
        var L = live;
        if (!L || !L.view || L.view.gen !== gen || L.counting || L.paused || L.pages.length <= 1) return;
        L.counting = true;
        L.switchAt = Date.now() + L.rotateMs;   // hitung mundur di baris bawah
        tulisBar();
        clearTimeout(L.firstTimer);
        L.rotateTimer = setTimeout(function () {
            if (live === L && L.view && L.view.gen === gen) geser(1);
        }, L.rotateMs);
        if (L.preload) {
            L.preloadTimer = setTimeout(function () {
                if (live === L && L.view && L.view.gen === gen) siapkanBerikut();
            }, Math.max(0, L.rotateMs - L.preloadMs));
        }
    }

    function geser(arah) {
        var L = live;
        if (!L || !L.view || L.pages.length <= 1) return;
        var n = L.pages.length;
        bukaHalaman(((L.view.page + arah) % n + n) % n, true);
    }

    // Token stream diperbarui sebelum kedaluwarsa (cara Live.razor): token baru dipasang ke pemutar
    // yang sedang berjalan lewat cctvPlayer.setToken. Halaman yang disiapkan ikut diperbarui.
    function perbaruiToken() {
        if (!live) return;
        [live.view, live.next].forEach(function (v) { if (v) perbaruiTokenView(v); });
    }

    function perbaruiTokenView(v) {
        var L = live;
        var now = Date.now();
        var keys = Object.keys(v.expiry)
            .filter(function (k) { return v.expiry[k] - now <= TOKEN_REFRESH_BEFORE_MS; });
        if (keys.length === 0) return;

        // kunci 'm' = video gabungan, 'f' = kamera layar penuh (mode gabungan), selain itu id kamera
        var ids = [], mos = [];
        keys.forEach(function (k) {
            if (k === 'm') mos.push(v.mosaicPath);
            else if (k === 'f') { if (v.fullCam) ids.push(v.fullCam); }
            else ids.push(parseInt(k, 10));
        });
        if (ids.length + mos.length === 0) return;

        panggil('POST', '/api/cctv/tv/stream-tokens', { cameraIds: ids, mosaicPaths: mos },
            mos.length ? MOSAIC_TOKEN_TIMEOUT_MS : FETCH_TIMEOUT_MS)
            .then(function (r) {
                if (live !== L || viewDariGen(v.gen) !== v) return;
                if (r.status === 401 || r.status === 403) { poll(); return; }
                if (!r.ok || !Array.isArray(r.data)) return;
                r.data.forEach(function (t) {
                    var k = t.cameraId === 0 ? 'm'
                        : (v.mosaicPath && t.cameraId === v.fullCam ? 'f' : String(t.cameraId));
                    if (!v.expiry[k]) return;
                    v.expiry[k] = Date.parse(t.expiresAt) || (Date.now() + 5 * 60 * 1000);
                    window.cctvPlayer.setToken(videoId(v, k), t.token);
                });
            })
            .catch(function () { });
    }

    // ---------- jam di baris bawah ----------
    var BULAN = ['Jan', 'Feb', 'Mar', 'Apr', 'Mei', 'Jun', 'Jul', 'Agu', 'Sep', 'Okt', 'Nov', 'Des'];
    function dua(n) { return (n < 10 ? '0' : '') + n; }
    function jam() {
        var d = new Date();
        el.barClock.textContent = d.getDate() + ' ' + BULAN[d.getMonth()] + ' ' + d.getFullYear() +
            ' · ' + dua(d.getHours()) + '.' + dua(d.getMinutes());
    }
    jam();
    setInterval(jam, 10000);

    // ---------- remote: jeda, sorot kamera, layar penuh (2026-11-25) ----------
    // Berganti otomatis : ← → halaman lain · OK = jeda + sorot kamera
    // Dijeda           : panah = pindah sorotan (di tepi kiri/kanan: halaman sebelah) · OK = layar penuh
    //                    Back = lanjut berganti otomatis
    // Layar penuh      : ← → kamera sebelum/berikutnya · Back = kembali ke grid (tetap dijeda)
    // Layar penuh = kotak kamera yang sudah tersambung diperbesar -> instan, tanpa sambung ulang.

    function tulisBar() {
        var L = live;
        if (!L || !L.view) return;
        var hal = 'Halaman ' + (L.view.page + 1) + ' / ' + L.pages.length;
        if (L.full) {
            el.barPage.textContent = 'Layar penuh · ← → kamera lain · Back = kembali ke grid';
        } else if (L.paused) {
            el.barPage.textContent = hal + ' · Dijeda · OK = layar penuh · Back = lanjut';
        } else {
            el.barPage.textContent = L.pages.length > 1
                ? hal + ' · ' + (L.counting && L.switchAt
                    ? 'ganti dalam ' + Math.max(0, Math.ceil((L.switchAt - Date.now()) / 1000)) + ' detik'
                    : 'menyiapkan…') + ' · OK = jeda'
                : hal + ' · OK = pilih kamera';
        }
    }

    // Terapkan sorotan / layar penuh ke grid yang tampil.
    function tandai() {
        var L = live;
        if (!L || !L.view) return;
        var n = L.view.cams.length;
        if (L.sel >= n) L.sel = Math.max(0, n - 1);
        if (L.sel < 0) L.sel = 0;
        if (n === 0) L.full = false;
        var cells = L.view.el.querySelectorAll('.tv-cell');
        for (var k = 0; k < cells.length; k++) {
            cells[k].classList.toggle('is-sel', L.paused && !L.full && k === L.sel);
            cells[k].classList.toggle('is-full', L.full && k === L.sel);
        }
        L.view.el.classList.toggle('has-full', L.full);
        tulisBar();
        fullSync(L.view);   // Prompt 100: mode gabungan -- zoom + stream kamera sendiri
    }

    // OK saat berganti otomatis: hentikan hitungan & buang halaman yang sedang disiapkan.
    function jeda() {
        var L = live;
        if (!L || !L.view) return;
        L.paused = true;
        L.full = false;
        L.sel = 0;
        L.counting = false;
        clearTimeout(L.firstTimer);
        clearTimeout(L.rotateTimer);
        clearTimeout(L.preloadTimer);
        buangView(L.next);
        L.next = null;
        tandai();
    }

    // Back saat dijeda: lanjut berganti otomatis, hitungan halaman ini mulai dari awal.
    function lanjut() {
        var L = live;
        if (!L || !L.view) return;
        L.paused = false;
        L.full = false;
        L.counting = false;
        tandai();
        mulaiHitung(L.view.gen);
    }

    function pindahSorot(dx, dy) {
        var L = live;
        var n = L.view.cams.length;
        var cols = L.cols;
        if (dy) {
            var t = L.sel + dy * cols;
            if (n > 0 && t >= 0 && t < n) { L.sel = t; tandai(); }
            return;
        }
        var col = L.sel % cols;
        var keluar = n === 0 || col + dx < 0 || col + dx >= cols || L.sel + dx >= n;
        if (!keluar) {
            L.sel += dx;
            tandai();
            return;
        }
        if (L.pages.length <= 1) return;
        // tepi kiri/kanan grid -> halaman sebelah, baris yang sama (dirapikan tandai())
        var baris = Math.floor(L.sel / cols);
        L.sel = dx > 0 ? baris * cols : baris * cols + cols - 1;
        var N = L.pages.length;
        bukaHalaman(((L.view.page + dx) % N + N) % N, true);
    }

    function layarPenuh() {
        var L = live;
        if (!L || !L.view || L.view.cams.length === 0) return;
        L.full = true;
        tandai();
    }

    // Layar penuh: kamera sebelum/berikutnya dari SEMUA kamera TV (pindah halaman bila perlu).
    function kameraLain(arah) {
        var L = live;
        var total = L.cams.length;
        if (total < 2) return;
        var idx = L.view.page * L.per + L.sel;
        var t = ((idx + arah) % total + total) % total;
        var hal = Math.floor(t / L.per);
        L.sel = t % L.per;
        if (hal !== L.view.page) bukaHalaman(hal, true);
        else tandai();
    }

    // Back: true = ditangani halaman (keluar layar penuh / lanjut); false = app boleh buka menu.
    // Dipanggil app Android (TvPage) lewat evaluateJavascript, dan tombol Esc/Backspace di browser.
    function backTv() {
        var L = live;
        if (mode !== 'live' || !L || !L.view) return false;
        if (L.full) { L.full = false; tandai(); return true; }
        if (L.paused) { lanjut(); return true; }
        return false;
    }
    window.cctvTvBack = backTv;

    document.addEventListener('keydown', function (e) {
        var key = e.key;
        var ok = key === 'Enter' || key === ' ' || e.keyCode === 13 || e.keyCode === 23;
        var panah = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[key];

        if (key === 'Escape' || key === 'Backspace' || key === 'GoBack' || key === 'BrowserBack') {
            if (backTv()) e.preventDefault();
            return;
        }

        if (mode === 'live' && live && live.view) {
            var L = live;
            if (L.full) {
                if (panah) {
                    e.preventDefault();
                    if (panah[0]) kameraLain(panah[0]);
                } else if (ok) {
                    e.preventDefault();
                }
                return;
            }
            if (L.paused) {
                if (panah) { e.preventDefault(); pindahSorot(panah[0], panah[1]); }
                else if (ok) { e.preventDefault(); layarPenuh(); }
                return;
            }
            if (panah && panah[0]) {
                e.preventDefault();
                geser(panah[0]);   // hitungan waktu diulang di halaman baru
            } else if (ok) {
                e.preventDefault();
                jeda();
            }
            return;
        }

        if (ok && (mode === 'rejected' || mode === 'revoked')) {
            e.preventDefault();
            mintaUlang();
        }
    });

    // ---------- mulai ----------
    if (!window.cctvPlayer || !window.fetch || !window.crypto || !window.crypto.getRandomValues) {
        tampilPesan('offline', 'Perangkat tidak didukung', 'Browser / WebView di perangkat ini terlalu lama untuk TV CCTV.', null, '', true);
        return;
    }
    tampilPesan('loading', 'Menghubungkan…', '', null, '');
    poll();
})();
