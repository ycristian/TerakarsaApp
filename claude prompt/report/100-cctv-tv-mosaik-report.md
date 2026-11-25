# Laporan Prompt 100 — TV CCTV: video gabungan (mosaik) dari server

| | |
|---|---|
| Tanggal | 2026-11-25 |
| Build | `dotnet build TerakarsaApp.slnx -v q` — **sukses**; `dotnet test TerakarsaApp.API.Tests` — **20/20 lulus** (7 baru) |
| SQL | **belum dijalankan** — owner menjalankan manual |
| Uji di server/TV | **belum diuji** — perintah ffmpeg mosaik belum pernah dijalankan (PC dev tidak punya ffmpeg) |

## Latar belakang (diukur lewat ADB)

TV Changhong: MediaTek **MT9676** (`ro.hardware=mt5896`), Android TV 14, 32-bit. Log saat video ke-3:
`media_codec_video_decoder: Unable to allocate codec` → `PIPELINE_ERROR_DECODE`. Decoder hardware yang
diberikan ke aplikasi = **2** (walau `media_codecs-mt5896.xml` menulis `concurrent-instances 16`).
WebView Android tidak punya decoder H.264 software. Server: TKA001 (i3-12100, 16 GB, UHD 730),
MediaMTX di `D:\mediamtx`, ffmpeg dipanggil `ffmpeg` (folder kerja MediaMTX).

## File dibuat / diubah

SQL (manual-run, idempotent):
- [sql/cctv/alter_100_cctv_tv_mosaic.sql](../../sql/cctv/alter_100_cctv_tv_mosaic.sql) — baru: `cctv.tv_devices.mosaic`.
- [sql/cctv/sp_98_cctv_tv.sql](../../sql/cctv/sp_98_cctv_tv.sql) — `@Mosaic` di UPDATE; `Mosaic` di List/Get/State.
- [sql/cctv/create_schema_cctv.sql](../../sql/cctv/create_schema_cctv.sql) — kolom `mosaic` (canonical + blok alter DB lama).

API:
- [Services/CctvMosaicService.cs](../../TerakarsaApp.API/Services/CctvMosaicService.cs) — baru: rencana halaman
  (`mos_<12 hex>`), perintah ffmpeg `xstack`, `EnsureAsync` (tambah path lewat API MediaMTX), pembersih tiap 10 menit.
- [Services/CctvMediaMtxClient.cs](../../TerakarsaApp.API/Services/CctvMediaMtxClient.cs) — opsi `Cctv:Mosaic*`;
  `ConfigPathExistsAsync`, `AddConfigPathAsync`, `DeleteConfigPathAsync`, `ListConfigPathNamesAsync`.
- [Controllers/CctvTvDeviceController.cs](../../TerakarsaApp.API/Controllers/CctvTvDeviceController.cs) — `state`
  mengirim `mosaic` + `mosaics[]`; `stream-tokens` menerima `mosaicPaths` (maks 2, hanya milik TV itu).
- [Services/CctvTvService.cs](../../TerakarsaApp.API/Services/CctvTvService.cs) — kolom `Mosaic`, ikut `configVersion`.
- [Services/CctvCameraService.cs](../../TerakarsaApp.API/Services/CctvCameraService.cs) — `mos_*` tidak ikut "Ambil kamera baru".
- [Program.cs](../../TerakarsaApp.API/Program.cs) — registrasi `CctvMosaicService` + `CctvMosaicCleanupService`.

Shared / Client / test:
- [TerakarsaApp.Shared/Cctv/CctvTvModels.cs](../../TerakarsaApp.Shared/Cctv/CctvTvModels.cs) — `CctvTvMosaicDto`, `Mosaic`, `MosaicPaths`.
- [Pages/Cctv/Tv.razor](../../TerakarsaApp.Client/Pages/Cctv/Tv.razor) — saklar "Video gabungan".
- [wwwroot/cctv-tv/cctvTv.js](../../TerakarsaApp.Client/wwwroot/cctv-tv/cctvTv.js), [cctvTv.css](../../TerakarsaApp.Client/wwwroot/cctv-tv/cctvTv.css), [index.html](../../TerakarsaApp.Client/wwwroot/cctv-tv/index.html) (`?v=100a`) — mode gabungan.
- [TerakarsaApp.API.Tests/CctvMosaicPlanTests.cs](../../TerakarsaApp.API.Tests/CctvMosaicPlanTests.cs) — baru.

