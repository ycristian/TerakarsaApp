# Prompt 98 — CCTV: TV CCTV (otorisasi TV, pengaturan per TV, halaman tampilan TV)

Lanjutan module CCTV (Prompt 91–97). Baca dulu kode yang sudah ada sebelum menulis apa pun:
schema `cctv`, `CctvCameraController`, `CctvCameraService`, `CctvStreamTokenService`,
`CctvHlsController`, `CctvWhepController`, `Pages/Cctv/Live.razor`, `Pages/Cctv/Shared/CctvTabs.razor`,
`wwwroot/js/cctvPlayer.js`, `wwwroot/css/cctv.css`. Ikuti pola, penamaan, dan cara otorisasi
yang sudah dipakai di sana.

Mockup: `claude prompt/cctv tv 98-99/mockup/` — `Main.dc.html` (halaman admin),
`TvOtorisasi.dc.html` (TV menunggu persetujuan), `TvLive.dc.html` (TV live 2×2).
Mockup hanya acuan isi dan susunan; gaya mengikuti halaman CCTV yang sudah ada.

## Tujuan

TV (Android TV, lewat app di Prompt 99) menampilkan CCTV **tanpa login user**. TV meminta
otorisasi, owner menerimanya di Terakarsa, lalu TV menampilkan kamera bergantian. Apa yang
tampil di tiap TV diatur dari halaman admin. TV bisa berada di jaringan pabrik maupun di luar
pabrik (lewat `app.terakarsa.id`).

## Keputusan desain (sudah dibahas dengan owner)

- Tanpa login user di TV. Pengamannya otorisasi per perangkat: TV punya ID + rahasia sendiri,
  server hanya menyimpan hash rahasia, dan TV baru bisa tampil setelah diterima admin.
- Otorisasi dengan cara **TV meminta, admin menerima** (bukan mengetik kode di TV). Kode pendek
  (mis. `TV-7K2M`) hanya untuk mencocokkan TV mana yang diterima.
- Per TV diatur: nama, aktif/nonaktif, boleh dari luar pabrik atau tidak, layout, lama ganti
  halaman, dan kamera mana yang tampil (semua atau pilihan).
- TV hanya **live**. Tidak ada playback, unduh, atau catatan kejadian dari TV.
- Yang boleh mengelola TV: user ber-module `CCTV` (sama dengan halaman CCTV lain). Jangan
  menambah module/permission baru.
- Halaman tampilan TV adalah **halaman statis ringan** (HTML + JS biasa), bukan halaman Blazor,
  supaya cepat dibuka di WebView TV dan tidak butuh sesi login.

## 0. Inspeksi dulu

- Cara perangkat stasiun mengisi `created_by` tanpa user (`Station:SystemUserId`) — TV memakai
  cara yang sama untuk baris yang dibuat oleh TV.
- Cara Client menurunkan alamat API dari alamat web (`*.terakarsa.id` → `api.terakarsa.id`;
  selain itu host sama, port 5281 http / 7130 https). Halaman TV memakai aturan yang sama;
  pakai ulang kodenya kalau bisa diakses dari JS biasa, kalau tidak tulis ulang seminimal mungkin.
- Cara API mengenali IP klien saat lewat Cloudflare Tunnel (header `CF-Connecting-IP`,
  forwarded headers di `Program.cs`). Dipakai di §3 untuk membedakan dalam/luar pabrik.
- Cara `Live.razor` + `cctvPlayer.js` memulai stream (WHEP dulu lalu HLS, pembaruan token).
  Halaman TV memakai `cctvPlayer.js` yang sama; **jangan** membuat pemutar kedua.
- Kebijakan CORS API: halaman TV dibuka dari origin yang sama dengan Client, jadi seharusnya
  sudah tercakup. Catat di laporan kalau perlu perubahan.

## 1. SQL — `sql/cctv/` (file manual-run, idempotent)

File baru `alter_98_cctv_tv.sql` + `sp_98_cctv_tv.sql`; perbarui `create_schema_cctv.sql`.

### `cctv.tv_devices`

