# Laporan Prompt 98 — CCTV: TV CCTV (otorisasi, pengaturan, halaman TV)

| | |
|---|---|
| Tanggal | 2026-11-25 |
| Branch | `feature/bundle-anak` |
| Build | `dotnet build TerakarsaApp.slnx -v q` — **sukses** (0 error) |
| SQL | **sudah dijalankan owner** (2026-11-25): `alter_98_cctv_tv.sql` lalu `sp_98_cctv_tv.sql` |
| Uji runtime | **belum diuji** — API/Client tidak dijalankan dari sini (aturan repo) |

## 1. Hasil inspeksi §0

| Hal | Temuan | Dipakai di Prompt 98 |
|---|---|---|
| `created_by` tanpa user | Perangkat stasiun memakai `Station:SystemUserId` (`StationOptions`, nilai 6 = `station_system`). | `created_by` baris TV, `deleted_by` pembersihan pending, dan `userId` token stream TV = `Station:SystemUserId`. Tidak ada user/seed baru. |
| Alamat API dari alamat web | `TerakarsaApp.Client/Program.cs` `ResolveApiBaseUrl`: host berakhiran `terakarsa.id` → `https://api.terakarsa.id/`; selain itu host sama, port 5281 (http) / 7130 (https). Kode C#, tidak bisa dipakai dari JS biasa. | Ditulis ulang 5 baris di `cctvTv.js` `apiBase()` dengan aturan yang sama. |
| IP klien lewat Cloudflare | `Program.cs`: `UseForwardedHeaders` (X-Forwarded-For/Proto) hanya dipercaya dari proxy loopback (cloudflared satu mesin). `CF-Connecting-IP` **belum dipakai** di mana pun. | `CctvTvNetworkResolver`: ada header `CF-Connecting-IP` → luar; selain itu `RemoteIpAddress` dicocokkan ke `Cctv:TvLanCidrs`. Klien LAN tidak bisa memalsukan X-Forwarded-For (bukan dari loopback). |
| Cara Live memulai stream | `Live.razor` minta token per kamera (`stream-token?live=true` → path `<path>_h264` kalau siap), lalu `cctvPlayer.start(videoId, hlsUrl, token, dotnetRef, key, whepUrl)`; WHEP lewat proxy `api/cctv/whep/{path}` dulu, gagal → HLS proxy. Token diperbarui 2 menit sebelum kedaluwarsa lewat `cctvPlayer.setToken`. Status pemutar dilaporkan lewat `dotnet.invokeMethodAsync('OnPlayerState', key, state)`. | Halaman TV memanggil `cctvPlayer.js` yang sama; "dotnet" diganti objek JS kecil yang punya `invokeMethodAsync`. **`cctvPlayer.js` tidak diubah sama sekali.** |
| CORS | Kebijakan `AllowBlazor`: origin `*.terakarsa.id`, localhost, `.lan`, IP privat, Tailscale; `AllowAnyHeader`. | Halaman TV dibuka dari origin Client yang sama → sudah tercakup, termasuk header `X-Tv-Device`/`X-Tv-Secret` (preflight). **Tidak ada perubahan CORS.** |
| Fallback Blazor | `wwwroot/web.config`: rewrite ke `index.html` hanya bila **bukan file dan bukan folder** → `/cctv-tv/` (folder) disajikan IIS sebagai default document `cctv-tv/index.html`. Aturan `No-cache` juga cocok untuk `/cctv-tv/` dan `*.html`. | **`web.config` tidak diubah.** Dev server Blazor tidak punya default document → ditambah halaman Blazor kecil `/cctv-tv` yang meneruskan ke `cctv-tv/index.html` (hanya berguna di dev). |

## 2. File dibuat / diubah

SQL (manual-run, idempotent):

