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
    private readonly CctvStorageService _storage;   // Prompt 103: pencatat arsip rekaman lama

    public CctvCameraService(AppDbContext db, CctvMediaMtxClient mtx, CctvQualitySync qualitySync, CctvSecretProtector protector,
        CctvStorageService storage)
    {
        _db = db;
        _mtx = mtx;
        _qualitySync = qualitySync;
        _protector = protector;
        _storage = storage;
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
        public string LensType { get; set; } = CctvLensType.Normal;   // Prompt 102
        public string? FisheyeJson { get; set; }
        public int? StorageId { get; set; }          // Prompt 103
        public string? StorageName { get; set; }
        public int? RetentionDays { get; set; }      // Tambahan A
        public bool TranscodeH264 { get; set; }      // Prompt 105
        public long? StatsTotalBytes { get; set; }
        public int? StatsFileCount { get; set; }
        public long? StatsArchiveBytes { get; set; }
        public DateTime? StatsOldestAt { get; set; }
        public DateTime? StatsNewestAt { get; set; }
        public DateTime? StatsComputedAt { get; set; }
        public bool? StatsStale { get; set; }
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
        var defTask = DefaultRetentionHoursAsync(ct);   // Tambahan A
        await Task.WhenAll(rowsTask, mtxTask, defTask);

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
                LensType = r.LensType,
                Fisheye = CctvFisheye.Effective(r.LensType, r.FisheyeJson),
                StorageId = r.StorageId,
                StorageName = r.StorageName,
                RetentionDays = r.RetentionDays,     // Tambahan A
                TranscodeH264 = r.TranscodeH264,     // Prompt 105
                Stats = r.StatsComputedAt is DateTime at
                    ? new CctvRecordingStatsDto
                    {
                        TotalBytes = r.StatsTotalBytes ?? 0,
                        FileCount = r.StatsFileCount ?? 0,
                        ArchiveBytes = r.StatsArchiveBytes ?? 0,
                        OldestAt = r.StatsOldestAt,
                        NewestAt = r.StatsNewestAt,
                        ComputedAt = at,
                        IsStale = r.StatsStale == true
                    }
                    : null,
                RtspPort = r.RtspPort,
                RtspChannel = r.RtspChannel,
                Status =!mtx.Reachable ? CctvCameraStatus.Unknown
                    : p is { Ready: true } ? CctvCameraStatus.Online
                    : CctvCameraStatus.Offline,
                VideoCodec = p?.VideoCodec,
                // Prompt 105: transcode dimatikan -> langsung kembali ke path asli.
                LivePath = r.TranscodeH264 && paths.TryGetValue(LiveAlias(r.MtxPath), out var alias) && alias.Ready ? alias.Name : null
            };
        }).ToList();

        var (managed, inMtx) = _qualitySync.LastCounts;
        return new CctvCameraListResponse
        {
            MtxReachable = mtx.Reachable,
            Cameras = cameras,
            ManagedCount = managed,
            ManagedInMtxCount = inMtx,
            DefaultRetentionHours = defTask.Result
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
                HasRtspSecret = reader.GetBoolean(reader.GetOrdinal("HasRtspSecret")),
                LensType = Str(reader, "LensType") ?? CctvLensType.Normal
            };
            // Prompt 102: pengaturan yang berlaku (bawaan kalau kosong). Untuk "Atur 5 arah" pengaturan
            // fisheye tetap dikirim walau lensa NORMAL -- form bisa mengganti lensa sebelum menyimpan.
            var fisheyeJson = Str(reader, "FisheyeJson");
            hasil.FisheyeIsDefault = string.IsNullOrWhiteSpace(fisheyeJson);
            hasil.Fisheye = CctvFisheye.Effective(CctvLensType.Fisheye, fisheyeJson);
            hasil.QualitySyncStatus = _qualitySync.GetStatus(hasil.MtxPath);
            hasil.StorageId = Int(reader, "StorageId");          // Prompt 103
            hasil.StorageName = Str(reader, "StorageName");
            hasil.RetentionDays = Int(reader, "RetentionDays");      // Tambahan A
            hasil.TranscodeH264 = reader.GetBoolean(reader.GetOrdinal("TranscodeH264"));   // Prompt 105
            var iAt = reader.GetOrdinal("StatsComputedAt");
            if (!reader.IsDBNull(iAt))
            {
                DateTime? Tgl(string c) { var i = reader.GetOrdinal(c); return reader.IsDBNull(i) ? null : reader.GetDateTime(i); }
                hasil.Stats = new CctvRecordingStatsDto
                {
                    TotalBytes = reader.GetInt64(reader.GetOrdinal("StatsTotalBytes")),
                    FileCount = reader.GetInt32(reader.GetOrdinal("StatsFileCount")),
                    ArchiveBytes = reader.GetInt64(reader.GetOrdinal("StatsArchiveBytes")),
                    OldestAt = Tgl("StatsOldestAt"),
                    NewestAt = Tgl("StatsNewestAt"),
                    ComputedAt = reader.GetDateTime(iAt),
                    IsStale = reader.GetBoolean(reader.GetOrdinal("StatsStale"))
                };
            }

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
                @RtspUser = @RtspUser, @RtspSecret = @RtspSecret, @LensType = @LensType,
                @StorageId = @StorageId, @RetentionDays = @RetentionDays, @TranscodeH264 = @TranscodeH264, @UserId = @UserId",
            P("@Name", r.Name), P("@Area", r.Area), P("@MtxPath", r.MtxPath),
            P("@IpAddress", NullIfEmpty(r.IpAddress)), P("@SerialNo", r.SerialNo), P("@NvrChannel", r.NvrChannel),
            P("@SortOrder", r.SortOrder), P("@IsVisible", r.IsVisible), P("@Note", r.Note),
            P("@RecordQuality", NullIfEmpty(r.RecordQuality)), P("@RtspPort", r.RtspPort), P("@RtspChannel", r.RtspChannel),
            P("@RtspUser", NullIfEmpty(r.RtspUser)), SecretParam(secret), P("@LensType", NullIfEmpty(r.LensType)),
            P("@StorageId", r.StorageId), P("@RetentionDays", r.RetentionDays), P("@TranscodeH264", r.TranscodeH264), P("@UserId", userId));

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
                @RtspUser = @RtspUser, @RtspSecret = @RtspSecret, @LensType = @LensType,
                @StorageId = @StorageId, @RetentionDays = @RetentionDays, @TranscodeH264 = @TranscodeH264, @UserId = @UserId",
            P("@CameraId", cameraId), P("@Name", r.Name), P("@Area", r.Area),
            P("@IpAddress", NullIfEmpty(r.IpAddress)), P("@SerialNo", r.SerialNo), P("@NvrChannel", r.NvrChannel),
            P("@SortOrder", r.SortOrder), P("@IsVisible", r.IsVisible), P("@Note", r.Note),
            P("@RecordQuality", NullIfEmpty(r.RecordQuality)), P("@RtspPort", r.RtspPort), P("@RtspChannel", r.RtspChannel),
            P("@RtspUser", NullIfEmpty(r.RtspUser)), SecretParam(secret), P("@LensType", NullIfEmpty(r.LensType)),
            P("@StorageId", r.StorageId), P("@RetentionDays", r.RetentionDays), P("@TranscodeH264", r.TranscodeH264), P("@UserId", userId));

        var adaUbahSource = !string.IsNullOrWhiteSpace(r.RecordQuality) || r.RtspPort.HasValue
                            || r.RtspChannel.HasValue || r.HasCredential || r.StorageId.HasValue || r.RetentionDays.HasValue   // Prompt 103 (+ Tambahan A)
                            || r.TranscodeH264.HasValue;   // Prompt 105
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

    // Prompt 103 Tambahan A: "Atur masa simpan" banyak kamera sekaligus (RetentionDays 0 = bawaan server).
    public async Task<(bool Success, string Error, int Changed)> SetRetentionAsync(CctvCameraRetentionRequest r, int userId)
    {
        var ids = r.CameraIds.Where(i => i > 0).Distinct().ToList();
        if (ids.Count == 0) return (false, "Pilih minimal satu kamera.", 0);

        var hasil = await ManageAsync(
            "EXEC cctv.SIS_Camera_Manage @Action = 'SET_RETENTION', @CameraIds = @CameraIds, @RetentionDays = @RetentionDays, @UserId = @UserId",
            P("@CameraIds", System.Text.Json.JsonSerializer.Serialize(ids)), P("@RetentionDays", r.RetentionDays), P("@UserId", userId));

        if (hasil.Success) await TerapkanAsync(ids.ToArray());
        return hasil;
    }

    // Tambahan A: masa simpan bawaan server (recordDeleteAfter pathdefaults) dalam jam. Null = tidak terbaca.
    public async Task<double?> DefaultRetentionHoursAsync(CancellationToken ct = default)
    {
        var d = await _mtx.GetPathDefaultsAsync(ct);
        if (d.Outcome != CctvMtxCallOutcome.Ok || d.Config is null) return null;
        var raw = d.Config.TryGetPropertyValue("recordDeleteAfter", out var v) && v is System.Text.Json.Nodes.JsonValue jv
                  && jv.TryGetValue<string>(out var s) ? s : null;
        return CctvRecordPath.ParseDuration(raw)?.TotalHours;
    }

    // Prompt 103: "Pindahkan lokasi rekaman" banyak kamera sekaligus (StorageId 0 = bawaan server).
    // Simpan ke DB dulu, lalu terapkan langsung satu per satu; gagal menerapkan -> diulang tick berikutnya.
    public async Task<(bool Success, string Error, int Changed)> SetStorageAsync(CctvCameraStorageMoveRequest r, int userId)
    {
        var ids = r.CameraIds.Where(i => i > 0).Distinct().ToList();
        if (ids.Count == 0) return (false, "Pilih minimal satu kamera.", 0);

        var hasil = await ManageAsync(
            "EXEC cctv.SIS_Camera_Manage @Action = 'SET_STORAGE', @CameraIds = @CameraIds, @StorageId = @StorageId, @UserId = @UserId",
            P("@CameraIds", System.Text.Json.JsonSerializer.Serialize(ids)), P("@StorageId", r.StorageId), P("@UserId", userId));

        if (hasil.Success) await TerapkanAsync(ids.ToArray());
        return hasil;
    }

    // Terapkan kamera ke MediaMTX dengan nilai dari DB (sumber kebenaran), bukan dari request.
    private async Task TerapkanAsync(params int[] cameraIds)
    {
        if (!_qualitySync.Enabled) return;
        try
        {
            var targets = await GetSyncTargetsAsync();
            foreach (var cam in targets.Cameras.Where(c => cameraIds.Contains(c.CameraId)))
                await _qualitySync.ApplyCameraAsync(_mtx, cam, targets, _storage, CancellationToken.None);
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
                    RecordQuality = Str(reader, "RecordQuality") ?? CctvRecordQuality.Sub,
                    StorageId = Int(reader, "StorageId"),          // Prompt 103
                    StorageRoot = Str(reader, "StorageRoot"),
                    RetentionDays = Int(reader, "RetentionDays"),          // Tambahan A
                    RetentionEverSet = reader.GetBoolean(reader.GetOrdinal("RetentionEverSet")),
                    TranscodeH264 = reader.GetBoolean(reader.GetOrdinal("TranscodeH264"))   // Prompt 105
                });
            }

            if (await reader.NextResultAsync(ct))
            {
                while (await reader.ReadAsync(ct)) deleted.Add(reader.GetString(0));
            }

            // Prompt 103: semua lokasi (termasuk yang dihapus).
            var storages = new List<CctvSyncStorage>();
            if (await reader.NextResultAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                    storages.Add(new CctvSyncStorage(reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2)));
            }

            return new CctvSyncTargets(cameras, deleted, storages);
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

    // Prompt 102: simpan "Atur 5 arah". Validasi isi (5 arah, rentang angka) di sini; sama dengan bawaan
    // -> NULL (ikut bawaan). Kamera harus sudah tersimpan sebagai FISHEYE (ditegakkan SP).
    public Task<(bool Success, string Error, int Id)> SetFisheyeAsync(int cameraId, string? fisheyeJson, int userId)
    {
        string? json = null;
        if (!string.IsNullOrWhiteSpace(fisheyeJson))
        {
            if (!CctvFisheye.TryParse(fisheyeJson, out var config, out var err))
                return Task.FromResult((false, err ?? "Pengaturan fisheye tidak valid.", 0));
            if (!CctvFisheye.IsDefault(config!)) json = CctvFisheye.Serialize(config!);
        }

        return ManageAsync(
            "EXEC cctv.SIS_Camera_Manage @Action = 'SET_FISHEYE', @CameraId = @CameraId, @FisheyeJson = @FisheyeJson, @UserId = @UserId",
            P("@CameraId", cameraId),
            new SqlParameter("@FisheyeJson", SqlDbType.NVarChar, -1) { Value = (object?)json ?? DBNull.Value },
            P("@UserId", userId));
    }

    // Ambil path dari MediaMTX -> SYNC_ADD per path. Path yang sudah ada dilewati di SP.
    public async Task<CctvSyncResultDto> SyncAsync(int userId, CancellationToken ct = default)
    {
        var mtx = await _mtx.GetPathsAsync(ct);
        var hasil = new CctvSyncResultDto { Reachable = mtx.Reachable, PathCount = mtx.Paths.Count };
        if (!mtx.Reachable) return hasil;

        // Path ubahan H264 ("<path>_h264") bukan kamera tersendiri -- dipakai live view kamera induknya.
        // Prompt 100: path mosaik TV ("mos_*") juga bukan kamera.
        // Prompt 103: path arsip rekaman lama ("<path>_arsip<N>") juga bukan kamera.
        foreach (var path in mtx.Paths.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                     .Where(n => !IsLiveAlias(n) && !CctvMosaicRules.IsMosaicPath(n)
                                 && !CctvRecordPath.IsArchivePath(n)))   // Prompt 103: path arsip bukan kamera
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
    public async Task<(string MtxPath, string Name, bool TranscodeH264)?> GetPathAsync(int cameraId, CancellationToken ct = default)
    {
        var detail = await GetByIdAsync(cameraId, ct);
        return detail is null ? null : (detail.MtxPath, detail.Name, detail.TranscodeH264);
    }

    // Prompt 105: codec video yang sedang dikirim kamera menurut MediaMTX (form Ubah kamera).
    public Task<string?> GetVideoCodecAsync(string mtxPath, CancellationToken ct = default) =>
        _mtx.GetVideoCodecAsync(mtxPath, ct);

    // 2026-11-24: kamera H265 di-ubah ke H264 oleh ffmpeg di MediaMTX ke path "<path>_h264".
    // Prompt 105: hanya kamera ber-transcode_h264 = 1; perintahnya dibentuk CctvTranscode (runOnAvailable).
    private const string LiveAliasSuffix = "_h264";

    public static string LiveAlias(string mtxPath) => mtxPath + LiveAliasSuffix;

    public static bool IsLiveAlias(string mtxPath) => mtxPath.EndsWith(LiveAliasSuffix, StringComparison.OrdinalIgnoreCase);

    // Path untuk LIVE view: "<path>_h264" kalau transcode hidup dan path itu siap di MediaMTX, selain itu path kamera.
    public async Task<string> GetLivePathAsync(string mtxPath, bool transcode, CancellationToken ct = default)
    {
        if (!transcode) return mtxPath;   // Prompt 105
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
                MatchedBy = reader.GetString(reader.GetOrdinal("MatchedBy")),
                Fisheye = CctvFisheye.Effective(Str(reader, "LensType"), Str(reader, "FisheyeJson"))   // Prompt 102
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