| Kolom | Keterangan |
|---|---|
| `tv_id` | identity, PK |
| `device_uid` | GUID dari app (string 32), unik (filtered index `deleted_at IS NULL`) |
| `secret_hash` | SHA-256 rahasia perangkat (hex). Rahasia asli tidak pernah disimpan |
| `display_code` | kode pendek untuk dicocokkan, format `TV-XXXX` (huruf besar + angka tanpa `0 O 1 I`), unik di antara baris hidup |
| `name` | nama TV, diisi admin saat menerima (nullable sebelum diterima) |
| `status` | `PENDING` / `APPROVED` / `REJECTED` / `REVOKED`, CHECK constraint |
| `is_active` | bit, default 1 (saklar sementara tanpa mencabut izin) |
| `allow_external` | bit, default 0 |
| `layout` | `1` / `2X2` / `3X3`, default `2X2`, CHECK |
| `rotate_seconds` | int, default 15, CHECK 10–600 |
| `all_cameras` | bit, default 1 |
| `device_info` | merek/model/versi Android dari app (nvarchar 200, nullable) |
| `last_seen_at`, `last_ip`, `last_network` | terakhir terlihat; `last_network` = `LAN` / `INTERNET` |
| `requested_at`, `decided_at`, `decided_by` | waktu minta, waktu & user yang menerima/menolak/mencabut |
| kolom audit standar + soft delete | sesuai CLAUDE.md |

### `cctv.tv_device_cameras`

`tv_id`, `camera_id`, `sort_order`, audit + soft delete. Dipakai hanya kalau `all_cameras = 0`.

### SP (schema `cctv`, prefix `SIS_`)

- `cctv.SIS_Tv_Manage` dengan `@Action`: `REGISTER` (dari TV), `APPROVE`, `REJECT`, `REVOKE`,
  `UPDATE` (pengaturan + daftar kamera), `DELETE` (soft), `SEEN` (perbarui terakhir terlihat).
- `cctv.SIS_Tv_List`, `cctv.SIS_Tv_Get` (untuk admin), `cctv.SIS_Tv_State` (untuk TV: status +
  pengaturan + daftar kamera yang boleh tampil, urut).
- Aturan `REGISTER`:
  - `device_uid` belum ada → buat baris `PENDING`, buat `display_code`.
  - Sudah ada dan `secret_hash` sama → kembalikan baris itu apa adanya (TV membuka ulang app).
    Kalau statusnya `REJECTED`/`REVOKED` dan TV meminta lagi → kembali `PENDING`, `requested_at` baru.
  - Sudah ada tapi `secret_hash` beda → tolak (`DITOLAK|`), jangan timpa.
  - Baris `PENDING` yang lebih dari 24 jam tidak terlihat dihapus otomatis (soft) saat
    `REGISTER` berikutnya; maksimal 20 baris `PENDING` hidup — lebih dari itu `REGISTER` ditolak
    (endpoint ini terbuka ke internet, jangan sampai bisa dibanjiri).
- Daftar kamera untuk TV:
  - `all_cameras = 1` → semua kamera yang tampil di CCTV Live (aturan "visible"/aktif yang sama
    dengan `SIS_Camera_List`), urutan sama dengan Master Kamera. Kamera baru otomatis ikut.
  - `all_cameras = 0` → hanya yang ada di `tv_device_cameras`, urut `sort_order`.
  - Kamera yang sudah dihapus/nonaktif tidak pernah dikirim ke TV.
- `SEEN` dipanggil paling sering sekali per 30 detik per TV (batasi di API), supaya tabel tidak
  ditulis tiap polling.

## 2. API

DTO di `TerakarsaApp.Shared/Cctv/CctvTvModels.cs`.

### Untuk TV — `CctvTvDeviceController`, `api/cctv/tv` (`[AllowAnonymous]`, rate limit sendiri)

Identitas TV dikirim lewat header `X-Tv-Device` (uid) dan `X-Tv-Secret` (rahasia). Server
membandingkan hash dengan perbandingan waktu-tetap. Rahasia tidak pernah ditulis ke log.

- `POST api/cctv/tv/register` body `{ deviceInfo }` → `{ status, displayCode }`.
- `GET api/cctv/tv/state` → satu jawaban untuk semua keadaan:
  - `status`: `PENDING` / `REJECTED` / `REVOKED` / `NONAKTIF` (`is_active = 0`) /
    `LUAR_DITOLAK` (dibuka dari luar padahal `allow_external = 0`) / `OK`.
  - Kalau `OK`: `name`, `layout`, `rotateSeconds`, `cameras: [{ cameraId, name, area, path, online, videoCodec }]`,
    dan `configVersion` (berubah tiap pengaturan/daftar kamera berubah — TV memakainya untuk tahu
    kapan harus menyusun ulang grid).
  - TV tidak dikenal (uid tidak ada / rahasia salah) → 401.
- `POST api/cctv/tv/stream-tokens` body `{ cameraIds: [] }` → token stream per kamera
  (`CctvStreamTokenService.Create`), **hanya** untuk kamera yang ada di daftar TV itu dan hanya
  saat status `OK`. Maksimal 9 kamera per panggilan. `userId` token = user sistem (§0).

