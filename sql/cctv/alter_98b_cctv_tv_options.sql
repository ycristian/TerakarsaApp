/* =============================================================
   TMOS - Module CCTV (lanjutan Prompt 98, 2026-11-25) - opsi TV untuk TV yang lemah
   cctv.tv_devices:
     layout       : tambah '1X2' (2 kamera berdampingan) -> CHECK dibuat ulang
     preload_next : bit, default 1 -- halaman berikutnya disiapkan 5 detik sebelum ganti
                    (stream bertumpuk; matikan untuk TV yang hanya bisa sedikit video sekaligus)
     stream_mode  : 'AUTO' (WebRTC dulu di jaringan pabrik, cadangan HLS) | 'HLS' (HLS saja)

   Urutan jalan manual:
     1. script ini
     2. sql/cctv/sp_98_cctv_tv.sql (SIS_Tv_Manage/List/Get/State membawa kolom baru)

   Idempotent. Tidak perlu recreate table (hanya ADD COLUMN + ganti CHECK).
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

-- CHECK layout lama (tanpa 1X2) dibuang, lalu dipasang yang baru.
IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE name = 'CK_cctv_tv_devices_layout' AND parent_object_id = OBJECT_ID('cctv.tv_devices')
             AND definition NOT LIKE '%1X2%')
    ALTER TABLE cctv.tv_devices DROP CONSTRAINT CK_cctv_tv_devices_layout;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = 'CK_cctv_tv_devices_layout' AND parent_object_id = OBJECT_ID('cctv.tv_devices'))
    ALTER TABLE cctv.tv_devices ADD CONSTRAINT CK_cctv_tv_devices_layout
        CHECK (layout IN ('1', '1X2', '2X2', '3X3'));
GO

IF COL_LENGTH('cctv.tv_devices', 'preload_next') IS NULL
    ALTER TABLE cctv.tv_devices ADD preload_next bit NOT NULL
        CONSTRAINT DF_cctv_tv_devices_preload_next DEFAULT 1;
GO

IF COL_LENGTH('cctv.tv_devices', 'stream_mode') IS NULL
    ALTER TABLE cctv.tv_devices ADD stream_mode varchar(4) NOT NULL
        CONSTRAINT DF_cctv_tv_devices_stream_mode DEFAULT 'AUTO'
        CONSTRAINT CK_cctv_tv_devices_stream_mode CHECK (stream_mode IN ('AUTO', 'HLS'));
GO