- [sql/cctv/alter_98_cctv_tv.sql](../../sql/cctv/alter_98_cctv_tv.sql) — baru: `cctv.tv_devices`, `cctv.tv_device_cameras` + index unik terfilter.
- [sql/cctv/sp_98_cctv_tv.sql](../../sql/cctv/sp_98_cctv_tv.sql) — baru: `cctv.SIS_Tv_Manage` (REGISTER/APPROVE/REJECT/REVOKE/UPDATE/DELETE/SEEN), `cctv.SIS_Tv_List`, `cctv.SIS_Tv_Get`, `cctv.SIS_Tv_State`.
- [sql/cctv/create_schema_cctv.sql](../../sql/cctv/create_schema_cctv.sql) — diperbarui (canonical): bagian 4 TV CCTV.

API:

- [TerakarsaApp.API/Controllers/CctvTvDeviceController.cs](../../TerakarsaApp.API/Controllers/CctvTvDeviceController.cs) — baru, `api/cctv/tv` (register, state, stream-tokens), `[AllowAnonymous]`, rate limit `cctv-tv` / `cctv-tv-register`.
- [TerakarsaApp.API/Controllers/CctvTvController.cs](../../TerakarsaApp.API/Controllers/CctvTvController.cs) — baru, `api/cctv/tv-admin`, `[Authorize]` + `[RequireModule("CCTV")]`.
- [TerakarsaApp.API/Services/CctvTvService.cs](../../TerakarsaApp.API/Services/CctvTvService.cs) — baru: service SP, hash rahasia (SHA-256) + perbandingan waktu-tetap, `configVersion`, `CctvTvNetworkResolver` (dalam/luar pabrik).
- [TerakarsaApp.API/Services/CctvMediaMtxClient.cs](../../TerakarsaApp.API/Services/CctvMediaMtxClient.cs) — `CctvOptions.TvLanCidrs`.
- [TerakarsaApp.API/Program.cs](../../TerakarsaApp.API/Program.cs) — registrasi service + 2 policy rate limit.
- [TerakarsaApp.API/appsettings.json](../../TerakarsaApp.API/appsettings.json) — `Cctv:TvLanCidrs`.

Shared:

- [TerakarsaApp.Shared/Cctv/CctvTvModels.cs](../../TerakarsaApp.Shared/Cctv/CctvTvModels.cs) — baru, DTO TV + admin.

Client:

- [TerakarsaApp.Client/wwwroot/cctv-tv/index.html](../../TerakarsaApp.Client/wwwroot/cctv-tv/index.html), [cctvTv.js](../../TerakarsaApp.Client/wwwroot/cctv-tv/cctvTv.js), [cctvTv.css](../../TerakarsaApp.Client/wwwroot/cctv-tv/cctvTv.css) — baru, halaman tampilan TV (statis).
- [TerakarsaApp.Client/Pages/Cctv/Tv.razor](../../TerakarsaApp.Client/Pages/Cctv/Tv.razor) — baru, halaman admin `/cctv/tv`.
- [TerakarsaApp.Client/Pages/Cctv/TvPageRedirect.razor](../../TerakarsaApp.Client/Pages/Cctv/TvPageRedirect.razor) — baru, `/cctv-tv` → file statis (dev server).
- [TerakarsaApp.Client/Pages/Cctv/Shared/CctvTabs.razor](../../TerakarsaApp.Client/Pages/Cctv/Shared/CctvTabs.razor) — tab "TV" (hanya user ber-module `CCTV`).
- [TerakarsaApp.Client/Services/CctvApiService.cs](../../TerakarsaApp.Client/Services/CctvApiService.cs) — method `api/cctv/tv-admin`.
- [TerakarsaApp.Client/wwwroot/css/cctv.css](../../TerakarsaApp.Client/wwwroot/css/cctv.css) — blok `.cc-tv-*` di akhir file.
- [TerakarsaApp.Client/wwwroot/index.html](../../TerakarsaApp.Client/wwwroot/index.html) — `cctv.css?v=20261125tv`.

Script SQL yang harus dijalankan manual (berurutan):

