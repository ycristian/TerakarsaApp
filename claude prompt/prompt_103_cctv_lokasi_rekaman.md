# Prompt 103 — CCTV: lokasi rekaman per kamera (pilih drive) + sisa ruang & kesehatan disk

Lanjutan module CCTV (Prompt 91–102). Baca dulu kode yang sudah ada sebelum menulis apa pun:
`sql/cctv/create_schema_cctv.sql`, `sql/cctv/sp_91_cctv_camera.sql`, `CctvMediaMtxClient`,
`CctvQualitySyncService.cs`, `CctvRtspSource.cs` (`BuildAddBody`, `SelectExtraJson`),
`CctvCameraService`, `CctvCameraController`, `CctvPlaybackController`, `Pages/Cctv/Kamera.razor`,
`Playback.razor`, `Shared/CctvTabs.razor`, `Shared/CctvSourceFields.razor`, dan laporan
`claude prompt/report/101-cctv-kamera-dari-db-report.md`. Ikuti pola, penamaan, dan cara
otorisasi yang sudah dipakai di sana.

**Ada Tambahan A di akhir file (statistik rekaman & masa simpan per kamera) — baca juga.**

Prompt 102 (fisheye) menyentuh sebagian file yang sama. Kerjakan prompt ini di atas kode yang
sudah memuat Prompt 102; jangan membatalkan perubahannya.

## Tujuan

Server TKA001 sekarang punya dua HDD khusus rekaman. Owner memilih dari Master Kamera, kamera
mana merekam ke drive mana. Terakarsa yang mengirim lokasi itu ke MediaMTX lewat API. Di halaman
yang sama owner melihat sisa ruang dan kesehatan tiap disk.

## Keputusan owner (1 Des 2026)

| Hal | Keputusan |
|---|---|
| Dua HDD | **Tidak digabung.** Tetap dua drive terpisah. |
| Pembagian kamera | **Manual per kamera** (mis. 5 dari 30 kamera ke drive 1 TB). Tidak ada saran/otomatis berdasarkan sisa ruang. |
| Daftar lokasi rekaman | Diatur dari **halaman di Terakarsa**, bukan diketik bebas per kamera. |
| Siapa boleh mengatur | **Owner saja** — pakai module `CCTV_KODE` yang sudah ada (tanpa module baru). |
| Rekaman lama saat kamera dipindah | **Tetap bisa diputar** dari Playback, lalu terhapus sendiri setelah masa simpan habis. File tidak dipindahkan. |
| Info disk | Tampilkan **sisa ruang** dan **kesehatan disk** (status, suhu, jam nyala, error). |

## Latar belakang teknis

- Drive di TKA001 (semua NTFS):
  - `D:` — partisi SSD 97,6 GB. Rekaman sekarang di `D:\rekaman` (masa testing).
  - `G:` — "Backup1-3TB", 2,72 TB. Tujuan utama rekaman.
  - `E:` — "Backup2-1TB", 931 GB.
  Huruf drive **tidak** boleh ditulis mati di kode; semuanya dari tabel lokasi.
- Lokasi rekaman MediaMTX = setting `recordPath` per path. Sekarang semua kamera memakai nilai
  bawaan (`pathdefaults`) dari `mediamtx.yml`, bentuknya `D:\rekaman\%path\<pola nama file>`.
- Aturan MediaMTX v1.21 (sudah dicek di kode sumbernya, `internal/conf/path.go`):
  `recordPath` wajib memuat `%path`, unsur waktu (`%Y %m %d %H %M %S` atau `%s`), dan `%f`
  karena playback aktif. Kalau tidak, `add`/`patch` ditolak.
- **Playback (`/list`, `/get`) dan hapus otomatis (`recordDeleteAfter`) hanya melihat folder
  `recordPath` yang sedang berlaku untuk path itu** (`internal/recordstore/segment.go`,
  `internal/recordcleaner/cleaner.go`). Begitu `recordPath` diganti, file di folder lama tidak
  muncul di playback dan tidak pernah dihapus MediaMTX.
- Pembersih MediaMTX memproses **semua** path yang ada di konfigurasi dan punya file di
  foldernya, termasuk path yang tidak sedang merekam. Ini dipakai untuk rekaman lama (butir 3).
- Mengganti `recordPath` lewat `PATCH` membuat path itu dimuat ulang: kamera putus beberapa
  detik, lalu merekam di folder baru.
