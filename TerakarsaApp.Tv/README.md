# App Android TV "Terakarsa CCTV" (Prompt 99)

Pembungkus **WebView layar penuh** untuk halaman TV CCTV `/cctv-tv/index.html` (Prompt 98). Semua tampilan
dan logika CCTV ada di web; app hanya menyimpan identitas TV, memilih alamat server, dan
menyediakan menu tombol Back.

- Package id `id.terakarsa.tv` · nama "Terakarsa CCTV" · versi 1.3 (versionCode 4)
- Android TV / Google TV, minimum Android 8.0 (API 26), `net10.0-android`, UI code-only
- Tanpa login user. TV diotorisasi dari **Terakarsa → CCTV → TV**.
- Izin: hanya Internet dan status jaringan.

## Build

Tidak didaftarkan di `TerakarsaApp.slnx` (sama dengan `TerakarsaApp.Mobile`). Build terpisah:

```
dotnet build TerakarsaApp.Tv -v q
```

Butuh workload `android` + MAUI (sama dengan app Terakarsa).

## Rilis APK

Signing memakai keystore yang sama dengan app Terakarsa: kalau `TerakarsaApp.Tv\signing.local.json`
tidak ada, dipakai `TerakarsaApp.Mobile\signing.local.json`. Tanpa keduanya, build Release ditolak.
Format file: `signing.example.json`.

```
powershell -ExecutionPolicy Bypass -File TerakarsaApp.Tv\publish-apk.ps1
```

Hasil: `publish\TerakarsaApp.Tv\terakarsa-tv-4-1.3.apk` (di root repo). `-Folder D:\Rilis` untuk
menyalin APK ke folder lain.

## Pasang di TV (USB)

1. Salin `terakarsa-tv-<versi>.apk` ke flashdisk, colok ke TV.
2. Di TV buka file manager (mis. "File Manager" / "TV File Commander"), pilih APK.
3. Android minta izin **Install unknown apps** untuk file manager itu → aktifkan → Install.
   (Settings → Apps → Special app access → Install unknown apps.)
4. App "Terakarsa CCTV" muncul di baris aplikasi launcher TV.

## Alamat server

Tombol **Back** pada remote → menu → **Pengaturan server**:

- **Alamat lokal**: alamat web TMOS di jaringan pabrik (default `http://192.168.8.233`). Isi alamat
  web, bukan alamat API — API diturunkan sendiri (host sama, port 5281 http / 7130 https; `*.terakarsa.id`
  → `api.terakarsa.id`), sama dengan web dan app Terakarsa.
- **Alamat publik**: default `https://app.terakarsa.id`.
- **Mode**: `Auto` (coba lokal dulu, timeout 1,5 detik; tidak terjangkau → publik), `Lokal`, `Internet`.
  Dicek ulang saat app dibuka, jaringan berubah, app kembali ke depan, dan tiap 5 menit selama
  memakai alamat publik.
- **Sidik jari sertifikat lokal**: hanya kalau alamat lokal memakai `https://` self-signed (sama
  dengan app Terakarsa). Default `http://` tidak membutuhkannya.
- **Uji koneksi** menampilkan hasil lokal + publik. Baris info: versi app, ID TV (8 karakter
  pertama), alamat yang sedang dipakai.

WebView hanya boleh membuka alamat lokal / publik di atas; situs lain diblokir.

## Otorisasi TV

1. Buka app di TV → layar **Menunggu persetujuan** dengan kode `TV-XXXX`.
2. Di Terakarsa (user ber-module CCTV): **CCTV → TV** → permintaan dengan kode yang sama →
   isi nama TV → **Terima**.
3. Dalam beberapa detik TV menampilkan CCTV. Layout, lama ganti, kamera, aktif/nonaktif, dan izin
   dari luar pabrik diatur di halaman yang sama (berlaku di TV dalam ±30 detik).

Identitas TV (ID + rahasia) dibuat sekali dan disimpan di perangkat (rahasia di SecureStorage).
Kalau data app dihapus / SecureStorage rusak, TV membuat identitas baru dan perlu diterima lagi.

## Remote

| Keadaan | Kiri / kanan | Atas / bawah | OK | Back |
|---|---|---|---|---|
| Berganti otomatis | halaman sebelumnya / berikutnya | — | jeda + sorot kamera | menu app |
| Dijeda (kotak kuning) | pindah sorotan; di tepi grid → halaman sebelah | pindah sorotan | kamera itu layar penuh | lanjut berganti otomatis |
| Satu kamera layar penuh | kamera sebelumnya / berikutnya | — | — | kembali ke grid (tetap dijeda) |
| Ditolak / izin dicabut | — | — | minta ulang otorisasi | menu app |

Menu app (Back): **Kembali ke CCTV · Muat ulang · Pengaturan server · Keluar**.
Di browser (uji): Esc / Backspace = Back.