1. [sql/cctv/alter_98_cctv_tv.sql](../../sql/cctv/alter_98_cctv_tv.sql)
2. [sql/cctv/sp_98_cctv_tv.sql](../../sql/cctv/sp_98_cctv_tv.sql)

## 3. Ringkasan perilaku

- **Identitas TV**: header `X-Tv-Device` (GUID "N", 32 hex) + `X-Tv-Secret`. DB hanya menyimpan
  `secret_hash` = SHA-256 hex. Perbandingan `CryptographicOperations.FixedTimeEquals`. Header tidak
  pernah di-log; tidak ada DTO yang membawa rahasia/hash ke klien.
- **REGISTER**: satu per satu (`sp_getapplock`), pending > 24 jam tidak terlihat dihapus (soft),
  maksimal 20 pending hidup (`DITOLAK|…`), uid sama + hash beda → `DITOLAK|` (tidak ditimpa),
  REJECTED/REVOKED + minta lagi → PENDING dengan `requested_at` baru. Kode `TV-XXXX` dari 32 simbol
  (tanpa `0 O 1 I`) memakai `CRYPT_GEN_RANDOM`, unik di antara baris hidup (+ index unik terfilter).
- **state**: `PENDING` (+ kode) / `REJECTED` / `REVOKED` / `NONAKTIF` / `LUAR_DITOLAK` / `OK`
  (+ nama, layout, rotateSeconds, cameras, configVersion). 401 untuk TV tidak dikenal atau rahasia salah.
  `network` (`LAN`/`INTERNET`) ikut dikirim — halaman TV memakai WebRTC hanya di LAN.
- **configVersion**: 16 hex pertama SHA-256 dari nama TV, layout, lama ganti, dan daftar
  `id:nama` kamera berurutan. Status online kamera sengaja tidak ikut (kamera putus-sambung tidak
  menyusun ulang grid; halaman TV memulai kamera yang baru online pada poll berikutnya).
- **stream-tokens**: hanya status OK (selain itu 403), 1–9 kamera, semua harus ada di daftar TV
  (selain itu 403 untuk seluruh permintaan). Path live sama dengan Live (`<path>_h264` bila siap).
  Token = `CctvStreamTokenService.Create` (tidak diubah). `WebRtcBaseUrl` **tidak** dikirim ke TV.
- **SEEN**: ditulis paling sering sekali per 30 detik per TV (dicek dari `DATEDIFF` di SP_State,
  jam DB), atau saat IP/jaringan berubah. Tidak mengubah `updated_at`.
- **Online di admin**: `last_seen_at` < 90 detik, dihitung di SP (jam DB).
- **Halaman TV**: poll `state` 5 detik (pending) / 30 detik (lainnya & live) / 10 detik (server
  tidak terjangkau), satu request pada satu waktu. Live: grid 1/2×2/3×3, `stopAll()` sebelum ganti
  halaman, hitungan halaman mulai saat video pertama tampil atau paling lambat 8 detik, panah
  kiri/kanan ganti halaman, token diperbarui 2 menit sebelum kedaluwarsa, muat ulang tiap 6 jam
  (saat ganti halaman; kalau hanya 1 halaman, saat poll).

## 4. Hasil uji terima