### Dalam / luar pabrik

Request dianggap **dalam pabrik** kalau tidak membawa header Cloudflare (`CF-Connecting-IP`)
**dan** IP asalnya ada di `Cctv:TvLanCidrs` (default `["192.168.8.0/22", "127.0.0.1/32"]`).
Selain itu dianggap luar. Jangan percaya header lain dari klien untuk keputusan ini.
Hasilnya disimpan di `last_network`.

### Untuk admin — `CctvTvController`, `api/cctv/tv-admin` (`[Authorize]` + `[RequireModule("CCTV")]`)

- `GET` daftar TV (pending dulu), `GET {id}` detail + daftar kamera.
- `POST {id}/approve` body `{ name }` (nama wajib), `POST {id}/reject`, `POST {id}/revoke`.
- `PUT {id}` pengaturan: nama, aktif, boleh dari luar, layout, lama ganti, semua kamera / daftar
  kamera berurutan.
- `DELETE {id}` (soft).
- Status "Online" di daftar = `last_seen_at` < 90 detik yang lalu (dihitung di server).

## 3. Halaman tampilan TV — `TerakarsaApp.Client/wwwroot/cctv-tv/`

`index.html` + `cctvTv.js` + `cctvTv.css`. Memuat `lib/hls.js` dan `js/cctvPlayer.js` yang sudah
ada. Tanpa Blazor, tanpa library baru, tanpa CDN. Pastikan `/cctv-tv/` disajikan sebagai file
statis dan tidak jatuh ke fallback Blazor (cek `web.config` / aturan rewrite).

### Identitas perangkat

- Kalau ada `window.TerakarsaTv` (jembatan dari app Android, Prompt 99): ambil
  `JSON.parse(TerakarsaTv.getDevice())` → `{ uid, secret, info }`.
- Kalau tidak ada (dibuka di browser biasa, dipakai untuk uji): buat uid + rahasia acak
  (`crypto.getRandomValues`), simpan di `localStorage`, `info` = "Browser". Halaman tetap harus
  diterima admin seperti TV biasa.

### Layar

- **Menunggu persetujuan** (mockup `TvOtorisasi`): kode besar, cek `state` tiap 5 detik.
- **Ditolak / izin dicabut**: pesan singkat + cek tiap 30 detik. Tombol OK/Enter pada remote =
  minta ulang (`register`).
- **Nonaktif**: "TV ini dinonaktifkan dari Terakarsa." Cek tiap 30 detik.
- **Luar ditolak**: "TV ini hanya boleh dibuka di jaringan pabrik." Cek tiap 30 detik.
- **Tidak bisa terhubung ke server**: pesan + coba lagi tiap 10 detik, tanpa menumpuk request.
- **Live** (mockup `TvLive`):
  - Grid sesuai layout (`1`, `2X2`, `3X3`), 16:9, memenuhi layar, tanpa scroll.
  - Label nama kamera di pojok tiap kotak; kamera offline / gagal → "Kamera tidak terhubung"
    (jangan diminta stream-nya kalau `online = false`).
  - Kamera dibagi per halaman sesuai layout dan berganti tiap `rotateSeconds`. Hitungan waktu
    halaman dimulai setelah video pertama di halaman itu tampil, atau paling lambat 8 detik
    setelah halaman dibuka (HLS dari luar pabrik butuh beberapa detik untuk mulai).
  - Kalau jumlah kamera ≤ isi satu halaman: tidak berganti, stream tidak diputus.
  - Ganti halaman: `stopAll()` dulu, baru mulai halaman berikutnya. Tidak pernah lebih dari 9
    stream bersamaan.
  - Baris bawah tipis: nama TV · "Halaman x / y" · tanggal & jam.
  - Cek `state` tiap 30 detik. `configVersion` berubah → susun ulang dari halaman 1. Status
    berubah dari `OK` → hentikan semua stream dan pindah layar.
  - Token stream diminta per halaman dan diperbarui sebelum kedaluwarsa (cara yang sama dengan
    `Live.razor`).
  - Remote: panah kiri/kanan = halaman sebelumnya/berikutnya (hitungan waktu diulang). Tidak ada
    elemen yang butuh mouse.
  - Video `muted`, `autoplay`, `playsinline`. Tanpa audio.
  - Muat ulang halaman otomatis tiap 6 jam (saat pergantian halaman) untuk mencegah memori
    menumpuk di WebView TV.
- Semua teks cukup besar untuk dibaca dari jarak 3 meter di layar 1920×1080; latar gelap.

## 4. Halaman admin — `/cctv/tv` (Blazor)

