/* =============================================================
   TMOS - Module CCTV (Prompt 98) - Stored procedure TV CCTV
   cctv.SIS_Tv_Manage : REGISTER | APPROVE | REJECT | REVOKE | UPDATE | DELETE | SEEN
   cctv.SIS_Tv_List   : daftar TV untuk admin (pending dulu)
   cctv.SIS_Tv_Get    : detail TV (result set 1) + kamera pilihan (result set 2)
   cctv.SIS_Tv_State  : untuk TV -- baris TV (result set 1) + kamera yang boleh tampil,
                        urut (result set 2, hanya kalau APPROVED)

   Aturan kamera untuk TV:
     all_cameras = 1 -> semua kamera hidup + is_visible = 1 (sama dengan CCTV Live /
                        SIS_Camera_List @OnlyVisible = 1), urut sort_order, name.
     all_cameras = 0 -> hanya tv_device_cameras, urut sort_order; kamera yang dihapus /
                        tidak tampil tidak pernah ikut.

   Pesan yang dibedakan API memakai prefix DITOLAK| (lihat CLAUDE.md).
   Jalankan sql/cctv/alter_98_cctv_tv.sql lalu alter_98b_cctv_tv_options.sql lebih dulu
   (kolom preload_next, stream_mode, layout 1X2), dan alter_100_cctv_tv_mosaic.sql (kolom mosaic).
   Prompt 102: SIS_Tv_State result set 2 ikut LensType + FisheyeJson (alter_102_cctv_fisheye.sql dulu).
   Idempotent: CREATE OR ALTER.
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE cctv.SIS_Tv_Manage
    @Action        VARCHAR(20),            -- REGISTER | APPROVE | REJECT | REVOKE | UPDATE | DELETE | SEEN
    @TvId          INT = NULL,
    @DeviceUid     VARCHAR(40) = NULL,     -- REGISTER: GUID "N" (32 hex)
    @SecretHash    VARCHAR(64) = NULL,     -- REGISTER: SHA-256 rahasia (hex)
    @DeviceInfo    NVARCHAR(200) = NULL,
    @Name          NVARCHAR(100) = NULL,
    @IsActive      BIT = NULL,
    @AllowExternal BIT = NULL,
    @Layout        VARCHAR(5) = NULL,      -- 1 | 1X2 | 2X2 | 3X3
    @RotateSeconds INT = NULL,             -- 10..600
    @AllCameras    BIT = NULL,
    @CameraIds     NVARCHAR(MAX) = NULL,   -- UPDATE: JSON array id kamera BERURUTAN, mis. [12,5,7]
    @PreloadNext   BIT = NULL,             -- UPDATE (alter_98b): siapkan halaman berikutnya; NULL = 1
    @StreamMode    VARCHAR(4) = NULL,      -- UPDATE (alter_98b): AUTO | HLS; NULL = AUTO
    @Mosaic        BIT = NULL,             -- UPDATE (alter_100): video gabungan dari server; NULL = 0
    @Ip            VARCHAR(45) = NULL,     -- REGISTER / SEEN
    @Network       VARCHAR(8) = NULL,      -- REGISTER / SEEN: LAN | INTERNET
    @UserId        INT = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    SET @Name       = NULLIF(LTRIM(RTRIM(ISNULL(@Name, N''))), N'');
    SET @DeviceInfo = NULLIF(LTRIM(RTRIM(ISNULL(@DeviceInfo, N''))), N'');
    SET @Layout     = NULLIF(UPPER(LTRIM(RTRIM(ISNULL(@Layout, '')))), '');
    SET @StreamMode = ISNULL(NULLIF(UPPER(LTRIM(RTRIM(ISNULL(@StreamMode, '')))), ''), 'AUTO');
    SET @Ip         = NULLIF(LTRIM(RTRIM(ISNULL(@Ip, ''))), '');
    IF @Network NOT IN ('LAN', 'INTERNET') SET @Network = NULL;

    IF @UserId IS NULL
    BEGIN
        RAISERROR('User wajib diisi.', 16, 1);
        RETURN;
    END

    -- ---------- REGISTER: dari TV (tanpa login) ----------
    IF @Action = 'REGISTER'
    BEGIN
        SET @DeviceUid  = LOWER(LTRIM(RTRIM(ISNULL(@DeviceUid, ''))));
        SET @SecretHash = LOWER(LTRIM(RTRIM(ISNULL(@SecretHash, ''))));

        IF LEN(@DeviceUid) <> 32 OR @DeviceUid LIKE '%[^0-9a-f]%'
        BEGIN
            RAISERROR('DITOLAK|ID perangkat tidak valid.', 16, 1);
            RETURN;
        END

        IF LEN(@SecretHash) <> 64 OR @SecretHash LIKE '%[^0-9a-f]%'
        BEGIN
            RAISERROR('DITOLAK|Rahasia perangkat tidak valid.', 16, 1);
            RETURN;
        END

        DECLARE @MaxPending INT = 20;
        DECLARE @rid INT, @rhash CHAR(64), @rstatus VARCHAR(10);

        BEGIN TRAN;

        -- Satu REGISTER pada satu waktu: batas 20 pending & kode unik tidak bisa diakali
        -- dengan permintaan bersamaan.
        EXEC sp_getapplock @Resource = 'cctv.tv_register', @LockMode = 'Exclusive',
                           @LockOwner = 'Transaction', @LockTimeout = 10000;

        -- Permintaan menunggu yang > 24 jam tidak terlihat -> dihapus (soft).
        UPDATE cctv.tv_devices
        SET deleted_at = SYSDATETIME(), deleted_by = @UserId
        WHERE deleted_at IS NULL AND status = 'PENDING'
          AND ISNULL(last_seen_at, requested_at) < DATEADD(HOUR, -24, SYSDATETIME());

        SELECT @rid = tv_id, @rhash = secret_hash, @rstatus = status
        FROM cctv.tv_devices
        WHERE device_uid = @DeviceUid AND deleted_at IS NULL;

        IF @rid IS NOT NULL
        BEGIN
            -- ID sama tapi rahasia beda: jangan pernah timpa (bisa jadi peniru).
            IF @rhash <> @SecretHash
            BEGIN
                ROLLBACK;
                RAISERROR('DITOLAK|ID perangkat ini sudah terdaftar dengan rahasia lain.', 16, 1);
                RETURN;
            END

            IF @rstatus IN ('REJECTED', 'REVOKED')
            BEGIN
                IF (SELECT COUNT(*) FROM cctv.tv_devices WHERE deleted_at IS NULL AND status = 'PENDING') >= @MaxPending
                BEGIN
                    ROLLBACK;
                    RAISERROR('DITOLAK|Terlalu banyak TV menunggu persetujuan. Coba lagi nanti.', 16, 1);
                    RETURN;
                END

                UPDATE cctv.tv_devices
                SET status       = 'PENDING',
                    requested_at = SYSDATETIME(),
                    decided_at   = NULL,
                    decided_by   = NULL,
                    device_info  = ISNULL(@DeviceInfo, device_info),
                    last_seen_at = SYSDATETIME(),
                    last_ip      = ISNULL(@Ip, last_ip),
                    last_network = ISNULL(@Network, last_network),
                    updated_at   = SYSDATETIME(),
                    updated_by   = @UserId
                WHERE tv_id = @rid;
            END
            ELSE
            BEGIN
                -- TV membuka ulang app: baris apa adanya, hanya info & terakhir terlihat.
                UPDATE cctv.tv_devices
                SET device_info  = ISNULL(@DeviceInfo, device_info),
                    last_seen_at = SYSDATETIME(),
                    last_ip      = ISNULL(@Ip, last_ip),
                    last_network = ISNULL(@Network, last_network)
                WHERE tv_id = @rid;
            END
        END
        ELSE
        BEGIN
            IF (SELECT COUNT(*) FROM cctv.tv_devices WHERE deleted_at IS NULL AND status = 'PENDING') >= @MaxPending
            BEGIN
                ROLLBACK;
                RAISERROR('DITOLAK|Terlalu banyak TV menunggu persetujuan. Coba lagi nanti.', 16, 1);
                RETURN;
            END

            -- Kode TV-XXXX: huruf besar + angka tanpa 0 O 1 I (32 simbol), unik di antara baris hidup.
            DECLARE @alpha CHAR(32) = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
            DECLARE @code VARCHAR(7) = NULL, @try INT = 0, @rnd VARBINARY(4);

            WHILE @try < 100
            BEGIN
                SET @rnd = CRYPT_GEN_RANDOM(4);
                SET @code = 'TV-'
                    + SUBSTRING(@alpha, CAST(SUBSTRING(@rnd, 1, 1) AS INT) % 32 + 1, 1)
                    + SUBSTRING(@alpha, CAST(SUBSTRING(@rnd, 2, 1) AS INT) % 32 + 1, 1)
                    + SUBSTRING(@alpha, CAST(SUBSTRING(@rnd, 3, 1) AS INT) % 32 + 1, 1)
                    + SUBSTRING(@alpha, CAST(SUBSTRING(@rnd, 4, 1) AS INT) % 32 + 1, 1);

                IF NOT EXISTS (SELECT 1 FROM cctv.tv_devices WHERE display_code = @code AND deleted_at IS NULL)
                    BREAK;

                SET @code = NULL;
                SET @try += 1;
            END

            IF @code IS NULL
            BEGIN
                ROLLBACK;
                RAISERROR('Gagal membuat kode TV. Coba lagi.', 16, 1);
                RETURN;
            END

            INSERT INTO cctv.tv_devices (device_uid, secret_hash, display_code, status, device_info,
                                         last_seen_at, last_ip, last_network, requested_at, created_by)
            VALUES (@DeviceUid, @SecretHash, @code, 'PENDING', @DeviceInfo,
                    SYSDATETIME(), @Ip, @Network, SYSDATETIME(), @UserId);

            SET @rid = CAST(SCOPE_IDENTITY() AS INT);
        END

        COMMIT;

        SELECT tv_id AS TvId, status AS Status, display_code AS DisplayCode
        FROM cctv.tv_devices
        WHERE tv_id = @rid;
        RETURN;
    END

    -- Aksi di bawah ini butuh TV hidup.
    DECLARE @status VARCHAR(10);
    SELECT @status = status FROM cctv.tv_devices WHERE tv_id = @TvId AND deleted_at IS NULL;

    IF @status IS NULL
    BEGIN
        RAISERROR('TV tidak ditemukan.', 16, 1);
        RETURN;
    END

    -- ---------- SEEN: terakhir terlihat (dibatasi API, paling sering 1x / 30 detik) ----------
    IF @Action = 'SEEN'
    BEGIN
        UPDATE cctv.tv_devices
        SET last_seen_at = SYSDATETIME(),
            last_ip      = ISNULL(@Ip, last_ip),
            last_network = ISNULL(@Network, last_network)
        WHERE tv_id = @TvId;

        SELECT @TvId AS Value;
        RETURN;
    END

    IF @Action = 'APPROVE'
    BEGIN
        IF @status <> 'PENDING'
        BEGIN
            RAISERROR('TV ini tidak sedang menunggu persetujuan.', 16, 1);
            RETURN;
        END

        IF @Name IS NULL
        BEGIN
            RAISERROR('Nama TV wajib diisi.', 16, 1);
            RETURN;
        END

        UPDATE cctv.tv_devices
        SET status     = 'APPROVED',
            name       = @Name,
            is_active  = 1,
            decided_at = SYSDATETIME(),
            decided_by = @UserId,
            updated_at = SYSDATETIME(),
            updated_by = @UserId
        WHERE tv_id = @TvId;

        SELECT @TvId AS Value;
        RETURN;
    END

    IF @Action = 'REJECT'
    BEGIN
        IF @status <> 'PENDING'
        BEGIN
            RAISERROR('TV ini tidak sedang menunggu persetujuan.', 16, 1);
            RETURN;
        END

        UPDATE cctv.tv_devices
        SET status     = 'REJECTED',
            decided_at = SYSDATETIME(),
            decided_by = @UserId,
            updated_at = SYSDATETIME(),
            updated_by = @UserId
        WHERE tv_id = @TvId;

        SELECT @TvId AS Value;
        RETURN;
    END

    IF @Action = 'REVOKE'
    BEGIN
        IF @status <> 'APPROVED'
        BEGIN
            RAISERROR('Izin hanya bisa dicabut dari TV yang sudah diterima.', 16, 1);
            RETURN;
        END

        UPDATE cctv.tv_devices
        SET status     = 'REVOKED',
            decided_at = SYSDATETIME(),
            decided_by = @UserId,
            updated_at = SYSDATETIME(),
            updated_by = @UserId
        WHERE tv_id = @TvId;

        SELECT @TvId AS Value;
        RETURN;
    END

    -- ---------- UPDATE: pengaturan + daftar kamera ----------
    IF @Action = 'UPDATE'
    BEGIN
        IF @status <> 'APPROVED'
        BEGIN
            RAISERROR('Hanya TV yang sudah diterima yang bisa diatur.', 16, 1);
            RETURN;
        END

        IF @Name IS NULL
        BEGIN
            RAISERROR('Nama TV wajib diisi.', 16, 1);
            RETURN;
        END

        IF @Layout IS NULL OR @Layout NOT IN ('1', '1X2', '2X2', '3X3')
        BEGIN
            RAISERROR('Layout harus 1, 1x2, 2x2, atau 3x3.', 16, 1);
            RETURN;
        END

        IF @RotateSeconds IS NULL OR @RotateSeconds < 10 OR @RotateSeconds > 600
        BEGIN
            RAISERROR('Lama ganti halaman harus 10 sampai 600 detik.', 16, 1);
            RETURN;
        END

        SET @IsActive      = ISNULL(@IsActive, 1);
        SET @AllowExternal = ISNULL(@AllowExternal, 0);
        SET @AllCameras    = ISNULL(@AllCameras, 1);
        SET @PreloadNext   = ISNULL(@PreloadNext, 1);
        SET @Mosaic        = ISNULL(@Mosaic, 0);

        IF @StreamMode NOT IN ('AUTO', 'HLS')
        BEGIN
            RAISERROR('Jalur video harus Otomatis atau HLS.', 16, 1);
            RETURN;
        END

        DECLARE @cams TABLE (camera_id INT PRIMARY KEY, sort_order INT NOT NULL);

        IF @AllCameras = 0
        BEGIN
            IF @CameraIds IS NULL OR ISJSON(@CameraIds) <> 1
            BEGIN
                RAISERROR('Daftar kamera tidak valid.', 16, 1);
                RETURN;
            END

            IF EXISTS (SELECT 1 FROM OPENJSON(@CameraIds) WHERE TRY_CAST(value AS INT) IS NULL)
            BEGIN
                RAISERROR('Daftar kamera tidak valid.', 16, 1);
                RETURN;
            END

            -- urutan = posisi di array (kamera ganda: posisi pertama)
            INSERT INTO @cams (camera_id, sort_order)
            SELECT TRY_CAST(value AS INT), MIN(CAST([key] AS INT)) + 1
            FROM OPENJSON(@CameraIds)
            GROUP BY TRY_CAST(value AS INT);

            IF NOT EXISTS (SELECT 1 FROM @cams)
            BEGIN
                RAISERROR('Pilih minimal satu kamera, atau centang "Semua kamera".', 16, 1);
                RETURN;
            END

            IF EXISTS (SELECT 1 FROM @cams x
                       WHERE NOT EXISTS (SELECT 1 FROM cctv.cameras c
                                         WHERE c.camera_id = x.camera_id AND c.deleted_at IS NULL))
            BEGIN
                RAISERROR('Ada kamera yang tidak ditemukan atau sudah dihapus.', 16, 1);
                RETURN;
            END
        END

        BEGIN TRAN;

        UPDATE cctv.tv_devices
        SET name           = @Name,
            is_active      = @IsActive,
            allow_external = @AllowExternal,
            layout         = @Layout,
            rotate_seconds = @RotateSeconds,
            all_cameras    = @AllCameras,
            preload_next   = @PreloadNext,
            stream_mode    = @StreamMode,
            mosaic         = @Mosaic,
            updated_at     = SYSDATETIME(),
            updated_by     = @UserId
        WHERE tv_id = @TvId;

        -- Semua kamera: daftar pilihan lama dibiarkan (dipakai lagi kalau "Semua" dimatikan).
        IF @AllCameras = 0
        BEGIN
            UPDATE dc
            SET deleted_at = SYSDATETIME(), deleted_by = @UserId
            FROM cctv.tv_device_cameras dc
            WHERE dc.tv_id = @TvId AND dc.deleted_at IS NULL
              AND dc.camera_id NOT IN (SELECT camera_id FROM @cams);

            UPDATE dc
            SET sort_order = x.sort_order, updated_at = SYSDATETIME(), updated_by = @UserId
            FROM cctv.tv_device_cameras dc
            JOIN @cams x ON x.camera_id = dc.camera_id
            WHERE dc.tv_id = @TvId AND dc.deleted_at IS NULL AND dc.sort_order <> x.sort_order;

            INSERT INTO cctv.tv_device_cameras (tv_id, camera_id, sort_order, created_by)
            SELECT @TvId, x.camera_id, x.sort_order, @UserId
            FROM @cams x
            WHERE NOT EXISTS (SELECT 1 FROM cctv.tv_device_cameras dc
                              WHERE dc.tv_id = @TvId AND dc.camera_id = x.camera_id AND dc.deleted_at IS NULL);
        END

        COMMIT;

        SELECT @TvId AS Value;
        RETURN;
    END

    IF @Action = 'DELETE'
    BEGIN
        BEGIN TRAN;

        UPDATE cctv.tv_device_cameras
        SET deleted_at = SYSDATETIME(), deleted_by = @UserId
        WHERE tv_id = @TvId AND deleted_at IS NULL;

        UPDATE cctv.tv_devices
        SET deleted_at = SYSDATETIME(), deleted_by = @UserId
        WHERE tv_id = @TvId;

        COMMIT;

        SELECT @TvId AS Value;
        RETURN;
    END

    RAISERROR('Action tidak dikenal.', 16, 1);
END
GO

-- Daftar TV untuk admin. CameraCount = jumlah kamera yang benar-benar dikirim ke TV.
-- IsOnline = terlihat < 90 detik yang lalu (jam server database).
CREATE OR ALTER PROCEDURE cctv.SIS_Tv_List
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @visible INT = (SELECT COUNT(*) FROM cctv.cameras WHERE deleted_at IS NULL AND is_visible = 1);

    SELECT
        t.tv_id          AS TvId,
        t.display_code   AS DisplayCode,
        t.name           AS Name,
        t.status         AS Status,
        t.is_active      AS IsActive,
        t.allow_external AS AllowExternal,
        t.layout         AS Layout,
        t.rotate_seconds AS RotateSeconds,
        t.all_cameras    AS AllCameras,
        t.preload_next   AS PreloadNext,
        t.stream_mode    AS StreamMode,
        t.mosaic         AS Mosaic,
        CASE WHEN t.all_cameras = 1 THEN @visible
             ELSE (SELECT COUNT(*)
                   FROM cctv.tv_device_cameras dc
                   JOIN cctv.cameras c ON c.camera_id = dc.camera_id AND c.deleted_at IS NULL AND c.is_visible = 1
                   WHERE dc.tv_id = t.tv_id AND dc.deleted_at IS NULL) END AS CameraCount,
        t.device_info    AS DeviceInfo,
        t.last_seen_at   AS LastSeenAt,
        t.last_ip        AS LastIp,
        t.last_network   AS LastNetwork,
        CAST(CASE WHEN t.last_seen_at >= DATEADD(SECOND, -90, SYSDATETIME()) THEN 1 ELSE 0 END AS BIT) AS IsOnline,
        t.requested_at   AS RequestedAt,
        t.decided_at     AS DecidedAt
    FROM cctv.tv_devices t
    WHERE t.deleted_at IS NULL
    ORDER BY CASE t.status WHEN 'PENDING' THEN 0 WHEN 'APPROVED' THEN 1 ELSE 2 END,
             CASE WHEN t.status = 'PENDING' THEN t.requested_at END DESC,
             t.name, t.tv_id;
END
GO

-- result set 1: detail (kolom sama dengan SIS_Tv_List)
-- result set 2: kamera pilihan (tv_device_cameras hidup, kamera hidup), urut sort_order
CREATE OR ALTER PROCEDURE cctv.SIS_Tv_Get
    @TvId INT
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @visible INT = (SELECT COUNT(*) FROM cctv.cameras WHERE deleted_at IS NULL AND is_visible = 1);

    SELECT
        t.tv_id          AS TvId,
        t.display_code   AS DisplayCode,
        t.name           AS Name,
        t.status         AS Status,
        t.is_active      AS IsActive,
        t.allow_external AS AllowExternal,
        t.layout         AS Layout,
        t.rotate_seconds AS RotateSeconds,
        t.all_cameras    AS AllCameras,
        t.preload_next   AS PreloadNext,
        t.stream_mode    AS StreamMode,
        t.mosaic         AS Mosaic,
        CASE WHEN t.all_cameras = 1 THEN @visible
             ELSE (SELECT COUNT(*)
                   FROM cctv.tv_device_cameras dc
                   JOIN cctv.cameras c ON c.camera_id = dc.camera_id AND c.deleted_at IS NULL AND c.is_visible = 1
                   WHERE dc.tv_id = t.tv_id AND dc.deleted_at IS NULL) END AS CameraCount,
        t.device_info    AS DeviceInfo,
        t.last_seen_at   AS LastSeenAt,
        t.last_ip        AS LastIp,
        t.last_network   AS LastNetwork,
        CAST(CASE WHEN t.last_seen_at >= DATEADD(SECOND, -90, SYSDATETIME()) THEN 1 ELSE 0 END AS BIT) AS IsOnline,
        t.requested_at   AS RequestedAt,
        t.decided_at     AS DecidedAt
    FROM cctv.tv_devices t
    WHERE t.tv_id = @TvId AND t.deleted_at IS NULL;

    SELECT
        c.camera_id   AS CameraId,
        c.name        AS Name,
        c.area        AS Area,
        dc.sort_order AS SortOrder,
        c.is_visible  AS IsVisible
    FROM cctv.tv_device_cameras dc
    JOIN cctv.tv_devices t ON t.tv_id = dc.tv_id AND t.deleted_at IS NULL
    JOIN cctv.cameras c ON c.camera_id = dc.camera_id AND c.deleted_at IS NULL
    WHERE dc.tv_id = @TvId AND dc.deleted_at IS NULL
    ORDER BY dc.sort_order, c.sort_order, c.name;
END
GO

-- Untuk TV. Rahasia dibandingkan di API (hash, waktu-tetap) -- SP ini hanya membaca.
-- result set 1: baris TV hidup untuk @DeviceUid (kosong = TV tidak dikenal)
-- result set 2: kamera yang boleh tampil, urut -- HANYA kalau status APPROVED
CREATE OR ALTER PROCEDURE cctv.SIS_Tv_State
    @DeviceUid VARCHAR(40)
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @id INT, @status VARCHAR(10), @all BIT;

    SELECT @id = tv_id, @status = status, @all = all_cameras
    FROM cctv.tv_devices
    WHERE device_uid = LOWER(@DeviceUid) AND deleted_at IS NULL;

    SELECT
        t.tv_id          AS TvId,
        t.secret_hash    AS SecretHash,
        t.status         AS Status,
        t.display_code   AS DisplayCode,
        t.name           AS Name,
        t.is_active      AS IsActive,
        t.allow_external AS AllowExternal,
        t.layout         AS Layout,
        t.rotate_seconds AS RotateSeconds,
        t.all_cameras    AS AllCameras,
        t.preload_next   AS PreloadNext,
        t.stream_mode    AS StreamMode,
        t.mosaic         AS Mosaic,
        t.last_ip        AS LastIp,
        t.last_network   AS LastNetwork,
        DATEDIFF(SECOND, t.last_seen_at, SYSDATETIME()) AS SecondsSinceSeen
    FROM cctv.tv_devices t
    WHERE t.tv_id = @id;

    IF @status = 'APPROVED' AND @all = 1
        SELECT c.camera_id AS CameraId, c.name AS Name, c.area AS Area, c.mtx_path AS MtxPath,
               c.lens_type AS LensType, c.fisheye_json AS FisheyeJson   -- Prompt 102
        FROM cctv.cameras c
        WHERE c.deleted_at IS NULL AND c.is_visible = 1
        ORDER BY c.sort_order, c.name;
    ELSE IF @status = 'APPROVED'
        SELECT c.camera_id AS CameraId, c.name AS Name, c.area AS Area, c.mtx_path AS MtxPath,
               c.lens_type AS LensType, c.fisheye_json AS FisheyeJson   -- Prompt 102
        FROM cctv.tv_device_cameras dc
        JOIN cctv.cameras c ON c.camera_id = dc.camera_id AND c.deleted_at IS NULL AND c.is_visible = 1
        WHERE dc.tv_id = @id AND dc.deleted_at IS NULL
        ORDER BY dc.sort_order, c.sort_order, c.name;
    ELSE
        SELECT CAST(NULL AS INT) AS CameraId, CAST(NULL AS NVARCHAR(100)) AS Name,
               CAST(NULL AS NVARCHAR(50)) AS Area, CAST(NULL AS NVARCHAR(50)) AS MtxPath,
               CAST(NULL AS VARCHAR(10)) AS LensType, CAST(NULL AS NVARCHAR(MAX)) AS FisheyeJson
        WHERE 1 = 0;
END
GO