| # | Butir | Hasil |
|---|---|---|
| 1 | Build sukses; script SQL aman dua kali | Build **lulus**. SQL **dijalankan owner** (sesi ini tidak bisa mengeksekusi ke `TKA001/TerakarsaDB`); uji jalan-dua-kali belum dikonfirmasi. Ditulis idempotent: tabel/index dicek `OBJECT_ID`/`sys.indexes`, SP `CREATE OR ALTER`. |
| 2 | `/cctv-tv/` → menunggu persetujuan; muncul di `/cctv/tv` ≤ 10 detik | Belum diuji (butuh API jalan). Kode: auto-refresh admin tiap 10 detik. |
| 3 | Terima → TV live ≤ 5 detik | Belum diuji. Kode: poll pending tiap 5 detik. |
| 4 | Ubah layout/lama ganti/kamera → TV ikut ≤ 30 detik | Belum diuji. Kode: poll live tiap 30 detik, `configVersion` berubah → susun ulang dari halaman 1. |
| 5 | Nonaktif → pesan + stream berhenti; aktif lagi → live | Belum diuji. Kode: status ≠ OK → `hentikanLive()` (`cctvPlayer.stopAll()`). |
| 6 | Cabut izin → "izin dicabut"; `stream-tokens` 401/403 | Belum diuji. Kode: `stream-tokens` 403 bila status ≠ OK. |
| 7 | Rahasia salah → 401; kamera di luar daftar → ditolak | Belum diuji. Kode: 401 dari `Otentikasi`, 403 "Kamera tidak ada di daftar TV ini." |
| 8 | `allow_external = 0` lewat `app.terakarsa.id` → hanya jaringan pabrik; centang → live (HLS) | Belum diuji. Kode: header `CF-Connecting-IP` → INTERNET; WHEP tidak dipakai dari luar. |
| 9 | `register` uid acak berulang → berhenti di 20 pending | Belum diuji. Kode: batas di SP (+ rate limit 30/menit/IP). |
| 10 | Tanpa module CCTV → `tv-admin` 403, tab TV tidak tampil | Belum diuji. Kode: `[RequireModule("CCTV")]` + `CctvTabs` cek claim. |
| 11 | Live & Playback tetap berjalan | Tidak ada perubahan pada `Live.razor`, `Playback.razor`, `cctvPlayer.js`, token/proxy HLS/WHEP. Belum diuji runtime. |

### Langkah uji untuk owner

1. Jalankan `alter_98_cctv_tv.sql` lalu `sp_98_cctv_tv.sql` di DB target; jalankan sekali lagi (harus tanpa error).
2. Deploy API lalu Client.
3. Di PC (browser biasa) buka `http://192.168.8.233/cctv-tv/` → kode `TV-XXXX` tampil.
4. Di Terakarsa → CCTV → TV: permintaan muncul (≤ 10 detik), kode sama → isi nama → Terima. Browser TV pindah ke live ≤ 5 detik.
5. Atur: layout 3×3, ganti 10 detik, pilih 3 kamera berurutan → Simpan → TV ikut ≤ 30 detik.
6. Hapus centang "TV aktif" → TV "TV dinonaktifkan", tab Network tidak ada request video lagi. Centang lagi → live.
7. Cabut izin → TV "Izin TV ini dicabut". Tekan Enter di browser TV → kembali menunggu persetujuan dengan kode yang sama.
8. DevTools Console di browser TV: `localStorage.setItem('cctvTv.secret','salah-salah-salah-1')` lalu reload → register ditolak "sudah terdaftar dengan rahasia lain" (state 401). Hapus kedua key `cctvTv.*` untuk kembali sebagai TV baru.
9. Buka `https://app.terakarsa.id/cctv-tv/` dari HP (data seluler) → setelah diterima: "hanya boleh dibuka di jaringan pabrik". Centang "Boleh dibuka dari luar pabrik" → live via HLS.
10. Login user tanpa module CCTV → tab TV tidak ada; `GET api/cctv/tv-admin` 403.

## 5. Menyimpang dari prompt / keputusan sendiri

- **SQL dijalankan owner, bukan dari sesi ini** (lihat butir 1). Seri 91–94 menjalankan script ke
  `TKA001/TerakarsaDB`; di sesi ini perintah itu ditolak pengaman, jadi script hanya ditulis.
- **`created_by` TV** memakai `Station:SystemUserId` apa adanya (tidak ada key `Cctv:TvSystemUserId`
  atau user sistem baru) — sesuai §0 "TV memakai cara yang sama".
- **Live yang sesekali gagal poll tidak langsung diputus**: layar "Tidak bisa terhubung ke server"
  baru tampil setelah 3 kali gagal berturut-turut (±30 detik); sebelum itu stream yang masih
  jalan dibiarkan. Kalau belum live, layar error langsung tampil. Coba lagi tiap 10 detik, tanpa menumpuk request.