Tab baru "TV" di `CctvTabs`. Isi sesuai mockup `Main.dc.html`:

- **Menunggu persetujuan**: kartu per TV (kode, info perangkat, dalam/luar pabrik + IP, waktu
  minta) dengan tombol **Terima** (isi nama dulu) dan **Tolak**. Daftar ini diperbarui sendiri
  tiap 10 detik selama halaman terbuka.
- **TV terdaftar**: nama, kode, akses (dalam/luar pabrik terakhir), kamera ("Semua (27)" /
  "6 dipilih"), layout, ganti tiap, status (Online / Terakhir HH.mm / Nonaktif), tombol Atur.
- **Pengaturan TV** (modal atau panel, ikuti pola form CCTV yang ada): nama, layout, lama ganti
  (10–600 detik), TV aktif, boleh dibuka dari luar pabrik, "Semua kamera" atau daftar centang
  kamera dengan urutan yang bisa diubah (naik/turun), tombol **Cabut izin TV ini** (konfirmasi
  dua klik) dan **Simpan**.
- Teks bantu di form: "Perubahan berlaku di TV dalam ±30 detik." dan, di bawah pilihan luar
  pabrik: "Dari luar pabrik gambar lebih telat dan memakai internet pabrik. Pilih kamera
  seperlunya."

## Batasan keras (tidak boleh dilanggar)

- Jangan mengubah cara live view, token stream, proxy HLS/WHEP, playback, atau `mediamtx.yml`.
  `cctvPlayer.js` boleh ditambah fungsi kecil kalau perlu, tapi perilaku untuk `Live.razor`
  tidak boleh berubah.
- Alamat MediaMTX (`192.168.8.233:88xx`) dan URL sumber RTSP tidak boleh dikirim ke TV.
- Rahasia perangkat tidak disimpan di database (hanya hash), tidak ditulis ke log, dan tidak
  pernah dikirim balik oleh API.
- Endpoint TV tidak boleh memberi akses ke apa pun selain live kamera yang diizinkan untuk TV itu.
- Jangan mengubah schema selain `cctv`, dan jangan mengubah SP di luar module CCTV.
- Polling TV (`state`, `stream-tokens`) tidak masuk log aktivitas user.
- Jangan menambah library UI/JS baru.

## Tidak termasuk prompt ini

- App Android TV (Prompt 99).
- Update otomatis APK TV.
- "Channel" (kumpulan kamera bernama yang dipakai banyak TV), jadwal tampil, dan layout campuran.
- Peta pabrik.

## Uji terima

Pakai browser biasa sebagai "TV" (buka `/cctv-tv/`).

1. Build sukses; script SQL aman dijalankan dua kali.
2. Buka `/cctv-tv/` → layar Menunggu persetujuan dengan kode. Di `/cctv/tv` permintaan muncul
   dengan kode yang sama dalam ≤ 10 detik.
3. Terima dengan nama → dalam ≤ 5 detik layar TV berganti ke live, kamera bergantian.
4. Ubah layout / lama ganti / pilihan kamera → TV mengikuti dalam ≤ 30 detik.
5. Nonaktifkan → TV menampilkan pesan nonaktif dan semua stream berhenti (cek tab Network).
   Aktifkan lagi → live kembali.
6. Cabut izin → TV menampilkan "izin dicabut"; `stream-tokens` menjawab 401/403.
7. `state` dan `stream-tokens` dengan uid benar tapi rahasia salah → 401. Token untuk kamera di
   luar daftar TV → ditolak.
8. `allow_external = 0` lalu buka lewat `https://app.terakarsa.id/cctv-tv/` → "hanya boleh di
   jaringan pabrik". Centang boleh dari luar → live jalan (HLS).
9. `register` dipanggil berulang dengan uid acak → berhenti di 20 pending.
10. User tanpa module `CCTV` → `api/cctv/tv-admin` 403 dan tab TV tidak tampil.
11. CCTV Live dan Playback tetap berjalan seperti sebelumnya.

## Urutan deploy

1. Jalankan `alter_98_cctv_tv.sql` lalu `sp_98_cctv_tv.sql` secara manual.
2. Deploy API, lalu Client.
3. Jalankan uji terima 2–8.

## Laporan

Buat `claude prompt/report/98-cctv-tv-server-report.md` berisi: hasil inspeksi §0, file
dibuat/diubah (markdown link) + script SQL, hasil tiap butir uji terima (lulus / gagal / belum
diuji + alasan), hal yang menyimpang dari prompt dan alasannya, serta temuan yang perlu
diputuskan Ivander. Jangan menulis rahasia, token, atau isi `StreamTokenSecret`.