- Path yang ditambah/diubah lewat API hilang saat MediaMTX restart; database sumber kebenaran,
  sinkron berkala yang memulihkan (sama seperti Prompt 101).
- API TMOS jalan di IIS dengan identitas app pool `TerakarsaApiPool`, **bukan admin**.
  `Get-StorageReliabilityCounter` (suhu, jam nyala, error) butuh hak admin.
- Drive di server memakai BitLocker. Drive data yang belum di-set buka otomatis akan terkunci
  setelah restart, sehingga foldernya tidak terjangkau.

## Yang dikerjakan

### 1. SQL (file manual-run di `sql/cctv/`, tidak dieksekusi otomatis)

`alter_103_cctv_storage.sql`, idempotent:

- Tabel `cctv.storages` — satu baris = satu lokasi rekaman: nama tampil (mis. "HDD 3 TB"),
  `root_path` (folder induk, mis. `G:\rekaman`), catatan, urutan, kolom audit dan `deleted_at`
  seperti tabel lain. `root_path` unik di antara baris yang belum dihapus.
- `cctv.cameras.storage_id` int NULL, FK ke `cctv.storages`. **NULL = ikut bawaan server**
  (persis seperti sekarang).
- Tabel `cctv.camera_archives` — rekaman lama per perpindahan: kamera, path kamera, nama path
  arsip di MediaMTX, pola `recordPath` lama, folder arsip, lokasi asal (boleh NULL kalau asalnya
  bawaan server), waktu pindah, waktu kedaluwarsa, status, waktu selesai dibersihkan.

SP: `SIS_Storage_Manage` (ADD/UPDATE/DELETE), `SIS_Storage_List`, dan SP untuk arsip. Sesuaikan
`SIS_Camera_Manage` / `SIS_Camera_List` / `SIS_Camera_Get` / `SIS_Camera_SyncList` supaya membawa
lokasi. Lokasi tidak boleh dihapus kalau masih dipakai kamera atau masih punya arsip aktif.
`root_path` tidak boleh diubah kalau lokasi sudah dipakai kamera atau punya arsip aktif (buat
lokasi baru saja).

Perbarui `create_schema_cctv.sql` (canonical) dan tambah aturan di kepala file sesuai
"Batasan keras" tentang operasi file.

### 2. `recordPath` ikut lokasi (kembangkan sinkron yang ada, jangan buat loop kedua)

- Kamera dengan `storage_id` terisi: `recordPath` yang diinginkan =
  `<root_path>\%path\<pola nama file>`. **Pola nama file diambil dari `recordPath` bawaan
  (`pathdefaults`)**, jadi penamaan file tidak berubah dan aturan `%path`/`%f` tetap terpenuhi.
- Kamera dengan `storage_id` NULL: `recordPath` **tidak disentuh sama sekali**.
- Tiap tick: baca `recordPath` path itu dari MediaMTX, bandingkan (abaikan beda besar-kecil
  huruf dan garis miring), `PATCH {"recordPath": "..."}` hanya kalau berbeda. Untuk path yang
  belum ada, `recordPath` ikut di body `add`. Kalau `mtx_extra_json` memuat `recordPath`,
  nilai dari lokasi yang menang.
- Saat owner menyimpan perubahan lokasi, terapkan langsung (pola Prompt 101), tick berikutnya
  mengulang kalau gagal.
- Validasi `root_path` di API dan SP: path Windows absolut `X:\folder...`, tanpa `%`, tanpa
  garis miring penutup, bukan akar drive saja. Saat lokasi disimpan, API membuat foldernya
  kalau belum ada; gagal membuat → simpan ditolak dengan pesan jelas.
- `Cctv:PathSyncEnabled = false` (dev) juga mematikan semua operasi di butir 2 dan 3.

### 3. Rekaman lama tetap bisa diputar (arsip)

Dipakai saat `recordPath` sebuah kamera berubah dari lokasi A ke lokasi B dan folder lamanya
berisi rekaman. Idenya: folder lama diganti nama, lalu didaftarkan ke MediaMTX sebagai path
arsip, supaya MediaMTX sendiri yang melayani playback dan menghapusnya saat kedaluwarsa.

1. Setelah `PATCH` ke lokasi B berhasil, ganti nama folder
   `<root A>\<path>` → `<root A>\<path>_arsip<N>` (N = nomor urut per kamera).
   Gagal karena file masih dipakai → status "menunggu", ulangi di tick berikutnya.
