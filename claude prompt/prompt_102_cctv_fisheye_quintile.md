# Prompt 102 — CCTV: kamera 360 (fisheye) ditampilkan 5 arah lurus ("Quintile")

Lanjutan module CCTV (Prompt 91–101). Baca dulu kode yang sudah ada sebelum menulis apa pun:
`Pages/Cctv/Live.razor`, `Playback.razor`, `Tv.razor`, `Shared/CctvEventButton.razor`,
`wwwroot/js/cctvPlayer.js` (pemutar, layar penuh, zoom kotak, mode dinding),
`CctvMosaicService.cs` (fungsi `Perintah`), `CctvCameraService`, `sql/cctv/sp_91_cctv_camera.sql`,
dan laporan `claude prompt/report/101-cctv-kamera-dari-db-report.md` (temuan 7 tentang `cam8_87`).
Ikuti pola, penamaan, dan cara otorisasi yang sudah dipakai di sana.

## Tujuan

Kamera `cam8_87` (EZVIZ E4p, serial `BF7686875`) adalah kamera fisheye 360° yang dipasang di
plafon. Stream RTSP-nya berupa gambar bulat. Aplikasi EZVIZ meluruskannya sendiri; Terakarsa
belum. Prompt ini membuat Terakarsa menampilkan kamera fisheye sebagai **5 potongan lurus dalam
satu kotak: 2 di atas, 3 di bawah** — sama dengan mode "Quintile Screen" di aplikasi EZVIZ.

## Keputusan owner (27 Nov 2026)

| Hal | Keputusan |
|---|---|
| Tampilan kamera fisheye | Langsung Quintile (5 arah). Tidak ada pilihan mode lain. |
| Grid Live | Kartu kamera langsung 5 arah, supaya semua area terlihat. |
| TV | Langsung lurus (5 arah) di **satu kotak** yang sama dengan kamera lain. |
| Melihat lebih jelas | Klik salah satu potongan untuk memperbesarnya. |
| Tata letak | Meniru aplikasi EZVIZ; tanpa mockup terpisah. |

## Latar belakang teknis

- `cam8_87`: H.265. Aliran sub 768×768, aliran main 2320×2320. Gambar berupa lingkaran penuh di
  dalam bingkai persegi; anggap lensa equidistant 180°, pusat di tengah bingkai, jari-jari =
  setengah lebar bingkai. Nilai ini dibuat bisa dikoreksi (lihat butir 1), jangan ditanam mati.
- Live browser memakai path `cam8_87_h264` (ffmpeg di server, lihat
  `sql/cctv/update_cctv_cam8_87_h264.sql`). Rekaman tetap dari `cam8_87` (H.265, bulat utuh).
- **Rekaman tidak diluruskan.** Pelurusan hanya saat ditampilkan, supaya saat playback user
  tetap bisa melihat ke arah mana pun.
- Satu "arah pandang" = `pan` (derajat keliling 0–360), `tilt` (derajat dari tegak lurus ke
  bawah: 0 = lurus ke lantai, 90 = mendatar), dan `fov` (lebar sudut pandang). Definisi ini
  **satu** dan dipakai bersama oleh pelurusan di browser dan di server (mosaik TV), supaya
  hasilnya sama.

## Yang dikerjakan

### 1. SQL (file manual-run di `sql/cctv/`, tidak dieksekusi otomatis)

`alter_102_cctv_fisheye.sql`, idempotent. Tambah ke `cctv.cameras`:

- `lens_type` varchar NOT NULL default `NORMAL`, CHECK `NORMAL|FISHEYE`.
- `fisheye_json` nvarchar(max) NULL — pengaturan fisheye kamera itu:
  `{"cx":0.5,"cy":0.5,"r":0.5,"fov":180,"views":[{"pan":..,"tilt":..,"fov":..} ×5]}`.
  NULL = pakai bawaan: lingkaran penuh di tengah, lima arah `pan` 0/72/144/216/288,
  `tilt` 45, `fov` 75. Tetapkan bawaan di **satu** tempat di kode (Shared).

Perbarui `create_schema_cctv.sql` dan SP baca/simpan kamera yang ada. Validasi isi
`fisheye_json` di API (jumlah view tepat 5, rentang angka wajar); JSON tidak valid ditolak
dengan pesan Indonesia.

### 2. Pelurusan di browser

File baru `wwwroot/js/cctvFisheye.js` (WebGL murni, **tanpa library tambahan**):

