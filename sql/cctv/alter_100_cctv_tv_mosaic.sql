/* =============================================================
   TMOS - Module CCTV (Prompt 100) - TV CCTV: video gabungan (mosaik) dari server
   cctv.tv_devices.mosaic : bit, default 0
     1 = untuk layout 2X2 / 3X3, server (ffmpeg lewat MediaMTX) menyusun kamera satu halaman
         menjadi satu video; TV hanya memutar 1 video per halaman (TV dengan decoder sedikit).

   Urutan jalan manual:
     1. script ini
     2. sql/cctv/sp_98_cctv_tv.sql (SIS_Tv_Manage/List/Get/State membawa kolom mosaic)

   Idempotent. Hanya ADD COLUMN.
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH('cctv.tv_devices', 'mosaic') IS NULL
    ALTER TABLE cctv.tv_devices ADD mosaic bit NOT NULL
        CONSTRAINT DF_cctv_tv_devices_mosaic DEFAULT 0;
GO
