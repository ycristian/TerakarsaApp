/* =============================================================
   TMOS - Module CCTV (Prompt 102) - kamera 360 (fisheye) tampil 5 arah lurus
   Tambah kolom ke cctv.cameras:
     lens_type    varchar(10) NOT NULL default 'NORMAL', CHECK NORMAL | FISHEYE
     fisheye_json nvarchar(max) NULL -- pengaturan fisheye kamera itu:
       {"cx":0.5,"cy":0.5,"r":0.5,"fov":180,
        "views":[{"pan":0,"tilt":45,"fov":75}, ... tepat 5]}
       NULL = bawaan (lingkaran penuh di tengah, pan 0/72/144/216/288, tilt 45,
       fov 75) -- bawaan ditetapkan di TerakarsaApp.Shared/Cctv/CctvFisheyeModels.cs.
       Isi divalidasi di API (CctvFisheye.TryParse); SP hanya memastikan JSON valid.

   Rekaman TIDAK diubah: pelurusan hanya saat ditampilkan (browser / mosaik TV).
   Baris lama -> NORMAL (perilaku tidak berubah).

   Jalankan SEBELUM sql/cctv/sp_91_cctv_camera.sql, sp_94_cctv_camera_for_event.sql,
   dan sp_98_cctv_tv.sql versi Prompt 102.
   Idempotent: aman dijalankan berulang.
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH('cctv.cameras', 'lens_type') IS NULL
    ALTER TABLE cctv.cameras ADD lens_type varchar(10) NOT NULL
        CONSTRAINT DF_cctv_cameras_lens_type DEFAULT 'NORMAL'
        CONSTRAINT CK_cctv_cameras_lens_type CHECK (lens_type IN ('NORMAL', 'FISHEYE'));
GO
IF COL_LENGTH('cctv.cameras', 'fisheye_json') IS NULL
    ALTER TABLE cctv.cameras ADD fisheye_json nvarchar(max) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = 'CK_cctv_cameras_fisheye_json' AND parent_object_id = OBJECT_ID('cctv.cameras'))
    ALTER TABLE cctv.cameras ADD CONSTRAINT CK_cctv_cameras_fisheye_json
        CHECK (fisheye_json IS NULL OR ISJSON(fisheye_json) = 1);
GO