Script SQL yang harus dijalankan manual (berurutan):
1. [sql/cctv/alter_100_cctv_tv_mosaic.sql](../../sql/cctv/alter_100_cctv_tv_mosaic.sql)
2. [sql/cctv/sp_98_cctv_tv.sql](../../sql/cctv/sp_98_cctv_tv.sql)

## Cara kerja

- **Server:** path `mos_<hash>` per halaman, dibuat lewat `POST /v3/config/paths/add` dengan
  `source: publisher`, `runOnDemand` = ffmpeg, `runOnDemandRestart`, `runOnDemandStartTimeout 20s`,
  `runOnDemandCloseAfter 15s`, `record: false`. ffmpeg membaca kamera dari RTSP lokal MediaMTX
  (H.264 maupun H.265), tiap kotak 640×360 (2×2 → 1280×720, 3×3 → 1920×1080), 15 fps, `libx264 veryfast`
  3 Mbps, lalu publish ke `rtsp://localhost:8554/mos_…`. Kamera offline → kotak hitam (`lavfi color`).
  Hash dari layout + path per kotak: isi sama = path sama (dipakai bersama antar TV).
- **Pastikan ulang:** konfigurasi lewat API hilang saat MediaMTX restart → `EnsureAsync` (cache 60 detik)
  sebelum setiap token mosaik. Pembersih menghapus `mos_*` yang tidak dipakai > 60 menit (nama yang belum
  dikenal, mis. setelah API restart, diberi tenggang dulu).
- **TV:** satu `<video>` per halaman di bawah kotak label. Halaman berikutnya disiapkan 8 detik sebelum ganti
  (ffmpeg perlu membuka semua kamera dulu). Layar penuh lewat remote: video gabungan langsung diperbesar ke
  kotak itu (CSS `scale/translate`), lalu stream kamera itu sendiri (decoder ke-2) menimpanya saat tampil.
  Kamera online/offline berubah → path mosaik berubah → halaman disusun ulang pada poll berikutnya (≤ 30 detik).

## Hasil uji terima

| # | Butir | Hasil |
|---|---|---|
| 1 | Build + SQL dua kali | Build **lulus**; unit test rencana mosaik **lulus**. SQL belum dijalankan. |
| 2–5 | Tampilan di TV (2×2, 3×3, offline, remote) | **Belum diuji** — butuh deploy + TV. |
| 6 | ffmpeg berhenti saat tidak ditonton | **Belum diuji** — cek Task Manager server. |
| 7 | `mos_*` tidak ikut "Ambil kamera baru" | Kode: filter di `SyncAsync`. Belum diuji runtime. |
| 8 | Beban CPU | **Belum diukur.** Perkiraan: 2×2 ±15–30% satu core, 3×3 ±40–70% satu core (libx264 veryfast). |

## Hal yang perlu diputuskan / dicek Ivander

1. **Perintah ffmpeg belum pernah dijalankan.** Kalau mosaik tidak muncul, jalankan perintah dari log/API di
   server secara manual untuk melihat error ffmpeg (`-loglevel error` → muncul di log MediaMTX).
2. **Quick Sync** (`h264_qsv`) belum dipakai. Cek: `& "D:\mediamtx\ffmpeg.exe" -hide_banner -encoders | findstr /i qsv`.
   Kalau ada, isi `Cctv:MosaicVideoArgs` di appsettings server, mis.
   `-c:v h264_qsv -preset veryfast -b:v 3M -g 30` — tanpa ubah kode.
