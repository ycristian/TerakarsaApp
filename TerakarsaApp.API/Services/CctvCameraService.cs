using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TerakarsaApp.API.Data;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Services;

// Prompt 91: master kamera CCTV. Aturan (path unik & valid, tautan tepat satu target)
// ditegakkan di cctv.SIS_Camera_Manage -- service merakit parameter, menggabungkan
// status dari MediaMTX, dan menerjemahkan SqlException jadi pesan UI.
public class CctvCameraService
{
    private readonly AppDbContext _db;
    private readonly CctvMediaMtxClient _mtx;
    private readonly CctvQualitySync _qualitySync;
    private readonly CctvSecretProtector _protector;

    public CctvCameraService(AppDbContext db, CctvMediaMtxClient mtx, CctvQualitySync qualitySync, CctvSecretProtector protector)
    {
        _db = db;
        _mtx = mtx;
        _qualitySync = qualitySync;
        _protector = protector;
    }

    // Baris mentah SP (tanpa Status/Codec -- kolom itu tidak ada di result set).
    private class CameraRow
    {
        public int CameraId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Area { get; set; }
        public string MtxPath { get; set; } = string.Empty;
        public string? IpAddress { get; set; }
        public string? SerialNo { get; set; }
        public int? NvrChannel { get; set; }
        public int SortOrder { get; set; }
        public bool IsVisible { get; set; }
        public string? Note { get; set; }
        public string RecordQuality { get; set; } = CctvRecordQuality.Sub;   // Prompt 97
        public int RtspPort { get; set; } = CctvRtspSource.DefaultPort;      // Prompt 101
        public int RtspChannel { get; set; } = CctvRtspSource.DefaultChannel;
        public bool HasRtspSecret { get; set; }
        public string? ResourceNames { get; set; }
        public string? DivisionNames { get; set; }
    }

    // ==================== BACA ====================

    public async Task<CctvCameraListResponse> GetListAsync(bool onlyVisible, string? area, CancellationToken ct = default)
    {
        var rowsTask = _db.Database
            .SqlQueryRaw<CameraRow>(
                "EXEC cctv.SIS_Camera_List @OnlyVisible = @OnlyVisible, @Area = @Area",
                new SqlParameter("@OnlyVisible", onlyVisible),
                new SqlParameter("@Area", (object?)NullIfEmpty(area) ?? DBNull.Value))
            .ToListAsync(ct);

        var mtxTask = _mtx.GetPathsAsync(ct);
        await Task.WhenAll(rowsTask, mtxTask);

        var mtx = mtxTask.Result;
        var paths = mtx.Paths
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var cameras = rowsTask.Result.Select(r =>
        {
            paths.TryGetValue(r.MtxPath, out var p);
            return new CctvCameraDto
            {
                CameraId = r.CameraId,
                Name = r.Name,
                Area = r.Area,
                MtxPath = r.MtxPath,
                IpAddress = r.IpAddress,
                SerialNo = r.SerialNo,
                NvrChannel = r.NvrChannel,
                SortOrder = r.SortOrder,
                IsVisible = r.IsVisible,
                Note = r.Note,
                ResourceNames = r.ResourceNames,
                DivisionNames = r.DivisionNames,
                RecordQuality = r.RecordQuality,
                QualitySyncStatus = _qualitySync.GetStatus(r.MtxPath),
                HasRtspSecret = r.HasRtspSecret,
                RtspPort = r.RtspPort,
                RtspChannel = r.RtspChannel,
                Status =!mtx.Reachable ? CctvCameraStatus.Unknown
                    : p is { Ready: true } ? CctvCameraStatus.Online
                    : CctvCameraStatus.Offline,
                VideoCodec = p?.VideoCodec,
                LivePath = paths.TryGetValue(LiveAlias(r.MtxPath), out var alias) && alias.Ready ? alias.Name : null
            };
        }).ToList();

        var (managed, inMtx) = _qualitySync.LastCounts;
        return new CctvCameraListResponse
        {
            MtxReachable = mtx.Reachable,
            Cameras = cameras,
            ManagedCount = managed,
            ManagedInMtxCount = inMtx
        };
    }

