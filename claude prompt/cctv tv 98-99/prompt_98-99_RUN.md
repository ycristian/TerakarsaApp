# RUN — Prompt 98–99 (TV CCTV)

Kerjakan berurutan, tanpa berhenti di antara keduanya kecuali ada hal yang menghalangi:

1. `prompt_98_cctv_tv_server.md` — SQL, API, halaman tampilan TV (`/cctv-tv/`), halaman admin
   (`/cctv/tv`). Tulis laporan `claude prompt/report/98-cctv-tv-server-report.md`, lalu commit
   dengan pesan `Prompt 98 — CCTV: TV CCTV (otorisasi, pengaturan, halaman TV)`.
2. `prompt_99_cctv_tv_app.md` — project `TerakarsaApp.Tv` (app Android TV). Tulis laporan
   `claude prompt/report/99-cctv-tv-app-report.md`, lalu commit dengan pesan
   `Prompt 99 — App Android TV Terakarsa CCTV`.

Aturan bersama:

- Ikuti `CLAUDE.md`. Script SQL adalah file manual-run; untuk database development ikuti cara
  yang dipakai seri 91–94. Jangan menyentuh database atau server production.
- Jangan `dotnet run` / menjalankan server. Yang tidak bisa diuji dari mesin ini ditulis di
  laporan sebagai "belum diuji" beserta langkah uji untuk owner.
- Mockup di `mockup/` hanya acuan isi dan susunan.
- Kalau Prompt 98 gagal build, perbaiki dulu sebelum lanjut ke 99.
