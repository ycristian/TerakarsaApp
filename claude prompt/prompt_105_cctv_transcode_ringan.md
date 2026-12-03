# Prompt 105 — Transcode ffmpeg kamera H.265 dibuat ringan & otomatis

## Latar belakang (dari log server 3 Des 2026)
- cam8_87 (EZVIZ E4p 360, fisheye) mengirim H.265 2320×2320 15 fps. Agar bisa tampil di browser, MediaMTX menjalankan ffmpeg lewat `runOnAvailable` untuk transcode ke path `cam8_87_h264` (hevc → libx264, resolusi penuh, preset default).
- Akibatnya ffmpeg hanya mampu 10–13 fps, MediaMTX mencatat `reader is too slow, discarding 146 frames`, dan ffmpeg sempat mati lalu jalan lagi (`runOnAvailable command exited`).
- Kamera juga kehilangan ribuan paket RTP lewat WiFi (sudah TCP), jadi decoder sering error `Could not find ref with POC` dan log ffmpeg membanjiri console server.
- Koneksi RTSP sudah TCP di kedua jalur. Jangan ubah transport.

## Langkah awal (wajib, laporkan sebelum mengubah)
- Cari di mana Terakarsa membentuk konfigurasi `runOnAvailable` / command ffmpeg untuk path kamera (push ke API MediaMTX, Prompt 101/102), dan bagaimana menentukan kamera mana yang di-transcode (hardcode cam8_87, kolom di DB, atau berdasar codec).
- Cek apakah frontend dewarp fisheye (Prompt 102) membaca `cam8_87_h264` dan bergantung pada resolusi tertentu.

## Perubahan
1. **Transcode hanya bila perlu**
   - Tambah kolom di `cctv.cameras` (script migrasi di folder `sql/`, sesuai pola yang ada): `transcode_h264` bit, default 0. Set 1 untuk cam8_87.
   - Tampilkan sebagai toggle di Master Kamera. Hak edit sama dengan field kamera lain.
   - Tampilkan juga codec aktual dari API MediaMTX (`/v3/paths/get/<path>` → tracks). Beri peringatan "H.265 — tidak tampil di browser, aktifkan transcode atau ganti ke H.264 di app EZVIZ" kalau codec H.265 tapi transcode mati.
   - `runOnAvailable` hanya dipasang untuk kamera dengan `transcode_h264 = 1`. Kalau toggle dimatikan, push ulang supaya `runOnAvailable` hilang dan path `_h264` tidak dipakai. Frontend kembali ke path asli.
2. **Argumen ffmpeg yang ringan** (satu helper, dipakai di semua tempat):
   ```
   ffmpeg -hide_banner -loglevel error -nostats
     -rtsp_transport tcp -fflags +genpts+discardcorrupt -i rtsp://localhost:8554/<path>
     -an
     -vf "scale='min(1280,iw)':-2"
     -c:v libx264 -preset ultrafast -tune zerolatency -profile:v main
     -g 30 -bf 0 -b:v 1500k -maxrate 2000k -bufsize 2000k
     -f rtsp -rtsp_transport tcp rtsp://localhost:8554/<path>_h264
   ```
   - Batas lebar maksimum (default 1280) jadikan setting per kamera atau konstanta yang mudah diubah. Pastikan dewarp Prompt 102 tetap benar di resolusi yang lebih kecil, karena gambar tetap persegi dan proporsinya sama.
   - Kalau server punya encoder hardware yang terbukti jalan (`h264_qsv` / `h264_nvenc` / `h264_amf`), boleh dipakai dengan fallback ke libx264. Uji dulu dengan `ffmpeg -encoders` dan encode singkat, jangan diasumsikan.
3. **Tahan banting**
   - Pastikan MediaMTX me-restart ffmpeg otomatis bila mati (`runOnAvailableRestart: true`).
   - Log ffmpeg cukup level error. Jangan biarkan error decoder membanjiri console.

## Batasan
- Jangan ubah transport RTSP, rekaman, kualitas sub/main (Prompt 97), kredensial (Prompt 101), lokasi drive (Prompt 103), atau masa simpan (Prompt 104).
- Jangan ubah mediamtx.yml. Semua lewat push API yang sudah ada.

## Cara uji
- Build sukses, migrasi jalan, cam8_87 bertanda transcode di Master Kamera.
- GET /v3/config/paths/get/cam8_87 → `runOnAvailable` memakai argumen baru. Kamera lain tidak punya `runOnAvailable`.
- Jalankan 10 menit: `fps` ffmpeg stabil ±15, tidak ada `reader is too slow`, tidak ada `runOnAvailable command exited`.
- CPU server saat transcode dicatat sebelum dan sesudah perubahan.
- CCTV Live dan TV: cam8_87 tampil dan dewarp 5 arah tetap benar.
- Matikan toggle → dalam ≤30 detik `runOnAvailable` hilang dari MediaMTX. Nyalakan lagi → kembali jalan.

## Urutan deploy
1. Jalankan script SQL migrasi secara manual.
2. Deploy API + Client.
3. Tunggu push ulang (≤30 detik), lalu cek `runOnAvailable` cam8_87 lewat API MediaMTX.

## Laporan
Tulis ke `claude prompt/report/prompt_105_report.md` berisi file yang diubah, letak konfigurasi ffmpeg yang ditemukan, encoder yang dipakai, CPU dan fps sebelum/sesudah, dan hasil uji.
