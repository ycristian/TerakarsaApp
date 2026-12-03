# Module CCTV — Keputusan Desain (16 Nov 2026)

## Tujuan

Melihat CCTV pabrik dari dalam Terakarsa: live, putar ulang rekaman, dan langsung
melompat ke rekaman saat sebuah transaksi (scan) terjadi.

## Kondisi yang sudah ada (di luar repo)

- MediaMTX v1.21 di server `192.168.8.233` (`D:\mediamtx`, Task Scheduler) menarik sub
  stream 27 kamera EZVIZ, nama path `cam8_xx` (mis. `cam8_83`).
- Rekaman `D:\rekaman\<path>\`, segmen 10 menit fMP4, simpan 30 hari.
- Port MediaMTX: HLS `8888`, WebRTC `8889`, RTSP `8554`, API `9997`
  (`/v3/paths/list`), playback `9996` (`/list?path=`, `/get?path=&start=&duration=`).
- `cam8_85` (H8c) memakai H265 → tidak tampil di browser sampai diubah ke H.264.
- NVR Hikvision tetap jalan sebagai cadangan; tidak dipakai module ini.

## Keputusan owner

| Hal | Keputusan |
|---|---|
| Isi versi pertama | Grid live + master kamera, playback, playback dari transaksi. Peta pabrik **tidak** masuk. |
| Akses | Dari pabrik (LAN) **dan** dari luar (`app.terakarsa.id`). |
| Hak akses | Owner saja. Satu module `CCTV`; yang punya module melihat semua kamera. |
| Urutan kerja | Mockup dulu (sudah), lalu prompt. |

## Keputusan teknis (diambil Claude, belum dikoreksi owner)

1. **Semua video lewat API Terakarsa.** Browser tidak pernah menghubungi MediaMTX
   langsung. API menjadi perantara (proxy) ke `127.0.0.1` port MediaMTX dan mengecek
   hak akses. Alasannya: MediaMTX tidak punya login, dan halaman https tidak bisa
   memuat video http. Dengan cara ini akses dari luar otomatis ikut Cloudflare Tunnel
   `api.terakarsa.id` yang sudah ada — tidak perlu tunnel baru.
2. **Live memakai HLS** (jeda ±5–10 detik) sebagai jalur utama, di LAN maupun dari
   luar. WebRTC (jeda <1 detik) dicoba sebagai tahap tambahan khusus LAN di Prompt 92;
   kalau tidak stabil, ditinggalkan.
3. **Token stream.** `<video>` dan hls.js tidak bisa membawa JWT dengan nyaman, jadi
   API menerbitkan token pendek (HMAC, berlaku 10 menit, terikat ke satu path kamera)
   yang dikirim sebagai query `?t=`. Token hanya bisa diminta user yang punya module
   `CCTV`.
4. **Live dibagi per halaman, 12 kamera** (pilihan 4 / 9 / 12). Stream berhenti saat
   pindah halaman atau tab browser disembunyikan. Alasan: beban browser dan internet
   pabrik 80 Mbps.
5. **Kaitan kamera ke produksi** lewat tabel tautan: kamera ↔ resource (line/station)
   dan/atau kamera ↔ divisi. Saat mencari kamera untuk sebuah transaksi: cari dari
   resource dulu, kalau tidak ada baru dari divisi.
6. **Tombol "Lihat CCTV" pertama dipasang di Laporan Bundle → tab Riwayat** (timeline
   bundle). Dibuat sebagai komponen yang bisa dipasang di halaman lain nanti (absensi
   RFID, benang, TNI).
7. **Rekaman transaksi diputar dari 30 detik sebelum sampai 60 detik sesudah** waktu
   kejadian.
8. **Module `CCTV` tidak otomatis diberikan ke semua Admin.** Owner mencentang sendiri
   untuk akunnya di halaman kelola user.
9. **Kredensial kamera disimpan terenkripsi di Terakarsa** (diganti Prompt 101, keputusan
   owner 27 Nov 2026; sebelumnya: kredensial kamera tidak disimpan di Terakarsa).
   - Kode verifikasi kamera (password RTSP) disimpan di `cctv.cameras.rtsp_secret`,
     **terenkripsi** AES-GCM dengan kunci `Cctv:CameraSecretKey` di server API (tidak di
     repo, tidak di database). Tidak ada kolom kode dalam bentuk teks biasa.
   - Data awal 27 kamera **diimpor otomatis** dari konfigurasi MediaMTX yang sedang jalan
     (tombol "Impor kode dari server rekaman"), tidak diketik ulang.
   - Yang boleh mengisi/mengganti kode **hanya owner**, lewat module terpisah `CCTV_KODE`
     ("CCTV — kode kamera"), di luar module `CCTV`.
   - Kode setelah disimpan **tidak pernah ditampilkan lagi** (write-only).
   - Akibatnya Terakarsa yang mendaftarkan path kamera ke MediaMTX lewat API (add / patch /
     delete); `mediamtx.yml` tinggal berisi setting umum. IP kamera dipakai membentuk source,
     bukan lagi data inventaris saja.

## Keputusan owner — lokasi rekaman per kamera (Prompt 103, 1 Des 2026)

Server TKA001 punya dua HDD khusus rekaman (`G:` "Backup1-3TB" 2,72 TB, `E:` "Backup2-1TB"
931 GB); rekaman masa testing di `D:\rekaman` (SSD).

| Hal | Keputusan |
|---|---|
| Dua HDD | **Tidak digabung.** Tetap dua drive terpisah. |
| Pembagian kamera | **Manual per kamera** (mis. 5 dari 30 kamera ke drive 1 TB). Tidak ada saran/otomatis berdasarkan sisa ruang. |
| Daftar lokasi rekaman | Diatur dari **halaman di Terakarsa** (tab "Lokasi rekaman"), bukan diketik bebas per kamera. |
| Siapa boleh mengatur | **Owner saja** — module `CCTV_KODE` yang sudah ada (tanpa module baru). |
| Rekaman lama saat kamera dipindah | **Tetap bisa diputar** dari Playback, lalu terhapus sendiri setelah masa simpan habis. File tidak dipindahkan. |
| Info disk | Tampilkan **sisa ruang** dan **kesehatan disk** (status, suhu, jam nyala, error). |

Akibat teknisnya: recordPath per kamera dikirim Terakarsa ke MediaMTX lewat API (`mediamtx.yml` tidak
disentuh). Folder kamera lama diganti nama `<path>_arsip<N>` dan didaftarkan sebagai path arsip
(tanpa source, `record: false`) sehingga MediaMTX sendiri yang melayani playback dan menghapusnya.
API hanya boleh membuat folder induk lokasi, mengganti nama folder kamera jadi folder arsip, menghapus
folder arsip yang sudah kosong, dan membaca sisa ruang — tidak pernah membaca/menyalin/memindah/menghapus
file rekaman. Kesehatan disk dibaca dari file JSON hasil script `tools/cctv/disk-health.ps1` (Task
Scheduler, SYSTEM), karena API (app pool IIS) bukan admin.

### Tambahan A — statistik rekaman & masa simpan per kamera (1 Des 2026, 16.45)

| Hal | Keputusan |
|---|---|
| Info rekaman | Tampilkan **per kamera**: rekaman tersimpan berapa hari ke belakang dan berapa besar (MB/GB). |
| Masa simpan | Owner bisa **mengatur berapa hari** rekaman disimpan, **per kamera** (kosong = bawaan server). |
| Beban server | Tidak boleh memberatkan: dihitung berkala di belakang layar (sekali per jam), bukan saat halaman dibuka. |
| Hak akses | Angka statistik boleh dilihat semua pemilik module `CCTV`. Mengubah masa simpan hanya `CCTV_KODE`. |

Pelonggaran aturan folder: API boleh membaca **nama, ukuran, dan waktu** file rekaman untuk statistik
(isi file tetap tidak pernah dibuka).

## Di luar versi pertama

Peta pabrik (denah + titik kamera), pembatasan kamera per user/area, notifikasi
kamera offline, tombol CCTV di halaman selain Laporan Bundle.