- Menerima elemen `<video>` yang sudah diputar `cctvPlayer` dan sebuah kotak; membuat satu
  `<canvas>` di atas video. Video tetap sumbernya (satu decoder per kamera), tapi disembunyikan.
- Satu canvas, lima viewport, satu tekstur video. Tata letak: baris atas 2 potongan sama lebar
  (±55% tinggi), baris bawah 3 potongan sama lebar. Garis pemisah tipis antar potongan.
- Shader memetakan tiap piksel potongan (proyeksi perspektif biasa sesuai pan/tilt/fov) ke
  koordinat gambar fisheye. "Atas" tiap potongan mengarah ke luar lingkaran (pemasangan plafon),
  sehingga lantai di bawah dan dinding/kejauhan di atas — seperti di aplikasi EZVIZ.
- Menggambar hanya saat ada frame baru (`requestVideoFrameCallback` bila ada, kalau tidak
  `requestAnimationFrame`), dan berhenti saat video berhenti, kotak tidak terlihat, atau tab
  disembunyikan.
- Ukuran canvas mengikuti ukuran kotak dan `devicePixelRatio` (dibatasi supaya grid 12 kamera
  tidak berat).
- WebGL tidak tersedia atau context hilang → tampilkan video bulat asli seperti sekarang, dengan
  teks kecil "Tampilan 360 tidak didukung di perangkat ini". Jangan sampai kotak jadi hitam.

Perubahan di `cctvPlayer.js` seminimal mungkin (hanya kait untuk memasang/melepas fisheye saat
start/stop dan saat masuk/keluar layar penuh). Perilaku kamera `NORMAL` tidak boleh berubah.

### 3. Tempat tampil

- **Grid Live dan mode dinding:** kartu kamera fisheye langsung 5 arah. Klik kartu = layar penuh
  seperti kamera lain.
- **Layar penuh (Live):** 5 arah, besar. **Klik satu potongan → potongan itu memenuhi layar.**
  Dalam keadaan itu: seret = menoleh (pan/tilt), roda mouse / cubit = zoom (ubah fov, batasi
  30–110). Tombol kecil "Kembali ke 5 arah". Zoom kotak (seret rectangle) yang sudah ada
  **tidak dipakai** untuk kamera fisheye di layar penuh; untuk kamera `NORMAL` tetap seperti
  sekarang.
- **Playback** (`/cctv/playback`) dan popup **Lihat CCTV** (`CctvEventButton`): perilaku sama —
  5 arah, klik potongan untuk memperbesar, seret untuk menoleh. Kontrol putar, timeline, dan
  kecepatan tidak berubah.
- Arah yang diubah dengan menyeret hanya berlaku sementara (sampai halaman ditutup), kecuali
  disimpan lewat butir 4.

### 4. Master Kamera

Di form kamera (`/cctv/kamera` dan popup Ubah kamera di Live), satu komponen bersama:

- Pilihan "Jenis lensa": `Biasa` / `Fisheye 360 (plafon)`.
- Untuk fisheye: tombol **"Atur 5 arah"** membuka pratinjau live kamera itu dengan 5 potongan;
  tiap potongan bisa diseret dan di-zoom, lalu **Simpan** menulis `fisheye_json`.
  Ada "Kembalikan ke bawaan".
- Hak akses sama dengan hak edit kamera yang ada. Tidak ada permission baru.
- Badge kecil `360` di kartu Live dan baris Master Kamera.

### 5. TV

- **Halaman TV tanpa mosaik** (layout 1 dan 1X2, memakai `cctvPlayer.js` di WebView): pakai
  pelurusan browser yang sama.
- **Mosaik (Prompt 100):** di `CctvMosaicService.Perintah`, kotak untuk kamera fisheye diisi
  5 arah, dibuat ffmpeg dengan filter `v360` (input fisheye → output `flat`) lima kali dari satu
  input, lalu disusun 2 + 3 menjadi satu kotak 640×360, baru masuk `xstack` seperti kotak lain.
  Arah diambil dari `fisheye_json` kamera (atau bawaan). Input tetap path kamera asli
  (`cam8_87`), bukan `_h264`.
- Aturan penulisan perintah yang ada tetap berlaku: tanpa spasi di dalam satu argumen, tanpa
  tanda kutip, dan nama path = hash perintah (arah diubah → nama baru dengan sendirinya).