    // cctv.SIS_Camera_Get: result set 1 = detail, result set 2 = tautan.
    // EF SqlQueryRaw hanya membaca satu result set -> SqlCommand + NextResultAsync
    // (pola CuttingService.GetSpreadDetailAsync).
    public async Task<CctvCameraDetailDto?> GetByIdAsync(int cameraId, CancellationToken ct = default)
    {
        var conn = (SqlConnection)_db.Database.GetDbConnection();
        var wasClosed = conn.State != ConnectionState.Open;
        if (wasClosed) await conn.OpenAsync(ct);

        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "cctv.SIS_Camera_Get";
            cmd.CommandType = CommandType.StoredProcedure;
            cmd.Parameters.Add(new SqlParameter("@CameraId", cameraId));

            using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;

            var hasil = new CctvCameraDetailDto
            {
                CameraId = reader.GetInt32(reader.GetOrdinal("CameraId")),
                Name = reader.GetString(reader.GetOrdinal("Name")),
                Area = Str(reader, "Area"),
                MtxPath = reader.GetString(reader.GetOrdinal("MtxPath")),
                IpAddress = Str(reader, "IpAddress"),
                SerialNo = Str(reader, "SerialNo"),
                NvrChannel = Int(reader, "NvrChannel"),
                SortOrder = reader.GetInt32(reader.GetOrdinal("SortOrder")),
                IsVisible = reader.GetBoolean(reader.GetOrdinal("IsVisible")),
                Note = Str(reader, "Note"),
                RecordQuality = Str(reader, "RecordQuality") ?? CctvRecordQuality.Sub,
                RtspPort = reader.GetInt32(reader.GetOrdinal("RtspPort")),
                RtspChannel = reader.GetInt32(reader.GetOrdinal("RtspChannel")),
                HasRtspSecret = reader.GetBoolean(reader.GetOrdinal("HasRtspSecret"))
            };
            hasil.QualitySyncStatus = _qualitySync.GetStatus(hasil.MtxPath);

            if (await reader.NextResultAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    hasil.Links.Add(new CctvCameraLinkDto
                    {
                        CameraLinkId = reader.GetInt32(reader.GetOrdinal("CameraLinkId")),
                        ResourceId = Int(reader, "ResourceId"),
                        ResourceName = Str(reader, "ResourceName"),
                        DivisionId = Int(reader, "DivisionId"),
                        DivisionName = Str(reader, "DivisionName")
                    });
                }
            }