2. Catat di `cctv.camera_archives`. Waktu kedaluwarsa = waktu pindah + `recordDeleteAfter`
   yang berlaku + 1 hari. `recordDeleteAfter` 0 (tidak pernah hapus) → tanpa kedaluwarsa.
3. Daftarkan path MediaMTX `<path>_arsip<N>`: tanpa `source`, `record: false`,
   `recordPath` = pola lama (masih memuat `%path`, jadi menunjuk folder arsip itu).
4. Tiap tick: pastikan semua path arsip aktif ada di MediaMTX (pemulihan setelah restart).
5. Setelah kedaluwarsa: hapus path arsip dari MediaMTX, hapus folder arsip **kalau sudah
   kosong**, tandai selesai. Folder belum kosong → biarkan, coba lagi tick berikutnya, jangan
   pernah menghapus file rekaman.
6. Hanya didukung kalau pola lama berbentuk `<root>\%path\<pola file>`. Bentuk lain → tidak
   dibuat arsip, catat status "pola tidak didukung" dan tampilkan di halaman lokasi.

Playback (`CctvPlaybackController` + `ListRecordingsAsync`):

- `list` dan `range`: gabungkan rentang path kamera dengan semua path arsip aktifnya.
- `get` dan `download`: pilih path (kamera atau arsip) yang punya rekaman pada waktu mulai itu.
- Token stream tetap untuk path kamera. **Nama path arsip tidak pernah dikirim ke browser.**
- Path arsip tidak boleh muncul di Live, Master Kamera, TV/mosaik, atau hitungan kamera.

Sebelum menulis kode butir 3, buktikan dulu di MediaMTX dev (path uji, bukan kamera pabrik)
bahwa path tanpa `source` dengan `record: false` memang melayani `/list` dan `/get` dari folder
`recordPath`-nya. **Kalau ternyata tidak bisa, berhenti di butir ini dan laporkan** — jangan
diganti dengan API yang membaca atau menyalin file rekaman sendiri.

### 4. Sisa ruang dan kesehatan disk

**Sisa ruang** — API membaca langsung per lokasi (kapasitas, terpakai, sisa) dari drive tempat
`root_path` berada. Folder/drive tidak ada atau terkunci → status "tidak terjangkau".

**Kesehatan disk** — karena butuh hak admin, tidak dibaca API langsung:

- Buat script `tools/cctv/disk-health.ps1` yang menulis satu file JSON: per disk fisik berisi
  model, 4 digit akhir nomor seri, jenis (HDD/SSD), ukuran, `HealthStatus`,
  `OperationalStatus`, suhu, jam nyala, jumlah error baca/tulis, huruf drive di disk itu, dan
  waktu pengambilan. Sumber: `Get-PhysicalDisk`, `Get-StorageReliabilityCounter`,
  `Get-Partition`. Nilai yang tidak tersedia ditulis `null`, script tidak boleh gagal.
- Script dijalankan Task Scheduler sebagai SYSTEM tiap 15 menit (langkah pasang ada di
  "Urutan deploy"; tulis juga perintah pendaftarannya di laporan). Lokasi file JSON dari
  konfigurasi `Cctv:DiskHealthFile`.
- API hanya membaca file itu. File tidak ada / lebih tua dari 1 jam → "data kesehatan belum
  ada / sudah lama", bukan error.
- Status tampil per lokasi: **Sehat**, **Perlu dicek** (Windows melaporkan Warning, atau ada
  error baca/tulis, atau suhu ≥ 50 °C), **Bermasalah** (Unhealthy), **Tidak terbaca** (disk di
  belakang RAID atau datanya kosong).
- Tampilkan juga disk lain di server yang bukan lokasi rekaman (mis. disk sistem), sebagai
  daftar terpisah yang hanya-baca.

### 5. UI

Ikuti komponen dan gaya halaman CCTV yang ada; jangan menambah library UI. Teks Indonesia.

**Halaman baru "Lokasi rekaman"** (tab baru di `CctvTabs`, hanya tampil untuk `CCTV_KODE`):

- Daftar lokasi: nama, folder, jumlah kamera, batang sisa ruang (terpakai / kapasitas),
  status kesehatan dengan suhu dan jam nyala, waktu data kesehatan diambil.
- Tambah / ubah / hapus lokasi.
- Daftar arsip aktif: kamera, lokasi asal, tanggal pindah, tanggal terhapus, status.
- Daftar disk lain (hanya-baca).

**Master Kamera** (`Kamera.razor` dan `CctvCameraEditModal.razor`):

