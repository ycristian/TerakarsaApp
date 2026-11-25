// Prompt 98: halaman tampilan TV CCTV (/cctv-tv/). JS biasa, tanpa Blazor / library baru.
// - Identitas TV: jembatan app Android (window.TerakarsaTv.getDevice()) atau, di browser biasa
//   (untuk uji), uid + rahasia acak di localStorage. Dikirim lewat header X-Tv-Device / X-Tv-Secret.
// - TV meminta otorisasi (register), admin menerima di Terakarsa -> CCTV -> TV.
// - Live: grid 1 / 2x2 / 3x3, halaman berganti tiap rotateSeconds. Pemutar = cctvPlayer.js yang
//   sama dengan halaman Live (WHEP lalu HLS); TIDAK ada pemutar kedua di sini.
// - Hanya live. Tanpa audio. Tanpa elemen yang butuh mouse (remote: kiri/kanan, OK).
(function () {
    'use strict';

    var POLL_PENDING_MS = 5000;     // menunggu persetujuan
    var POLL_SLOW_MS = 30000;       // ditolak / dicabut / nonaktif / luar pabrik
    var POLL_LIVE_MS = 30000;       // live: pengaturan berlaku dalam +-30 detik
    var POLL_ERROR_MS = 10000;      // server tidak terjangkau
    var LIVE_FAILS_BEFORE_SCREEN = 3;   // live tetap jalan selama gagal poll < 3x berturut-turut
    var FETCH_TIMEOUT_MS = 10000;
    var FIRST_VIDEO_MAX_MS = 8000;  // hitungan halaman mulai paling lambat 8 detik setelah dibuka
    var TOKEN_CHECK_MS = 30000;
    var TOKEN_REFRESH_BEFORE_MS = 2 * 60 * 1000;   // sama dengan Live.razor
    var RELOAD_AFTER_MS = 6 * 60 * 60 * 1000;      // muat ulang tiap 6 jam (memori WebView)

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
        grid: document.getElementById('tv-grid'),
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
    function panggil(method, path, body) {
        var ctl = typeof AbortController === 'function' ? new AbortController() : null;
        var timer = ctl ? setTimeout(function () { ctl.abort(); }, FETCH_TIMEOUT_MS) : null;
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
    var live = null;
    var genSeq = 0;

    function perHalaman(layout) {
        return layout === '1' ? 1 : layout === '3X3' ? 9 : 4;
    }

    function tampilLive(s) {
        if (!live || live.version !== s.configVersion) {
            mulaiLive(s);
            return;
        }
        // Pengaturan sama: perbarui status online. Kamera di halaman ini yang baru online -> mulai.
        var baru = {};
        (s.cameras || []).forEach(function (c) { baru[c.cameraId] = c; });
        live.cams.forEach(function (c) { if (baru[c.cameraId]) c.online = !!baru[c.cameraId].online; });
        mulaiYangBelum();

        // Tidak pernah berganti halaman -> muat ulang 6 jam dilakukan di sini.
        if (live.pages.length <= 1 && Date.now() - loadedAt > RELOAD_AFTER_MS) location.reload();
    }

    function mulaiLive(s) {
        hentikanLive();
        var per = perHalaman(s.layout);
        var cams = (s.cameras || []).map(function (c) {
            return { cameraId: c.cameraId, name: c.name, online: !!c.online };
        });
        var pages = [];
        for (var i = 0; i < cams.length; i += per) pages.push(cams.slice(i, i + per));
        if (pages.length === 0) pages.push([]);

        live = {
            version: s.configVersion,
            name: s.name || '',
            per: per,
            cols: per === 1 ? 1 : per === 9 ? 3 : 2,
            rotateMs: Math.max(10, s.rotateSeconds || 15) * 1000,
            cams: cams,
            pages: pages,
            page: 0,
            gen: 0,
            started: {},
            requesting: {},
            expiry: {},
            counting: false,
            firstTimer: null,
            rotateTimer: null,
            tokenTimer: setInterval(perbaruiToken, TOKEN_CHECK_MS)
        };

        mode = 'live';
        el.msg.hidden = true;
        el.live.hidden = false;
        el.grid.style.setProperty('--tv-cols', String(live.cols));
        el.grid.className = 'tv-grid tv-cols-' + live.cols;
        el.barName.textContent = live.name;
        bukaHalaman(0, false);
    }

    function hentikanLive() {
        if (!live) return;
        clearTimeout(live.firstTimer);
        clearTimeout(live.rotateTimer);
        clearInterval(live.tokenTimer);
        live = null;
        try { window.cctvPlayer.stopAll(); } catch (e) { }
        el.grid.innerHTML = '';
    }

    function halaman() {
        return live ? live.pages[live.page] : [];
    }

    // Ganti halaman: stopAll() dulu, baru halaman berikutnya (tidak pernah > 9 stream bersamaan).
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
        try { window.cctvPlayer.stopAll(); } catch (e) { }

        L.gen = ++genSeq;
        L.page = i;
        L.started = {};
        L.requesting = {};
        L.expiry = {};
        L.counting = false;

        renderGrid(L);
        el.barPage.textContent = L.pages.length > 1
            ? 'Halaman ' + (i + 1) + ' / ' + L.pages.length + ' · ganti tiap ' + Math.round(L.rotateMs / 1000) + ' detik'
            : 'Halaman 1 / 1';

        if (L.pages.length > 1) {
            var gen = L.gen;
            L.firstTimer = setTimeout(function () { mulaiHitung(gen); }, FIRST_VIDEO_MAX_MS);
        }
        mulaiYangBelum();
    }

    function renderGrid(L) {
        var cams = L.pages[L.page];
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
                '<div class="tv-cell" id="tvc-' + c.cameraId + '">' +
                '<video id="tvv-' + c.cameraId + '" muted autoplay playsinline disablepictureinpicture></video>' +
                '<div class="tv-cell-msg" id="tvm-' + c.cameraId + '"></div>' +
                '<div class="tv-cell-name">' + esc(c.name) + '</div>' +
                '</div>');
        }
        el.grid.innerHTML = html.join('');
    }

    function esc(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, function (ch) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[ch];
        });
    }

    function setCellMsg(id, text, off) {
        var m = document.getElementById('tvm-' + id);
        if (!m) return;
        m.textContent = text || '';
        m.hidden = !text;
        m.classList.toggle('is-off', !!off);
    }

    // Kamera di halaman ini yang online tapi belum diputar -> minta token (satu request) lalu putar.
    function mulaiYangBelum() {
        var L = live;
        if (!L) return;
        var gen = L.gen;
        var ids = [];
        halaman().forEach(function (c) {
            if (L.started[c.cameraId] || L.requesting[c.cameraId]) return;
            if (!c.online) {
                setCellMsg(c.cameraId, 'Kamera tidak terhubung', true);   // tidak diminta stream-nya
                return;
            }
            setCellMsg(c.cameraId, 'Menyambung…', false);
            ids.push(c.cameraId);
        });
        if (ids.length === 0) return;

        ids.forEach(function (id) { L.requesting[id] = true; });
        panggil('POST', '/api/cctv/tv/stream-tokens', { cameraIds: ids })
            .then(function (r) {
                if (live !== L || L.gen !== gen) return;
                ids.forEach(function (id) { delete L.requesting[id]; });
                if (r.status === 401 || r.status === 403) { poll(); return; }   // status TV berubah
                if (!r.ok || !Array.isArray(r.data)) return;   // dicoba lagi pada poll berikutnya
                r.data.forEach(function (t) { mulaiStream(L, gen, t); });
            })
            .catch(function () {
                if (live === L && L.gen === gen) ids.forEach(function (id) { delete L.requesting[id]; });
            });
    }

    function mulaiStream(L, gen, t) {
        var id = t.cameraId;
        if (!document.getElementById('tvv-' + id)) return;
        L.started[id] = true;
        L.expiry[id] = Date.parse(t.expiresAt) || (Date.now() + 5 * 60 * 1000);
        var path = encodeURIComponent(t.path);
        var hlsUrl = api + '/api/cctv/hls/' + path + '/index.m3u8';
        // WebRTC hanya di jaringan pabrik (media WebRTC langsung TV <-> server); dari luar langsung HLS.
        var whep = network === 'LAN' ? api + '/api/cctv/whep/' + path : null;
        window.cctvPlayer.start('tvv-' + id, hlsUrl, t.token, jembatan(gen), id, whep);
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
        if (!live || live.gen !== gen) return;
        if (state === 'playing') {
            setCellMsg(id, null);
            mulaiHitung(gen);
        } else if (state === 'retrying') {
            setCellMsg(id, 'Menyambung ulang…', false);
        } else if (state === 'nosignal') {
            setCellMsg(id, 'Kamera tidak terhubung', true);
        } else if (state === 'unsupported') {
            setCellMsg(id, 'Video tidak didukung perangkat ini', true);
        }
    }

    // Hitungan waktu halaman: mulai saat video pertama tampil atau paling lambat 8 detik.
    function mulaiHitung(gen) {
        var L = live;
        if (!L || L.gen !== gen || L.counting || L.pages.length <= 1) return;
        L.counting = true;
        clearTimeout(L.firstTimer);
        L.rotateTimer = setTimeout(function () {
            if (live === L && L.gen === gen) geser(1);
        }, L.rotateMs);
    }

    function geser(arah) {
        var L = live;
        if (!L || L.pages.length <= 1) return;
        var n = L.pages.length;
        bukaHalaman(((L.page + arah) % n + n) % n, true);
    }

    // Token stream diperbarui sebelum kedaluwarsa (cara Live.razor): token baru dipasang ke pemutar
    // yang sedang berjalan lewat cctvPlayer.setToken.
    function perbaruiToken() {
        var L = live;
        if (!L) return;
        var gen = L.gen;
        var now = Date.now();
        var ids = Object.keys(L.expiry)
            .filter(function (id) { return L.expiry[id] - now <= TOKEN_REFRESH_BEFORE_MS; })
            .map(function (id) { return parseInt(id, 10); });
        if (ids.length === 0) return;

        panggil('POST', '/api/cctv/tv/stream-tokens', { cameraIds: ids })
            .then(function (r) {
                if (live !== L || L.gen !== gen) return;
                if (r.status === 401 || r.status === 403) { poll(); return; }
                if (!r.ok || !Array.isArray(r.data)) return;
                r.data.forEach(function (t) {
                    if (!L.expiry[t.cameraId]) return;
                    L.expiry[t.cameraId] = Date.parse(t.expiresAt) || (Date.now() + 5 * 60 * 1000);
                    window.cctvPlayer.setToken('tvv-' + t.cameraId, t.token);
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

    // ---------- remote ----------
    document.addEventListener('keydown', function (e) {
        var key = e.key;
        var ok = key === 'Enter' || key === ' ' || e.keyCode === 13 || e.keyCode === 23;
        if (mode === 'live' && (key === 'ArrowLeft' || key === 'ArrowRight')) {
            e.preventDefault();
            geser(key === 'ArrowLeft' ? -1 : 1);   // hitungan waktu diulang di halaman baru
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