3. Kamera ber-kualitas rekaman **Main** (1080p) ikut didekode 1080p oleh ffmpeg mosaik → beban CPU lebih besar.
4. Gambar mosaik ±1–3 detik lebih telat dari Live.

## Uji di server (2026-11-25, setelah deploy pertama)

Diuji langsung ke MediaMTX (v1.21.3) + API production memakai TV uji (didaftarkan, diterima lewat SP,
lalu dihapus lagi) dan path uji `mos_uji*` (dihapus lagi).

1. **API production tidak bisa memakai API MediaMTX** — `Cctv:MtxApiBaseUrl` server = `http://192.168.8.233:9997`
   (bukan localhost) → MediaMTX minta user `tmos`, password tidak diisi di server → ditolak. Akibat: status
   kamera "tidak diketahui", sinkron kualitas Prompt 97 tidak pernah jalan, `stream-tokens` mosaik 503.
   **Diperbaiki owner:** `MtxApiBaseUrl` → `http://127.0.0.1:9997` + `iisreset`. Setelahnya path `mos_…`
   dibuat API (`stream-tokens` 200) dan status kamera terbaca (28 dari 29 path siap).
2. **ffmpeg tidak ada di server.** Owner memasang ffmpeg 9.1 (gyan.dev essentials) di `D:\mediamtx\ffmpeg.exe`.
   MediaMTX (Go) mencari perintah **hanya lewat PATH Windows**, bukan di folder `mediamtx.exe` → `ffmpeg`
   tanpa path tetap gagal ("source has timed out"). Dengan path lengkap `D:/mediamtx/ffmpeg.exe` jalan.
   Ini juga sebab `cam8_85_h264` (runOnReady di `mediamtx.yml`) tidak pernah aktif.
3. **Quick Sync (`h264_qsv`) jalan.** Perintah mosaik sungguhan (kamera asli + `cam8_85` H.265, xstack,
   `h264_qsv`) → path `ready`, track H264.
4. **Waktu mulai mosaik dari nol:** 2×2 ±13 detik → ±9 detik setelah `-analyzeduration 1000000
   -probesize 500000` per input; 3×3 ±14 detik. Persiapan halaman TV: 12 detik (2×2) / 18 detik (3×3).
   Halaman TV `?v=100b`.

Setelan server yang dibutuhkan (`appsettings.json` API, bagian `Cctv`, lalu `iisreset`):

```
"MosaicFfmpeg": "D:/mediamtx/ffmpeg.exe",
"MosaicVideoArgs": "-c:v h264_qsv -preset veryfast -pix_fmt nv12 -b:v 3M -maxrate 3M -bufsize 6M -g 30",
```

dan di `mediamtx.yml` `runOnReady` `cam8_85` memakai `D:/mediamtx/ffmpeg.exe` (MediaMTX memuat ulang yml sendiri).

## Glitch & encoder (2026-11-25)

Di TV 3 dari 4 kotak glitch; di browser versi Quick Sync tidak bisa dibuka. Dibandingkan owner lewat
halaman WebRTC MediaMTX (path uji, sudah dihapus): v1 (stempel jam dinding + QSV) dan v2 (QSV) gagal,
v3 (libx264 zerolatency) lancar, **v4 (QSV `-profile:v main -bf 0 -look_ahead 0 -async_depth 1`) lancar
dan lebih cepat**. Sebab: Quick Sync bawaan memakai B-frame, tidak didukung WebRTC. Input ffmpeg tidak lagi
memakai `-use_wallclock_as_timestamps` / `-fflags nobuffer`. `MosaicVideoArgs` server:

```
"MosaicVideoArgs": "-c:v h264_qsv -preset veryfast -profile:v main -bf 0 -look_ahead 0 -async_depth 1 -pix_fmt nv12 -b:v 3M -maxrate 3M -bufsize 6M -g 30",
```

Juga: token mosaik menunggu path menyala (maks 20 detik) sebelum diberikan; hitung mundur di baris bawah TV.
