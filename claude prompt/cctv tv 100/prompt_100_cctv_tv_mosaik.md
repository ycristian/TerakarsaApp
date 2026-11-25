# Prompt 100 — TV CCTV: video gabungan (mosaik) dari server

Lanjutan Prompt 98–99. Baca dulu: `CctvTvDeviceController`, `CctvTvService`, `CctvMediaMtxClient`
(bagian Prompt 97: `/v3/config/paths/get|patch`), `CctvCameraService.SyncAsync`, `wwwroot/cctv-tv/cctvTv.js`,
`Pages/Cctv/Tv.razor`, `sql/cctv/sp_98_cctv_tv.sql`, `alter_98b_cctv_tv_options.sql`.

## Latar belakang (sudah diuji owner, 2026-11-25)

TV Changhong (MediaTek MT9676, Android TV 14, 32-bit) hanya memberi **2 decoder video** ke WebView
(log ADB: `media_codec_video_decoder: Unable to allocate codec` untuk video ke-3). WebView Android tidak
punya decoder H.264 software. Akibatnya 2×2 hanya menampilkan 2 kamera; HLS saja tidak menolong.

Server CCTV = TKA001 (i3-12100 4C/8T, 16 GB, Intel UHD 730), MediaMTX (`D:mediamtx`) + API di mesin yang sama.
`runOnReady` path `<kamera>_h264` yang sudah jalan memakai `ffmpeg -rtsp_transport tcp -i
rtsp://localhost:8554/<path> -c:v libx264 -preset veryfast -tune zerolatency -g 15 -an -f rtsp
-rtsp_transport tcp rtsp://localhost:8554/<path>_h264` (ffmpeg dipanggil tanpa path).

## Tujuan

Per TV bisa dipilih **"Video gabungan dari server"**: untuk layout 2×2 / 3×3, server menyusun kamera satu
halaman menjadi **satu video H.264** (ffmpeg `xstack`), TV memutar 1 video per halaman. Decoder ke-2
dipakai untuk menyiapkan halaman berikutnya (tanpa jeda) atau layar penuh satu kamera lewat remote.

## Keputusan desain

- Path MediaMTX mosaik dibuat API lewat **API MediaMTX** (`POST /v3/config/paths/add/{name}`),
  bukan `mediamtx.yml`. `source: publisher` + `runOnDemand` ffmpeg (jalan hanya saat ditonton,
  berhenti sendiri `runOnDemandCloseAfter`). Konfigurasi lewat API hilang saat MediaMTX restart →
  API memastikan ulang path sebelum menerbitkan token.
- Nama path = `mos_` + 12 hex SHA-256 dari `layout|slot1|slot2|…` (slot = path kamera online, atau `-`
  untuk kamera offline / slot kosong). Isi sama = path sama (dipakai bersama antar TV). Kamera offline
  → kotak hitam (`lavfi color`), supaya satu kamera mati tidak menjatuhkan seluruh mosaik.
- Tiap kotak 640×360 (2×2 → 1280×720, 3×3 → 1920×1080), 15 fps, tanpa audio. Encoder & argumennya
  dari appsettings `Cctv:MosaicVideoArgs` (default `libx264 veryfast zerolatency`), supaya Quick Sync
  (`h264_qsv`) bisa dicoba tanpa ubah kode. `Cctv:MosaicFfmpeg` default `ffmpeg`.
- Perintah ffmpeg disusun TANPA spasi di dalam argumen dan tanpa tanda kutip (MediaMTX di Windows).
  Isi perintah hanya dari path kamera yang lolos `CctvPathRules` + angka — tidak ada input bebas.
- Token: `stream-tokens` menerima `mosaicPaths` selain `cameraIds`; hanya path mosaik yang dihitung
  ulang server untuk TV itu (status OK) yang diberi token.
- Path `mos_*` tidak boleh ikut "Ambil kamera baru dari server" (`SyncAsync`), sama seperti `_h264`.
- Path `mos_*` yang tidak dipakai > 60 menit dihapus dari konfigurasi MediaMTX (`/v3/config/paths/delete`)
  oleh hosted service tiap 10 menit.
- Nama kamera, kotak sorotan, "Kamera tidak terhubung" digambar halaman TV di atas video mosaik.
  Layar penuh (remote) = kotak mosaik diperbesar seketika (CSS), lalu stream kamera itu sendiri
  menimpanya begitu tampil.

## SQL — `sql/cctv/alter_100_cctv_tv_mosaic.sql` + perbarui `sp_98_cctv_tv.sql`, `create_schema_cctv.sql`

`cctv.tv_devices.mosaic bit not null default 0`. `SIS_Tv_Manage` UPDATE `@Mosaic`; `SIS_Tv_List/Get/State`
mengembalikan `Mosaic`.

## Batasan keras

- Jangan mengubah `mediamtx.yml`, path kamera, `runOnReady` `_h264`, Live, Playback, token/proxy HLS/WHEP.
- Alamat MediaMTX, URL RTSP kamera, dan perintah ffmpeg tidak pernah dikirim ke TV / browser / log.
- Mosaik hanya untuk TV ber-status OK; endpoint TV tetap tidak memberi akses selain live kamera TV itu.
- TV tanpa mosaik (default) berperilaku sama seperti sebelum prompt ini.

## Uji terima

1. Build sukses; SQL aman dijalankan dua kali.
2. TV Changhong, 2×2 + mosaik: keempat kamera tampil; ganti halaman tanpa "Menyambung…" (persiapan aktif).
3. 3×3 + mosaik: sembilan kamera tampil.
4. Kamera offline → kotak hitam "Kamera tidak terhubung", kamera lain tetap jalan; kamera kembali online
   → muncul dalam ±30 detik.
5. Remote: OK → jeda + sorot, OK → layar penuh (langsung tampil, lalu tajam), ← → kamera lain, Back × 2.
6. Tidak ada TV menonton → ffmpeg mosaik berhenti (Task Manager server) ±15 detik kemudian.
7. "Ambil kamera baru dari server" tidak menambahkan `mos_*`.
8. CPU server saat 1 TV 2×2 mosaik + persiapan: dicatat di laporan.

## Laporan

`claude prompt/report/100-cctv-tv-mosaik-report.md`: file dibuat/diubah + SQL, hasil uji, beban CPU
(kalau bisa diukur), hal yang perlu diputuskan Ivander. Jangan menulis kredensial kamera / MediaMTX.