- Dropdown "Lokasi rekaman" (pilihan pertama "Bawaan server"), hanya untuk `CCTV_KODE`.
  User lain cukup melihat nama lokasinya.
- Kolom/penanda lokasi per baris.
- **Ubah banyak sekaligus:** centang beberapa kamera → "Pindahkan lokasi rekaman" → pilih
  lokasi. Dibutuhkan karena semua kamera akan dipindah dari `D:`.
- Sebelum menyimpan perubahan lokasi, tampilkan konfirmasi: kamera putus beberapa detik,
  rekaman lama tetap bisa diputar sampai masa simpannya habis.

**Peringatan** di halaman Lokasi rekaman dan di CCTV Live (pola banner yang sudah ada):
lokasi tidak terjangkau, sisa ruang < 10%, atau kesehatan "Perlu dicek"/"Bermasalah".

Validasi di API (bukan hanya UI): request yang mengubah lokasi kamera atau data lokasi dari
user tanpa `CCTV_KODE` ditolak 403.

## Batasan keras (tidak boleh dilanggar)

- **Jangan mengedit, menulis, atau membaca `mediamtx.yml`.** Semua lewat API MediaMTX.
- Aturan lama "API tidak pernah menyentuh folder rekaman" dilonggarkan **hanya** untuk:
  membuat folder induk lokasi, mengganti nama folder kamera menjadi folder arsip, menghapus
  folder arsip yang sudah kosong, membaca sisa ruang, dan membaca nama/ukuran/waktu file
  untuk statistik (Tambahan A). **API tidak boleh membuka isi, menyalin, memindahkan, atau
  menghapus file rekaman.** Menghapus rekaman tetap tugas MediaMTX.
- Kamera dengan lokasi "Bawaan server" harus berjalan persis seperti sebelum prompt ini.
  Deploy prompt ini **tidak boleh** memutus kamera mana pun dan tidak boleh mengirim `PATCH`.
- Jangan `PATCH` kalau tidak ada yang berbeda.
- Jangan mengubah `pathdefaults`, durasi segmen, atau format rekaman. Masa simpan hanya
  diubah per kamera sesuai Tambahan A.
- Tidak ada pindah lokasi otomatis: lokasi penuh atau tidak terjangkau hanya ditampilkan
  sebagai peringatan.
- Jangan menyentuh path MediaMTX di luar path kamera dan path arsip buatan prompt ini
  (path mosaik, `*_h264`, `tes_*`, dan lain-lain).
- Script kesehatan disk hanya membaca. Tidak memasang aplikasi, tidak mengubah setting disk,
  RAID, atau BitLocker.
- Aturan kredensial Prompt 101 tetap berlaku (kode/URL source tidak ke browser, tidak ke log).
- Jangan mengubah live view, token stream, TV (Prompt 98–100), fisheye (Prompt 102), selain
  yang disebut di atas.
- Jangan mengubah schema selain `cctv`, dan jangan mengubah SP di luar module CCTV.

## Tidak termasuk prompt ini

- Memindahkan file rekaman lama ke drive baru.
- Saran pembagian kamera otomatis.
- Rekam ya-tidak per kamera, dan masa simpan per lokasi (masa simpan per kamera **masuk**,
  lihat Tambahan A).
- Angka SMART rinci (reallocated/pending sector) dan status RAID disk sistem — tetap lewat
  CrystalDiskInfo dan software RAID.
- Notifikasi keluar (email/WhatsApp) saat disk bermasalah.

## Uji terima

1. **Deploy tanpa mengatur apa pun:** semua kamera tetap online dan merekam di `D:\rekaman`;
   tidak ada `PATCH`/`add`/`delete` baru di log.
2. **Tambah lokasi** "HDD 3 TB" = `G:\rekaman` dan "HDD 1 TB" = `E:\rekaman`: folder terbuat,
   sisa ruang tampil (±2,72 TB dan ±931 GB).
