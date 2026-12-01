/* =============================================================
   Module CCTV_KODE (Prompt 101) -- "CCTV — kode kamera".
   Hak mengisi / mengganti user RTSP & kode verifikasi kamera di Master Kamera, dan
   menjalankan "Impor kode dari server rekaman". Terpisah dari module CCTV.

   SENGAJA TIDAK di-assign ke user mana pun (juga tidak ke Admin):
   owner mencentang sendiri untuk akunnya di halaman Kelola User.
   Hak baru terbaca setelah user login ulang (module ada di token JWT).

   Satu-satunya objek dbo yang disentuh Prompt 101 (tabel Modules).
   Idempotent: aman dijalankan berulang.
   ============================================================= */

IF NOT EXISTS (SELECT 1 FROM Modules WHERE Code = 'CCTV_KODE')
    INSERT INTO Modules (Code, Name, Category, SubCategory, Route, Icon, SortOrder, IsActive, CreatedAt)
    VALUES ('CCTV_KODE', N'CCTV — kode kamera', 'Sistem', NULL, 'cctv/kamera', 'fe fe-lock', 871, 1, GETDATE());
GO
