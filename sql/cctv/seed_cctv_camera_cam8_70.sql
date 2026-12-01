/* =============================================================
   TMOS - Module CCTV - Tambah kamera cam8_70 (EZVIZ CS-H1c 2MP, 2026-11-25)
   - IP 192.168.8.70, serial BF8209402. RTSP sudah aktif & masuk MediaMTX.
   - name = mtx_path dulu (diedit belakangan di UI Master Kamera), sama pola seed_cctv_cameras_ags.sql.
   - Lewat cctv.SIS_Camera_Manage:
       path belum ada  -> CREATE (urutan paling akhir)
       path sudah ada  -> UPDATE ip/serial saja (mis. sudah masuk lewat Sinkron MediaMTX);
                          nama, area, urutan, tampil, kualitas dibiarkan.
   Idempotent: aman dijalankan ulang.
   ============================================================= */

SET NOCOUNT ON;

DECLARE @UserId INT = (SELECT TOP 1 Id FROM dbo.Users WHERE Username = 'admin');
IF @UserId IS NULL
BEGIN
    RAISERROR('User admin tidak ditemukan -- isi @UserId manual.', 16, 1);
    RETURN;
END

DECLARE @path NVARCHAR(50) = N'cam8_70',
        @ip   NVARCHAR(45) = N'192.168.8.70',
        @sn   NVARCHAR(30) = N'BF8209402';

DECLARE @id INT, @name NVARCHAR(100), @area NVARCHAR(50), @nvr INT, @note NVARCHAR(200);

SELECT @id = camera_id, @name = name, @area = area, @nvr = nvr_channel, @note = note
FROM cctv.cameras WHERE mtx_path = @path AND deleted_at IS NULL;

IF @id IS NULL
BEGIN
    DECLARE @sort INT = ISNULL((SELECT MAX(sort_order) FROM cctv.cameras WHERE deleted_at IS NULL), 0) + 1;

    EXEC cctv.SIS_Camera_Manage @Action = 'CREATE', @Name = @path, @MtxPath = @path,
         @IpAddress = @ip, @SerialNo = @sn, @SortOrder = @sort, @IsVisible = 1, @UserId = @UserId;

    PRINT 'cam8_70 ditambahkan.';
END
ELSE
BEGIN
    EXEC cctv.SIS_Camera_Manage @Action = 'UPDATE', @CameraId = @id, @Name = @name, @Area = @area,
         @IpAddress = @ip, @SerialNo = @sn, @NvrChannel = @nvr, @Note = @note, @UserId = @UserId;

    PRINT 'cam8_70 sudah ada -- IP & serial diperbarui.';
END

SELECT camera_id, name, area, mtx_path, ip_address, serial_no, sort_order, is_visible, record_quality
FROM cctv.cameras WHERE mtx_path = @path AND deleted_at IS NULL;