3. **Pindah satu kamera** ke `G:`: putus beberapa detik lalu online; file baru muncul di
   `G:\rekaman\<path>\`; di `D:\rekaman` folder lama berubah jadi `<path>_arsip1`.
4. **Playback kamera itu:** rekaman sebelum dan sesudah pindah sama-sama muncul di garis waktu
   dan bisa diputar serta diunduh. Tidak ada nama path arsip di response API ke browser.
5. **Restart MediaMTX:** dalam ≤ 60 detik kamera kembali merekam di `G:` (bukan `D:`), dan
   rekaman lama tetap bisa diputar.
6. **Pindah banyak sekaligus:** 5 kamera ke `E:` dalam satu kali simpan; hasilnya sama seperti
   uji 3–4 untuk tiap kamera.
7. **Pindah bolak-balik** (`G:` → `E:` → `G:`) pada kamera uji: dua arsip tercatat, tidak ada
   folder yang tertimpa, semua rekaman tetap bisa diputar.
8. **Kedaluwarsa** (pakai kamera uji dengan waktu kedaluwarsa dimajukan di DB): path arsip
   hilang dari MediaMTX; folder arsip yang kosong terhapus; folder yang masih berisi tetap ada.
9. **Lokasi tidak terjangkau** (folder lokasi uji diganti nama sementara): status "tidak
   terjangkau", banner muncul, kamera lain tidak terganggu, tidak ada pindah otomatis.
10. **Hak akses:** user `CCTV` tanpa `CCTV_KODE` tidak melihat tab Lokasi rekaman dan dropdown
    lokasi; request API perubahan lokasi dari user itu ditolak 403.
11. **Kesehatan disk:** setelah task terpasang, tiap lokasi menampilkan status, suhu, dan jam
    nyala. File JSON dihapus → tampil "data kesehatan belum ada", halaman tetap jalan.
12. **Unit test:** pembentuk `recordPath` dari `root_path` + pola bawaan; pembanding
    `recordPath` (beda huruf besar-kecil / garis miring = sama); validasi `root_path`;
    pemilih path (kamera vs arsip) untuk satu waktu mulai; pembaca JSON kesehatan (file
    rusak / kosong / lama tidak melempar).

## Urutan deploy

1. Jalankan `sql/cctv/alter_103_cctv_storage.sql` dan SP yang berubah, manual.
2. (Ivander) pastikan `G:` dan `E:` **buka otomatis** di BitLocker, lalu beri identitas
   `IIS AppPool\TerakarsaApiPool` hak **Modify** pada `D:\rekaman`, `G:\` dan `E:\` (atau pada
   folder `rekaman` di tiap drive setelah dibuat). Akun yang menjalankan MediaMTX juga harus
   bisa menulis di sana.
3. Salin `tools/cctv/disk-health.ps1` ke server, daftarkan di Task Scheduler (SYSTEM, tiap
   15 menit), isi `Cctv:DiskHealthFile`.
4. Deploy API dan Client.
5. Uji 1, lalu uji 2–5 dengan **satu kamera dulu**. Kalau lulus, baru pindahkan kamera lain.
6. Uji 6–11.

## Laporan

Buat `claude prompt/report/103-cctv-lokasi-rekaman-report.md` berisi:

- Ringkasan yang dikerjakan dan file yang berubah (termasuk nama script SQL).
- Hasil pembuktian butir 3 di MediaMTX dev (path arsip melayani `/list` dan `/get` atau tidak).
- Endpoint MediaMTX yang dipakai dan bentuk body untuk `recordPath` dan path arsip.
- Perintah pendaftaran Task Scheduler untuk `disk-health.ps1` dan contoh isi file JSON.
- Hasil tiap butir uji terima (lulus / gagal / belum diuji, dengan alasan).
- Hal yang menyimpang dari prompt dan alasannya.
- Temuan atau risiko yang perlu diputuskan Ivander.

Perbarui juga `claude prompt/cctv prompt 91-95/module-cctv-keputusan-desain.md` dengan tabel
"Keputusan owner" di atas, bertanggal.

---

## Tambahan A (1 Des 2026, 16.45) — statistik rekaman & masa simpan per kamera

Ditambahkan setelah prompt ini mulai dikerjakan. Bagian ini berdiri sendiri: kerjakan setelah
butir 1–5 di atas, tanpa mengulang yang sudah selesai. Kalau ada yang bertentangan dengan
bagian di atas, **Tambahan A yang berlaku**.

### Keputusan owner

| Hal | Keputusan |
|---|---|
| Info rekaman | Tampilkan **per kamera**: rekaman tersimpan berapa hari ke belakang dan berapa besar (MB/GB). |
| Masa simpan | Owner bisa **mengatur berapa hari** rekaman disimpan, **per kamera**. |
| Beban server | Tidak boleh memberatkan: dihitung berkala di belakang layar, bukan saat halaman dibuka. |
| Hak akses | Angka statistik boleh dilihat semua pemilik module `CCTV`. Mengubah masa simpan hanya `CCTV_KODE`. |

### A1. Statistik rekaman per kamera

- Tabel baru `cctv.camera_recording_stats` (satu baris per kamera): total byte, jumlah file,
  waktu rekaman paling lama, waktu rekaman paling baru, waktu dihitung. Folder arsip kamera
  itu ikut dijumlahkan. Masuk ke `alter_103_cctv_storage.sql` dan file canonical.
- Dihitung oleh hosted service **sekali per jam** (`Cctv:RecordingStatsMinutes`, default 60):
  satu folder kamera per giliran, berurutan (tidak paralel), bisa dibatalkan. Hanya membaca
  **nama, ukuran, dan waktu file** lewat enumerasi folder; **tidak pernah membuka isi file**.
  Waktu rekaman diambil dari nama file; gagal dibaca → pakai waktu file.
- **Dilarang** menghitung saat request halaman, dan dilarang memakai `/list` playback MediaMTX
  untuk statistik (MediaMTX membuka tiap file untuk itu — berat).
- Folder tidak terjangkau → baris statistik lama dibiarkan, ditandai "data lama". Tidak jalan
  kalau `Cctv:PathSyncEnabled = false`.
- UI membaca dari tabel saja. Tampilkan di Master Kamera per baris: "tersimpan N hari ·
  X GB · rata-rata Y MB/hari" dan waktu dihitung. Di halaman Lokasi rekaman: total per lokasi.

### A2. Masa simpan per kamera

- `cctv.cameras.retention_days` int NULL, CHECK 1–365. **NULL = ikut bawaan server**
  (`recordDeleteAfter` di `pathdefaults`), dan untuk kamera itu `recordDeleteAfter` tidak
  disentuh.
- Terisi → sinkron yang sama dengan butir 2: bandingkan `recordDeleteAfter` path di MediaMTX
  **sebagai durasi** (bukan teks; `720h0m0s` = 30 hari), `PATCH` hanya kalau berbeda, ikut di
  body `add` untuk path baru. Kalau `mtx_extra_json` memuat `recordDeleteAfter`, nilai kamera
  yang menang.
- Path arsip (butir 3) ikut masa simpan kameranya: saat masa simpan kamera berubah,
  `recordDeleteAfter` path arsip di-PATCH dan waktu kedaluwarsa arsip dihitung ulang.
- UI: field "Masa simpan (hari)" di form kamera dan popup Ubah kamera, kosong = "Bawaan
  server (N hari)". Masuk juga ke "ubah banyak sekaligus". Hanya `CCTV_KODE`; API menolak 403
  untuk user lain.
- **Memendekkan masa simpan menghapus rekaman yang lebih tua dan tidak bisa dibatalkan.**
  Sebelum menyimpan, tampilkan konfirmasi yang menyebut jumlah harinya, mis. "Rekaman cam8_83
  yang lebih tua dari 14 hari akan dihapus permanen." Memperpanjang tidak perlu konfirmasi.
- Perkiraan kebutuhan ruang: per kamera = rata-rata MB/hari × masa simpan; per lokasi =
  jumlah semua kameranya. Tampilkan di halaman Lokasi rekaman di samping kapasitas, dengan
  peringatan kalau perkiraan melebihi kapasitas. Hanya informasi, tanpa tindakan otomatis.

### A3. Uji terima tambahan

13. Setelah satu putaran hitung, tiap kamera menampilkan hari tersimpan, ukuran, dan rata-rata
    per hari; total per lokasi mendekati ruang terpakai drive itu.
14. Membuka Master Kamera dan Lokasi rekaman berulang-ulang tidak memicu enumerasi folder
    maupun panggilan `/list` (cek log).
15. Masa simpan kamera uji diisi 1 hari → dalam satu putaran pembersih MediaMTX, file yang
    lebih tua dari 1 hari hilang; kamera lain tidak berubah.
16. Masa simpan dikosongkan lagi → kamera kembali ikut bawaan server, tidak ada `PATCH` berulang.
17. Deploy tanpa mengisi masa simpan apa pun → tidak ada `PATCH` `recordDeleteAfter`.
18. Unit test: pembanding durasi (`30d`, `720h`, `720h0m0s` = sama), penghitung statistik pada
    folder contoh (termasuk folder kosong dan nama file tidak dikenal).

### A4. Laporan

Tambahkan ke laporan 103: lama satu putaran hitung statistik di server (detik) dan jumlah
file yang dibaca, supaya terlihat bebannya.