- **WebRTC hanya untuk TV di LAN** (`network = LAN` dari `state`). Dari luar langsung HLS:
  jawaban SDP WHEP memuat kandidat ICE berisi IP server — tidak dikirim ke TV di luar pabrik.
  Di LAN perilakunya sama dengan halaman Live (SDP via proxy API).
- **Daftar kamera saat "Semua kamera" dicentang**: pilihan lama di `tv_device_cameras` dibiarkan,
  supaya bisa dipakai lagi kalau "Semua" dimatikan. Tidak dikirim ke TV selama `all_cameras = 1`.
- **Kamera tidak tampil (is_visible = 0) yang pernah dipilih** tidak muncul di form; menyimpan
  form akan melepasnya dari daftar TV (memang tidak pernah dikirim ke TV).
- **UPDATE hanya untuk TV APPROVED**; TV ditolak/dicabut di daftar hanya punya tombol "Hapus".
- **`TvPageRedirect.razor`** (route Blazor `/cctv-tv`) tambahan untuk dev server Blazor yang tidak
  menyajikan `/cctv-tv/` sebagai folder. Di IIS route ini tidak pernah tersentuh.
- **`cctv.css` versi** di `index.html` dinaikkan ke `20261125tv` supaya CSS tab TV terambil.

## 6. Temuan yang perlu diputuskan Ivander

1. ~~Jalankan SQL di DB target~~ — sudah dijalankan owner 2026-11-25.
2. **`Cctv:TvLanCidrs` default `192.168.8.0/22`** = 192.168.8.0–192.168.11.255. Kalau TV di pabrik
   memakai subnet lain (mis. hotspot), tambahkan di appsettings server. Request dari Tailscale
   (100.64.0.0/10) saat ini dianggap **luar** pabrik.
3. **API di mesin yang sama dengan MediaMTX?** Kalau API production (TKA001) bukan
   192.168.8.233, TV di LAN yang membuka `http://192.168.8.233/cctv-tv/` memanggil API di
   `192.168.8.233:5281` (aturan alamat sama dengan Client) — pastikan API memang ada di host itu,
   sama seperti Client biasa.
4. **Rate limit `cctv-tv` 120/menit per IP.** Banyak TV di luar pabrik di belakang satu IP publik
   (mis. satu kantor) masih cukup untuk ±10 TV; naikkan kalau perlu.
5. `appsettings.json` server production: tambahkan `TvLanCidrs` kalau file server tidak ikut ter-deploy (kosong = bawaan yang sama).

## 7. Tambahan setelah laporan (2026-11-25, permintaan owner)

- Persiapan halaman berikutnya 5 detik sebelum ganti (grid tak terlihat, lalu ditukar), juga untuk 3×3.
- Hitungan halaman mulai setelah semua kamera online tampil / menyerah, paling lambat 20 detik
  (menggantikan "video pertama / 8 detik").
- Remote: OK = jeda + sorot kamera, OK lagi = layar penuh, ← → di layar penuh = kamera lain,
  Back mundur satu langkah (`window.cctvTvBack()`, dipanggil app TV 1.3).
- TV di lapangan hanya menampilkan 2 dari 4 kamera (sisanya "Menyambung…" terus). Untuk diuji:
  [alter_98b_cctv_tv_options.sql](../../sql/cctv/alter_98b_cctv_tv_options.sql) menambah layout
  `1X2` (2 kamera berdampingan), `stream_mode` (`AUTO` / `HLS` saja), dan `preload_next`
  (saklar persiapan halaman) per TV; SP di [sp_98_cctv_tv.sql](../../sql/cctv/sp_98_cctv_tv.sql)
  diperbarui. Kalau tetap gagal: rencana video mosaik dari server (prompt tersendiri).
- Halaman TV sekarang `cctvTv.js?v=98f`.