- Hasil mosaik harus **terlihat sama arahnya** dengan pelurusan browser untuk `fisheye_json`
  yang sama. Buktikan dengan satu frame uji: simpan satu gambar hasil ffmpeg dan satu tangkapan
  canvas browser, lampirkan perbandingannya di laporan.

## Batasan keras (tidak boleh dilanggar)

- Jangan mengubah rekaman, source kamera, path MediaMTX, sinkron path (Prompt 97/101),
  token stream, maupun `mediamtx.yml`.
- Jangan membuat path MediaMTX baru untuk pelurusan. Pelurusan di server **hanya** di dalam
  perintah mosaik yang sudah ada.
- Jangan menambah library JS/CSS/NuGet.
- Kamera `NORMAL` harus tampil dan berperilaku persis seperti sebelum prompt ini, di Live,
  dinding, Playback, popup Lihat CCTV, dan TV.
- Satu kamera tetap satu `<video>` / satu decoder. Jangan memutar stream yang sama lima kali.
- Perintah ffmpeg tetap tidak dikirim ke klien dan tidak ditulis ke log.
- Jangan mengubah schema selain `cctv`, dan jangan mengubah SP di luar module CCTV.

## Tidak termasuk prompt ini

- Mode lain (bulat + PiP, panorama 180, 4PTZ, column) dan pemasangan dinding.
- Zoom/menoleh memakai remote di TV.
- Mengganti kualitas `cam8_87` ke Main. Catat saja di laporan: beban CPU ffmpeg `_h264` saat
  kamera ini Main (2320×2320), dan apakah potongan terlihat jauh lebih tajam.
- Membuat path `_h264` otomatis (temuan 7 laporan 101).

## Uji terima

Pakai `cam8_87`.

1. Set jenis lensa Fisheye di Master Kamera → kartu di grid Live berubah menjadi 5 potongan
   lurus (2 + 3). Garis lurus di ruangan (tepi meja, garis lantai) terlihat lurus, tidak melengkung.
2. Kamera lain di halaman yang sama tampil seperti biasa.
3. Layar penuh → klik satu potongan → memenuhi layar; seret menoleh, roda mouse zoom;
   "Kembali ke 5 arah" bekerja. Di HP: cubit dan seret dengan jari.
4. "Atur 5 arah" → ubah dua arah → Simpan → muat ulang halaman: arah tersimpan. Buka dari
   perangkat lain: arah sama.
5. Playback rekaman `cam8_87`: 5 arah, bisa diperbesar dan menoleh; timeline dan kecepatan
   normal. Kalau rekaman H.265 tidak bisa diputar di browser, catat di laporan (bukan bagian
   prompt ini untuk memperbaikinya).
6. Popup Lihat CCTV untuk transaksi yang kameranya `cam8_87`: 5 arah.
7. Grid 12 kamera dengan `cam8_87` di dalamnya: tidak ada patah-patah yang nyata dibanding
   sebelum prompt ini (bandingkan pemakaian CPU browser, catat).
8. TV mosaik 2X2 berisi `cam8_87`: kotaknya 5 arah lurus, kotak lain normal; video gabungan
   siap dalam batas waktu yang sama dengan sebelumnya (catat detiknya dan beban CPU server).
9. TV layout 1 dengan `cam8_87`: 5 arah (atau gambar bulat + teks bila WebGL TV tidak ada; catat).
10. Matikan WebGL di browser (flag) → kartu menampilkan video bulat + teks, tidak hitam.
11. Unit test: validasi `fisheye_json`; nilai bawaan; pembuat potongan filter `v360` untuk satu
    arah (angka diformat invariant, tanpa spasi/kutip); susunan 2 + 3 pas 640×360.

## Urutan deploy

1. Jalankan `sql/cctv/alter_102_cctv_fisheye.sql` dan SP yang berubah, manual.
2. Deploy API dan Client.
3. Set `cam8_87` jenis lensa Fisheye dari Master Kamera, lalu atur 5 arah.
4. Uji 1–10.

## Laporan

Buat `claude prompt/report/102-cctv-fisheye-quintile-report.md` berisi:

- Ringkasan yang dikerjakan dan file yang berubah (termasuk nama script SQL).
- Rumus pemetaan yang dipakai (browser dan `v360`) dan perbandingan satu frame uji.
- Hasil tiap butir uji terima (lulus / gagal / belum diuji, dengan alasan).
- Angka beban: CPU browser (grid 12), CPU server (mosaik dengan fisheye).
- Hal yang menyimpang dari prompt dan alasannya.
- Temuan atau risiko yang perlu diputuskan Ivander.