            return hasil;
        }
        finally
        {
            if (wasClosed) await conn.CloseAsync();
        }
    }

    public Task<List<CctvLookupItemDto>> GetLookupAsync(CancellationToken ct = default) =>
        _db.Database.SqlQueryRaw<CctvLookupItemDto>("EXEC cctv.SIS_Camera_Lookup").ToListAsync(ct);

    // ==================== MUTASI ====================

    private const string KunciBelumDiisi =
        "Kunci enkripsi kode kamera (Cctv:CameraSecretKey) belum diisi / salah di server — kode tidak bisa disimpan.";

    // Prompt 101: simpan ke DB dulu, lalu langsung coba terapkan ke MediaMTX (dikelola: add/patch;
    // tidak dikelola: kualitas Prompt 97). Gagal menerapkan TIDAK menggagalkan simpan.
    // Kode dari request dienkripsi di sini -- SP / DB tidak pernah melihat kode asli.
    public async Task<(bool Success, string Error, int Id)> CreateAsync(CctvCameraSaveRequest r, int userId)
    {
        var secret = EncryptSecret(r.RtspSecret, out var errKunci);
        if (errKunci is not null) return (false, errKunci, 0);

        var hasil = await ManageAsync(
            @"EXEC cctv.SIS_Camera_Manage @Action = 'CREATE', @Name = @Name, @Area = @Area, @MtxPath = @MtxPath,
                @IpAddress = @IpAddress, @SerialNo = @SerialNo, @NvrChannel = @NvrChannel,
                @SortOrder = @SortOrder, @IsVisible = @IsVisible, @Note = @Note,
                @RecordQuality = @RecordQuality, @RtspPort = @RtspPort, @RtspChannel = @RtspChannel,
                @RtspUser = @RtspUser, @RtspSecret = @RtspSecret, @UserId = @UserId",
            P("@Name", r.Name), P("@Area", r.Area), P("@MtxPath", r.MtxPath),
            P("@IpAddress", NullIfEmpty(r.IpAddress)), P("@SerialNo", r.SerialNo), P("@NvrChannel", r.NvrChannel),
            P("@SortOrder", r.SortOrder), P("@IsVisible", r.IsVisible), P("@Note", r.Note),
            P("@RecordQuality", NullIfEmpty(r.RecordQuality)), P("@RtspPort", r.RtspPort), P("@RtspChannel", r.RtspChannel),
            P("@RtspUser", NullIfEmpty(r.RtspUser)), SecretParam(secret), P("@UserId", userId));

        if (hasil.Success && hasil.Id > 0) await TerapkanAsync(hasil.Id);
        return hasil;
    }

    // Prompt 97/101: field yang null tidak diubah (seret urutan di Live tidak membawa kualitas/port/kode,
    // user tanpa module CCTV_KODE tidak membawa user/kode).
    public async Task<(bool Success, string Error, int Id)> UpdateAsync(int cameraId, CctvCameraSaveRequest r, int userId)
    {
        var secret = EncryptSecret(r.RtspSecret, out var errKunci);
        if (errKunci is not null) return (false, errKunci, 0);

        var hasil = await ManageAsync(
            @"EXEC cctv.SIS_Camera_Manage @Action = 'UPDATE', @CameraId = @CameraId, @Name = @Name, @Area = @Area,
                @IpAddress = @IpAddress, @SerialNo = @SerialNo, @NvrChannel = @NvrChannel,
                @SortOrder = @SortOrder, @IsVisible = @IsVisible, @Note = @Note,
                @RecordQuality = @RecordQuality, @RtspPort = @RtspPort, @RtspChannel = @RtspChannel,
                @RtspUser = @RtspUser, @RtspSecret = @RtspSecret, @UserId = @UserId",
            P("@CameraId", cameraId), P("@Name", r.Name), P("@Area", r.Area),
            P("@IpAddress", NullIfEmpty(r.IpAddress)), P("@SerialNo", r.SerialNo), P("@NvrChannel", r.NvrChannel),
            P("@SortOrder", r.SortOrder), P("@IsVisible", r.IsVisible), P("@Note", r.Note),
            P("@RecordQuality", NullIfEmpty(r.RecordQuality)), P("@RtspPort", r.RtspPort), P("@RtspChannel", r.RtspChannel),
            P("@RtspUser", NullIfEmpty(r.RtspUser)), SecretParam(secret), P("@UserId", userId));

        var adaUbahSource = !string.IsNullOrWhiteSpace(r.RecordQuality) || r.RtspPort.HasValue
                            || r.RtspChannel.HasValue || r.HasCredential;
        if (hasil.Success && adaUbahSource) await TerapkanAsync(cameraId);
        return hasil;
    }

    // Prompt 101: hapus kamera (soft delete) lalu hapus path-nya dari MediaMTX -- hanya kalau path itu
    // pernah dikelola (punya kode) dan tidak dipakai kamera hidup lain. Gagal -> diulang tick berikutnya
    // (SIS_Camera_SyncList result set 2). File rekaman di disk tidak dihapus.
    public async Task<(bool Success, string Error, int Id)> DeleteAsync(int cameraId, int userId)
    {
        CctvSyncTargets? sebelum = null;
        try { sebelum = await GetSyncTargetsAsync(); }
        catch (SqlException) { }   // tidak menghalangi hapus -- tick berikutnya yang menghapus path

        var hasil = await ManageAsync(
            "EXEC cctv.SIS_Camera_Manage @Action = 'DELETE', @CameraId = @CameraId, @UserId = @UserId",
            P("@CameraId", cameraId), P("@UserId", userId));

        var cam = sebelum?.Cameras.FirstOrDefault(c => c.CameraId == cameraId);
        if (hasil.Success && cam is { RtspSecret.Length: > 0 }
            && sebelum!.Cameras.All(c => c.CameraId == cameraId
                                         || !string.Equals(c.MtxPath, cam.MtxPath, StringComparison.OrdinalIgnoreCase)))
        {
            await _qualitySync.DeletePathAsync(_mtx, cam.MtxPath, CancellationToken.None);
        }

        return hasil;
    }

    // Terapkan satu kamera ke MediaMTX dengan nilai dari DB (sumber kebenaran), bukan dari request.
    private async Task TerapkanAsync(int cameraId)
    {
        if (!_qualitySync.Enabled) return;
        try
        {
            var targets = await GetSyncTargetsAsync();
            var cam = targets.Cameras.FirstOrDefault(c => c.CameraId == cameraId);
            if (cam is not null) await _qualitySync.ApplyCameraAsync(_mtx, cam, CancellationToken.None);
        }
        catch (SqlException)
        {
            // simpan sudah berhasil; tick background berikutnya yang menerapkan
        }
    }

    // Prompt 101: data lengkap untuk sinkron path (termasuk kode TERENKRIPSI). Hanya untuk API.
    public async Task<CctvSyncTargets> GetSyncTargetsAsync(CancellationToken ct = default)
    {
        var cameras = new List<CctvSyncCamera>();
        var deleted = new List<string>();
        var conn = (SqlConnection)_db.Database.GetDbConnection();
        var wasClosed = conn.State != ConnectionState.Open;
        if (wasClosed) await conn.OpenAsync(ct);

        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "cctv.SIS_Camera_SyncList";
            cmd.CommandType = CommandType.StoredProcedure;

            using var reader = await cmd.ExecuteReaderAsync(ct);
            var iSecret = reader.GetOrdinal("RtspSecret");
            while (await reader.ReadAsync(ct))
            {
                cameras.Add(new CctvSyncCamera
                {
                    CameraId = reader.GetInt32(reader.GetOrdinal("CameraId")),
                    Name = reader.GetString(reader.GetOrdinal("Name")),
                    MtxPath = reader.GetString(reader.GetOrdinal("MtxPath")),
                    IpAddress = Str(reader, "IpAddress"),
                    RtspPort = reader.GetInt32(reader.GetOrdinal("RtspPort")),
                    RtspUser = Str(reader, "RtspUser"),
                    RtspChannel = reader.GetInt32(reader.GetOrdinal("RtspChannel")),
                    RtspSecret = reader.IsDBNull(iSecret) ? null : (byte[])reader.GetValue(iSecret),
                    MtxExtraJson = Str(reader, "MtxExtraJson"),
                    RecordQuality = Str(reader, "RecordQuality") ?? CctvRecordQuality.Sub
                });
            }

            if (await reader.NextResultAsync(ct))
            {
                while (await reader.ReadAsync(ct)) deleted.Add(reader.GetString(0));
            }

            return new CctvSyncTargets(cameras, deleted);
        }
        finally
        {
            if (wasClosed) await conn.CloseAsync();
        }
    }

    // ==================== Prompt 101: impor kode dari MediaMTX ====================
    // Untuk tiap kamera hidup yang BELUM punya kode: GET config path -> urai source -> simpan IP (timpa),
    // port, user, channel, kode (terenkripsi), dan setting path yang beda dari pathdefaults.
    // record_quality tidak diubah. Hanya MEMBACA MediaMTX. Ringkasan tanpa user / kode.
    public async Task<(bool Success, string Error, CctvImportResultDto? Result)> ImportSourcesAsync(int userId, CancellationToken ct = default)
    {
        if (!_protector.IsKeyValid)
            return (false, "Kunci enkripsi kode kamera (Cctv:CameraSecretKey) belum diisi / salah di server — impor dibatalkan.", null);

        var defaults = await _mtx.GetPathDefaultsAsync(ct);
        if (defaults.Outcome == CctvMtxCallOutcome.Unreachable)
            return (false, "Server rekaman tidak terjangkau — impor dibatalkan.", null);
        if (defaults.Outcome != CctvMtxCallOutcome.Ok || defaults.Config is null)
            return (false, $"Server rekaman menolak membaca setting bawaan path (HTTP {defaults.StatusCode}) — impor dibatalkan.", null);

        var targets = await GetSyncTargetsAsync(ct);
        var hasil = new CctvImportResultDto();
        var mtxMati = false;

        foreach (var cam in targets.Cameras)
        {
            void Lewati(string alasan) =>
                hasil.Skipped.Add(new CctvImportSkipDto { Name = cam.Name, MtxPath = cam.MtxPath, Reason = alasan });

            if (cam.RtspSecret is { Length: > 0 })
            {
                Lewati(CctvImportSkipReason.SudahPunyaKode);
                continue;
            }
            if (mtxMati)
            {
                Lewati(CctvImportSkipReason.GagalDibaca);
                continue;
            }

            var conf = await _mtx.GetConfigPathAsync(cam.MtxPath, ct);
            if (conf.Outcome == CctvMtxCallOutcome.NotFound)
            {
                Lewati(CctvImportSkipReason.PathTidakAda);
                continue;
            }
            if (conf.Outcome != CctvMtxCallOutcome.Ok || conf.Config is null)
            {
                mtxMati = conf.Outcome == CctvMtxCallOutcome.Unreachable;
                Lewati(CctvImportSkipReason.GagalDibaca);
                continue;
            }

            var source = conf.Config.TryGetPropertyValue("source", out var s) && s is System.Text.Json.Nodes.JsonValue v
                                                                               && v.TryGetValue<string>(out var str)
                ? str
                : null;
            if (!CctvRtspSource.TryParse(source, out var parts))
            {
                Lewati(CctvImportSkipReason.PolaTidakDidukung);
                continue;
            }

            var extra = CctvRtspSource.SelectExtraJson(conf.Config, defaults.Config);
            var simpan = await ManageAsync(
                @"EXEC cctv.SIS_Camera_Manage @Action = 'IMPORT_SOURCE', @CameraId = @CameraId, @IpAddress = @IpAddress,
                    @RtspPort = @RtspPort, @RtspUser = @RtspUser, @RtspChannel = @RtspChannel,
                    @RtspSecret = @RtspSecret, @MtxExtraJson = @MtxExtraJson, @UserId = @UserId",
                P("@CameraId", cam.CameraId), P("@IpAddress", parts!.Host), P("@RtspPort", parts.Port),
                P("@RtspUser", parts.User), P("@RtspChannel", parts.Channel),
                SecretParam(_protector.Protect(parts.Secret)),
                new SqlParameter("@MtxExtraJson", SqlDbType.NVarChar, -1) { Value = (object?)extra ?? DBNull.Value },
                P("@UserId", userId));

            if (!simpan.Success)
            {
                Lewati(CctvImportSkipReason.GagalDisimpan);
                continue;
            }
            if (simpan.Id <= 0)
            {
                Lewati(CctvImportSkipReason.SudahPunyaKode);   // diisi orang lain di antara baca & simpan
                continue;
            }

            hasil.Imported++;
            if (!string.Equals(cam.IpAddress?.Trim(), parts.Host, StringComparison.OrdinalIgnoreCase))
            {
                hasil.IpChanges.Add(new CctvImportIpChangeDto
                {
                    Name = cam.Name,
                    MtxPath = cam.MtxPath,
                    OldIp = cam.IpAddress,
                    NewIp = parts.Host
                });
            }
        }

        return (true, string.Empty, hasil);
    }

    private byte[]? EncryptSecret(string? secret, out string? error)
    {
        error = null;
        if (string.IsNullOrEmpty(secret)) return null;
        if (secret.Length > 128)
        {
            error = "Kode verifikasi terlalu panjang (maksimal 128 karakter).";
            return null;
        }
        if (!_protector.IsKeyValid)
        {
            error = KunciBelumDiisi;
            return null;
        }
        return _protector.Protect(secret);
    }

    // Selalu bertipe varbinary (NULL nvarchar tidak bisa dikonversi implisit ke varbinary).
    private static SqlParameter SecretParam(byte[]? secret) =>
        new("@RtspSecret", SqlDbType.VarBinary, 512) { Value = (object?)secret ?? DBNull.Value };

    public Task<(bool Success, string Error, int Id)> SetLinksAsync(int cameraId, CctvCameraLinksRequest r, int userId) =>
        ManageAsync(
            @"EXEC cctv.SIS_Camera_Manage @Action = 'SET_LINKS', @CameraId = @CameraId,
                @ResourceIds = @ResourceIds, @DivisionIds = @DivisionIds, @UserId = @UserId",
            P("@CameraId", cameraId),
            P("@ResourceIds", string.Join(",", r.ResourceIds.Distinct())),
            P("@DivisionIds", string.Join(",", r.DivisionIds.Distinct())),
            P("@UserId", userId));

    // Ambil path dari MediaMTX -> SYNC_ADD per path. Path yang sudah ada dilewati di SP.
    public async Task<CctvSyncResultDto> SyncAsync(int userId, CancellationToken ct = default)
    {
        var mtx = await _mtx.GetPathsAsync(ct);
        var hasil = new CctvSyncResultDto { Reachable = mtx.Reachable, PathCount = mtx.Paths.Count };
        if (!mtx.Reachable) return hasil;

        // Path ubahan H264 ("<path>_h264") bukan kamera tersendiri -- dipakai live view kamera induknya.
        // Prompt 100: path mosaik TV ("mos_*") juga bukan kamera.
        foreach (var path in mtx.Paths.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                     .Where(n => !IsLiveAlias(n) && !CctvMosaicRules.IsMosaicPath(n)))
        {
            var ids = await _db.Database.SqlQueryRaw<int>(
                    "EXEC cctv.SIS_Camera_Manage @Action = 'SYNC_ADD', @MtxPath = @MtxPath, @UserId = @UserId",
                    P("@MtxPath", path), P("@UserId", userId))
                .ToListAsync(ct);

            if (ids.FirstOrDefault() > 0) hasil.Added++;
        }

        return hasil;
    }

    // Path kamera hidup (dipakai token stream Prompt 92). Null kalau tidak ada / sudah dihapus.
    public async Task<(string MtxPath, string Name)?> GetPathAsync(int cameraId, CancellationToken ct = default)
    {
        var detail = await GetByIdAsync(cameraId, ct);
        return detail is null ? null : (detail.MtxPath, detail.Name);
    }

    // 2026-11-24: kamera H265 di-ubah ke H264 oleh ffmpeg di MediaMTX (runOnReady) ke path "<path>_h264".
    private const string LiveAliasSuffix = "_h264";

    public static string LiveAlias(string mtxPath) => mtxPath + LiveAliasSuffix;

    public static bool IsLiveAlias(string mtxPath) => mtxPath.EndsWith(LiveAliasSuffix, StringComparison.OrdinalIgnoreCase);

    // Path untuk LIVE view: "<path>_h264" kalau path itu ada & siap di MediaMTX, selain itu path kamera.
    public async Task<string> GetLivePathAsync(string mtxPath, CancellationToken ct = default)
    {
        var mtx = await _mtx.GetPathsAsync(ct);
        var alias = LiveAlias(mtxPath);
        return mtx.Paths.Any(p => p.Ready && string.Equals(p.Name, alias, StringComparison.OrdinalIgnoreCase))
            ? alias
            : mtxPath;
    }

    // Prompt 94: kamera untuk sebuah transaksi. Result set 1 = tertaut resource (atau divisi
    // kalau resource tidak punya kamera), result set 2 = kamera lain di area yang sama.
    public async Task<CctvForEventResponse> GetForEventAsync(int? resourceId, int? divisionId, CancellationToken ct = default)
    {
        var hasil = new CctvForEventResponse();
        var conn = (SqlConnection)_db.Database.GetDbConnection();
        var wasClosed = conn.State != ConnectionState.Open;
        if (wasClosed) await conn.OpenAsync(ct);

        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "cctv.SIS_Camera_ForEvent";
            cmd.CommandType = CommandType.StoredProcedure;
            cmd.Parameters.Add(new SqlParameter("@ResourceId", (object?)resourceId ?? DBNull.Value));
            cmd.Parameters.Add(new SqlParameter("@DivisionId", (object?)divisionId ?? DBNull.Value));

            using var reader = await cmd.ExecuteReaderAsync(ct);
            await BacaKameraEvent(reader, hasil.Cameras, ct);
            if (await reader.NextResultAsync(ct)) await BacaKameraEvent(reader, hasil.Others, ct);
            return hasil;
        }
        finally
        {
            if (wasClosed) await conn.CloseAsync();
        }
    }

    private static async Task BacaKameraEvent(SqlDataReader reader, List<CctvEventCameraDto> list, CancellationToken ct)
    {
        while (await reader.ReadAsync(ct))
        {
            list.Add(new CctvEventCameraDto
            {
                CameraId = reader.GetInt32(reader.GetOrdinal("CameraId")),
                Name = reader.GetString(reader.GetOrdinal("Name")),
                Area = Str(reader, "Area"),
                MtxPath = reader.GetString(reader.GetOrdinal("MtxPath")),
                MatchedBy = reader.GetString(reader.GetOrdinal("MatchedBy"))
            });
        }
    }

    // Prompt 93: nama kamera hidup untuk path (nama file unduhan). Null kalau tidak ada.
    public async Task<string?> GetNameByPathAsync(string mtxPath, CancellationToken ct = default)
    {
        var rows = await _db.Database
            .SqlQueryRaw<CameraRow>("EXEC cctv.SIS_Camera_List @OnlyVisible = 0, @Area = NULL")
            .ToListAsync(ct);
        return rows.FirstOrDefault(r => string.Equals(r.MtxPath, mtxPath, StringComparison.OrdinalIgnoreCase))?.Name;
    }

    // ==================== bantuan ====================

    private async Task<(bool Success, string Error, int Id)> ManageAsync(string sql, params SqlParameter[] parameters)
    {
        try
        {
            var ids = await _db.Database.SqlQueryRaw<int>(sql, parameters).ToListAsync();
            return (true, string.Empty, ids.FirstOrDefault());
        }
        catch (SqlException ex)
        {
            return (false, ex.Message, 0);
        }
    }

    private static SqlParameter P(string name, object? value) => new(name, value ?? DBNull.Value);

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? Str(SqlDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    private static int? Int(SqlDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetInt32(i);
    }
}
