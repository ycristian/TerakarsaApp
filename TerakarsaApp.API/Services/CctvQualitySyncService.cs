using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Services;

// Prompt 101: satu kamera untuk sinkron path (dari cctv.SIS_Camera_SyncList). Memegang kode
// TERENKRIPSI -- ToString() disamarkan, jangan diserialisasi / dikirim ke browser.
public sealed class CctvSyncCamera
{
    public int CameraId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string MtxPath { get; set; } = string.Empty;
    public string? IpAddress { get; set; }
    public int RtspPort { get; set; } = CctvRtspSource.DefaultPort;
    public string? RtspUser { get; set; }
    public int RtspChannel { get; set; } = CctvRtspSource.DefaultChannel;
    public byte[]? RtspSecret { get; set; }
    public string? MtxExtraJson { get; set; }
    public string RecordQuality { get; set; } = CctvRecordQuality.Sub;
    // Prompt 103: lokasi rekaman. Null = bawaan server (recordPath tidak disentuh).
    public int? StorageId { get; set; }
    public string? StorageRoot { get; set; }
    // Prompt 103 Tambahan A: masa simpan (hari). Null = bawaan server; RetentionEverSet = pernah diatur Terakarsa
    // (dikosongkan lagi -> recordDeleteAfter dikembalikan ke bawaan). Tidak pernah diatur -> tidak disentuh.
    public int? RetentionDays { get; set; }
    public bool RetentionEverSet { get; set; }
    // Prompt 105: transcode live H.265 -> H.264 ("<path>_h264") dipasang lewat runOnAvailable.
    public bool TranscodeH264 { get; set; }

    // Dikelola = punya IP dan kode -> Terakarsa yang mendaftarkan path ke MediaMTX (add/patch/delete).
    public bool IsManaged => !string.IsNullOrWhiteSpace(IpAddress) && RtspSecret is { Length: > 0 };

    public override string ToString() => $"CctvSyncCamera {{ {MtxPath}, dikelola = {IsManaged} }}";
}

// Prompt 103: lokasi rekaman (semua, termasuk yang sudah dihapus) -- result set 3 SIS_Camera_SyncList.
public sealed record CctvSyncStorage(int StorageId, string RootPath, bool IsDeleted);

// Prompt 101: hasil cctv.SIS_Camera_SyncList. DeletedManagedPaths = path kamera yang sudah dihapus,
// pernah dikelola, dan tidak dipakai kamera hidup lain (kandidat DELETE di MediaMTX).
// Prompt 103: Storages = semua folder lokasi (kosong = fitur lokasi belum dipakai -> recordPath tidak disentuh).
public sealed record CctvSyncTargets(List<CctvSyncCamera> Cameras, List<string> DeletedManagedPaths,
    List<CctvSyncStorage>? Storages = null)
{
    public IReadOnlyList<CctvSyncStorage> AllStorages => Storages ?? new List<CctvSyncStorage>();

    public override string ToString() => $"CctvSyncTargets ({Cameras.Count} kamera, {DeletedManagedPaths.Count} path terhapus)";
}

// Prompt 97: sinkron kualitas rekaman (cctv.cameras.record_quality) ke source path MediaMTX.
// Prompt 101: diperluas jadi sinkron path PENUH. Database = sumber kebenaran; perubahan lewat API
// MediaMTX hanya di memori MediaMTX (hilang saat MediaMTX restart / mediamtx.yml dimuat ulang), karena
// itu dicek ulang berkala oleh CctvQualitySyncHostedService (satu loop, satu kunci).
//
//  - Kamera DIKELOLA (IP + kode): source dibentuk dari DB. Path belum ada -> add (mtx_extra_json +
//    source). Path ada -> bandingkan PER KOMPONEN; beda -> PATCH source; sama -> TIDAK PATCH.
//  - Kamera TIDAK dikelola: perilaku Prompt 97 apa adanya (tukar kualitas pada source yang ada).
//  - Kamera dihapus yang pernah dikelola: path dihapus dari MediaMTX (kalau tidak dipakai kamera lain).
//  - Kunci enkripsi kosong/salah: kamera yang punya kode TIDAK disentuh (tidak add/patch/delete).
//  - Cctv:PathSyncEnabled = false: tidak ada panggilan yang mengubah MediaMTX dari class ini.
//
// Prompt 103: lokasi rekaman per kamera (recordPath), di loop & kunci yang sama.
//  - Kamera dengan lokasi: recordPath = <root lokasi>\%path\<pola nama file dari pathdefaults>.
//    Dibandingkan dengan recordPath yang berlaku (huruf besar-kecil & garis miring diabaikan) dan
//    di-PATCH hanya kalau beda -- digabung dengan PATCH source supaya kamera hanya putus sekali.
//  - Kamera "bawaan server": recordPath TIDAK disentuh, kecuali recordPath-nya masih di folder salah
//    satu lokasi (pernah dipindah Terakarsa) -> dikembalikan ke bawaan (mtx_extra_json / pathdefaults).
//  - Belum ada lokasi sama sekali: tidak ada panggilan tambahan (deploy tidak memutus kamera).
//  - Folder lokasi tujuan tidak ada / terkunci: tidak dipindah (status LOKASI_TIDAK_TERJANGKAU).
//    Tidak ada pindah otomatis ke lokasi lain.
//  - Setelah recordPath pindah, folder lama yang berisi rekaman diganti nama <root>\<path>_arsip<N> dan
//    didaftarkan sebagai path arsip (tanpa source, record: false) supaya MediaMTX sendiri yang melayani
//    playback & menghapus saat kedaluwarsa. Tiap tick: ganti nama yang tertunda, pastikan path arsip
//    aktif ada (pulih setelah MediaMTX restart), bersihkan arsip kedaluwarsa (hapus path, lalu hapus
//    folder HANYA kalau sudah kosong). File rekaman tidak pernah dibaca / disalin / dipindah / dihapus API.
//
// Prompt 105: transcode live (transcode_h264), di loop & kunci yang sama (perintah: CctvTranscode).
//  - 1: runOnAvailable = perintah ffmpeg + restart otomatis; path tujuan "<path>_h264" dipastikan ada
//    (publisher, record: false). 0: perintah transcode dilepas (runOnAvailable lain tidak disentuh).
//  - Digabung dalam PATCH yang sama dengan source / recordPath, hanya kalau beda.
//
// Singleton: status per path di memori (tidak ke DB). Log tidak membanjiri: satu peringatan saat
// MediaMTX mulai tak terjangkau, satu info saat kembali, peringatan per path hanya saat statusnya
// berubah, satu peringatan kunci enkripsi.
//
// Kode & URL source hanya dipegang di variabel lokal selama satu penerapan; tidak pernah disimpan di
// field, di-log (kecuali disamarkan MaskCredentials), atau dikirim ke browser.
public class CctvQualitySync
{
    private readonly ConcurrentDictionary<string, string> _status = new(StringComparer.OrdinalIgnoreCase);
    // Satu penerapan dalam satu waktu: simpan / hapus kamera & tick background tidak mengubah MediaMTX
    // bersamaan (yang kedua membaca source yang sudah benar -> tidak PATCH ulang).
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly ILogger<CctvQualitySync> _logger;
    private readonly CctvOptions _options;
    private readonly CctvSecretProtector _protector;
    private bool _mtxDown;
    private bool _keyWarned;

    // Prompt 101: hasil tick penuh terakhir (banner jumlah tidak cocok di Master Kamera).
    private volatile CountSnapshot? _counts;

    private sealed record CountSnapshot(int Managed, int InMtx);

    public CctvQualitySync(ILogger<CctvQualitySync> logger, IOptions<CctvOptions> options, CctvSecretProtector protector)
    {
        _logger = logger;
        _options = options.Value;
        _protector = protector;
    }

    public bool IsMtxDown => _mtxDown;

    public bool Enabled => _options.PathSyncEnabled;

    public bool KeyValid => _protector.IsKeyValid;

    public (int? Managed, int? InMtx) LastCounts => _counts is { } c ? (c.Managed, c.InMtx) : (null, null);

    public string? GetStatus(string mtxPath) => _status.TryGetValue(mtxPath, out var s) ? s : null;

    // Tambahan A: recordPath terakhir yang terlihat berlaku per path (untuk statistik rekaman). Null = belum tahu.
    private readonly ConcurrentDictionary<string, string> _lastRecordPath = new(StringComparer.OrdinalIgnoreCase);

    public string? LastRecordPath(string mtxPath) => _lastRecordPath.TryGetValue(mtxPath, out var r) ? r : null;

    private void SimpanRecordPath(LokasiCtx ctx)
    {
        foreach (var (path, rp) in ctx.CurrentRecordPath)
            if (!string.IsNullOrWhiteSpace(rp)) _lastRecordPath[path] = rp;
    }

    // Buang status path yang sudah tidak terdaftar / dihapus.
    public void Retain(IEnumerable<string> mtxPaths)
    {
        var keep = new HashSet<string>(mtxPaths, StringComparer.OrdinalIgnoreCase);
        foreach (var key in _status.Keys.Where(k => !keep.Contains(k)).ToList())
            _status.TryRemove(key, out _);
    }

    // ==================== satu kamera ====================

    // Simpan form / tick: terapkan satu kamera (dikelola atau tidak). Tidak pernah melempar kecuali dibatalkan.
    // Prompt 103: targets = hasil SyncList yang sama (daftar lokasi); store = pencatat arsip rekaman lama
    // (null = recordPath tetap diterapkan, tetapi folder lama tidak diarsip).
    public async Task<string?> ApplyCameraAsync(CctvMediaMtxClient mtx, CctvSyncCamera cam, CctvSyncTargets targets,
        CctvStorageService? store, CancellationToken ct)
    {
        var ctx = new LokasiCtx(mtx, targets, store);
        var (status, _) = await ApplyCameraCoreLockedAsync(ctx, cam, ct);
        SimpanRecordPath(ctx);
        return status;
    }

    private async Task<(string? Status, bool? InMtx)> ApplyCameraCoreLockedAsync(LokasiCtx ctx, CctvSyncCamera cam, CancellationToken ct)
    {
        if (!Enabled) return (GetStatus(cam.MtxPath), null);

        await _lock.WaitAsync(ct);
        try
        {
            var hasil = cam.IsManaged
                ? await ApplyManagedCoreAsync(ctx, cam, ct)
                : (await ApplyQualityCoreAsync(ctx, cam, ct), (bool?)null);
            SetStatus(cam.MtxPath, hasil.Item1);
            return hasil;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Pesan exception HttpClient hanya berisi URL API MediaMTX (tanpa source), tetapi cukup
            // tipe exception supaya aman.
            _logger.LogWarning("Sinkron path {Path} gagal ({Jenis}).", cam.MtxPath, ex.GetType().Name);
            SetStatus(cam.MtxPath, CctvQualitySyncStatus.Menunggu);
            return (CctvQualitySyncStatus.Menunggu, null);
        }
        finally
        {
            _lock.Release();
        }
    }

    // Kamera dikelola: source dari DB. InMtx = path ada di konfigurasi MediaMTX setelah penerapan
    // (null = tidak diketahui: kunci salah / IP tidak valid / MediaMTX bermasalah).
    private async Task<(string? Status, bool? InMtx)> ApplyManagedCoreAsync(LokasiCtx ctx, CctvSyncCamera cam, CancellationToken ct)
    {
        var mtx = ctx.Mtx;
        var path = cam.MtxPath;
        if (!_protector.IsKeyValid)
        {
            WarnKeyOnce(null);
            return (CctvQualitySyncStatus.KunciSalah, null);
        }
        if (!_protector.TryUnprotect(cam.RtspSecret, out var secret))
        {
            WarnKeyOnce(path);
            return (CctvQualitySyncStatus.KunciSalah, null);
        }

        var desired = new CctvRtspSourceParts(
            string.IsNullOrWhiteSpace(cam.RtspUser) ? CctvRtspSource.DefaultUser : cam.RtspUser.Trim(),
            secret, cam.IpAddress!.Trim(), cam.RtspPort, cam.RtspChannel, cam.RecordQuality);
        var source = CctvRtspSource.Build(desired);
        if (source is null)
        {
            if (GetStatus(path) != CctvQualitySyncStatus.IpTidakValid)
                _logger.LogWarning("Kamera {Path}: IP / port / channel tidak bisa dipakai membentuk source ({Target}) — tidak diterapkan.",
                    path, desired.ToString());
            return (CctvQualitySyncStatus.IpTidakValid, null);
        }

        var get = await mtx.GetPathSourceAsync(path, ct);
        switch (get.Outcome)
        {
            case CctvMtxCallOutcome.Unreachable:
                TandaiMati();
                return (CctvQualitySyncStatus.Menunggu, null);
            case CctvMtxCallOutcome.Failed:
                TandaiHidup();
                if (GetStatus(path) != CctvQualitySyncStatus.Menunggu)
                    _logger.LogWarning("MediaMTX menolak membaca konfigurasi path {Path} (HTTP {Status}).", path, get.StatusCode);
                return (CctvQualitySyncStatus.Menunggu, null);
            case CctvMtxCallOutcome.NotFound:
            {
                TandaiHidup();
                var body = CctvRtspSource.BuildAddBody(cam.MtxExtraJson, source);
                // Prompt 103: kamera berlokasi -> recordPath lokasi ikut di body add (menang atas mtx_extra_json).
                // Lokasi belum bisa dipakai -> add dengan recordPath bawaan, dipindah tick berikutnya.
                var rpAdd = await RecordPathUntukAddAsync(ctx, cam, ct);
                if (rpAdd.Patch is not null) body["recordPath"] = rpAdd.Patch;
                // Tambahan A: masa simpan kamera ikut di body add (menang atas mtx_extra_json).
                var (okRd, rdAdd) = await DeleteAfterYangBerlakuAsync(ctx, cam, ct);
                if (okRd && rdAdd is not null) body["recordDeleteAfter"] = rdAdd;
                // Prompt 105: perintah transcode dari helper (menang atas mtx_extra_json).
                await PastikanPathTranscodeAsync(mtx, cam, ct);
                CctvTranscode.ApplyToAddBody(body, path, PerintahTranscode(cam));
                var add = await mtx.AddConfigPathAsync(path, body, ct);
                switch (add)
                {
                    case CctvMtxCallOutcome.Ok:
                        if (rpAdd.Patch is not null) ctx.CurrentRecordPath[path] = rpAdd.Patch;
                        _logger.LogInformation("Path {Path} ditambahkan ke MediaMTX dari database ({Target}{Extra}{Lokasi}).",
                            path, desired.ToString(), string.IsNullOrWhiteSpace(cam.MtxExtraJson) ? "" : " + setting tambahan",
                            rpAdd.Patch is null ? "" : $", rekaman di {CctvRecordPath.RootOf(rpAdd.Patch)}");
                        return (rpAdd.Status ?? CctvQualitySyncStatus.Sesuai, true);
                    case CctvMtxCallOutcome.Unreachable:
                        TandaiMati();
                        return (CctvQualitySyncStatus.Menunggu, null);
                    default:
                        if (GetStatus(path) != CctvQualitySyncStatus.Menunggu)
                            _logger.LogWarning("MediaMTX menolak menambah path {Path}.", path);
                        return (CctvQualitySyncStatus.Menunggu, false);
                }
            }
        }

        TandaiHidup();
        ctx.CurrentRecordPath[path] = get.RecordPath;

        // Sama per komponen -> JANGAN PATCH (PATCH memutus sambungan kamera beberapa detik).
        var sourceSama = CctvRtspSource.SameAsSource(get.Source, desired);
        var rek = await RencanaRecordPathAsync(ctx, cam, get.RecordPath, ct);
        var simpan = await RencanaDeleteAfterAsync(ctx, cam, get.RecordDeleteAfter, ct);   // Tambahan A
        await PastikanPathTranscodeAsync(mtx, cam, ct);   // Prompt 105
        var alih = RencanaTranscode(cam, get);
        if (sourceSama && rek.Patch is null && simpan.Patch is null && alih is null)
            return (rek.Status ?? simpan.Status ?? CctvQualitySyncStatus.Sesuai, true);

        var beda = sourceSama ? null : KomponenBeda(get.Source, desired);
        var patchBody = new System.Text.Json.Nodes.JsonObject();
        if (!sourceSama) patchBody["source"] = source;
        if (rek.Patch is not null) patchBody["recordPath"] = rek.Patch;
        if (simpan.Patch is not null) patchBody["recordDeleteAfter"] = simpan.Patch;
        GabungTranscode(patchBody, alih);

        var patch = await mtx.PatchPathAsync(path, patchBody, ct);
        switch (patch)
        {
            case CctvMtxCallOutcome.Ok:
                if (beda is not null)
                    _logger.LogInformation("Source path {Path} diperbarui dari database (berubah: {Komponen}).", path, beda);
                if (simpan.Patch is not null) LogMasaSimpan(path, get.RecordDeleteAfter, simpan.Patch);
                if (alih is not null) CatatTranscode(cam);
                if (rek.Patch is not null) await ArsipkanAsync(ctx, cam, get, rek.Patch, ct);
                return (rek.Status ?? simpan.Status ?? CctvQualitySyncStatus.Sesuai, true);
            case CctvMtxCallOutcome.Unreachable:
                TandaiMati();
                return (CctvQualitySyncStatus.Menunggu, null);
            case CctvMtxCallOutcome.NotFound:
                // Hilang di antara GET dan PATCH (mis. MediaMTX memuat ulang yml) -> ditambah tick berikutnya.
                return (CctvQualitySyncStatus.Menunggu, false);
            default:
                if (GetStatus(path) != CctvQualitySyncStatus.Menunggu)
                    _logger.LogWarning("MediaMTX menolak mengubah source path {Path}.", path);
                return (CctvQualitySyncStatus.Menunggu, true);
        }
    }

    // Nama komponen yang berbeda, untuk log (TANPA nilai user / kode).
    private static string KomponenBeda(string? currentSource, CctvRtspSourceParts desired)
    {
        if (!CctvRtspSource.TryParse(currentSource, out var cur)) return "source lama tidak berpola standar";
        var c = cur!;
        var list = new List<string>();
        if (!string.Equals(c.User, desired.User, StringComparison.Ordinal)) list.Add("user");
        if (!string.Equals(c.Secret, desired.Secret, StringComparison.Ordinal)) list.Add("kode");
        if (!string.Equals(c.Host, desired.Host, StringComparison.OrdinalIgnoreCase)) list.Add($"IP {c.Host} -> {desired.Host}");
        if (c.Port != desired.Port) list.Add($"port {c.Port} -> {desired.Port}");
        if (c.Channel != desired.Channel) list.Add($"channel {c.Channel} -> {desired.Channel}");
        if (c.Quality != desired.Quality) list.Add($"kualitas {c.Quality} -> {desired.Quality}");
        return list.Count == 0 ? "-" : string.Join(", ", list);
    }

    // Prompt 97 (kamera tidak dikelola): baca source -> tukar kualitas -> PATCH hanya kalau berbeda.
    // Prompt 103: recordPath lokasi ikut dicek; source & recordPath digabung dalam satu PATCH.
    private async Task<string?> ApplyQualityCoreAsync(LokasiCtx ctx, CctvSyncCamera cam, CancellationToken ct)
    {
        var mtx = ctx.Mtx;
        var mtxPath = cam.MtxPath;
        var quality = cam.RecordQuality;
        var get = await mtx.GetPathSourceAsync(mtxPath, ct);
        switch (get.Outcome)
        {
            case CctvMtxCallOutcome.Unreachable:
                TandaiMati();
                return StatusSaatMtxMati(quality);
            case CctvMtxCallOutcome.NotFound:
                // Prompt 101: tidak dikelola DAN path tidak ada -> isi kode supaya Terakarsa yang mendaftarkan.
                TandaiHidup();
                if (GetStatus(mtxPath) != CctvQualitySyncStatus.KodeBelumDiisi)
                    _logger.LogWarning("Path {Path} tidak ada di konfigurasi MediaMTX dan kode kamera belum diisi — kamera tidak bisa didaftarkan.", mtxPath);
                return CctvQualitySyncStatus.KodeBelumDiisi;
            case CctvMtxCallOutcome.Failed:
                TandaiHidup();
                if (GetStatus(mtxPath) != CctvQualitySyncStatus.Menunggu)
                    _logger.LogWarning("MediaMTX menolak membaca konfigurasi path {Path} (HTTP {Status}).", mtxPath, get.StatusCode);
                return CctvQualitySyncStatus.Menunggu;
        }

        TandaiHidup();
        ctx.CurrentRecordPath[mtxPath] = get.RecordPath;
        var rek = await RencanaRecordPathAsync(ctx, cam, get.RecordPath, ct);

        string? statusKualitas = null;
        string? sourceBaru = null;
        var swap = CctvMediaMtxClient.SwapQuality(get.Source, quality);
        if (!swap.Supported)
        {
            if (GetStatus(mtxPath) != CctvQualitySyncStatus.TidakDidukung)
                _logger.LogWarning("Source path {Path} tidak berpola .../Streaming/Channels/<ch><01|02> ({Source}) — kualitas tidak diubah.",
                    mtxPath, CctvMediaMtxClient.MaskCredentials(get.Source));
            statusKualitas = CctvQualitySyncStatus.TidakDidukung;
        }
        else if (swap.CurrentQuality != quality)
        {
            sourceBaru = swap.Source;
        }

        var simpan = await RencanaDeleteAfterAsync(ctx, cam, get.RecordDeleteAfter, ct);   // Tambahan A
        await PastikanPathTranscodeAsync(mtx, cam, ct);   // Prompt 105
        var alih = RencanaTranscode(cam, get);

        // Sudah sama -> JANGAN PATCH (PATCH memutus sambungan kamera beberapa detik).
        if (sourceBaru is null && rek.Patch is null && simpan.Patch is null && alih is null)
            return rek.Status ?? simpan.Status ?? statusKualitas ?? CctvQualitySyncStatus.Sesuai;

        var patchBody = new System.Text.Json.Nodes.JsonObject();
        if (sourceBaru is not null) patchBody["source"] = sourceBaru;
        if (rek.Patch is not null) patchBody["recordPath"] = rek.Patch;
        if (simpan.Patch is not null) patchBody["recordDeleteAfter"] = simpan.Patch;
        GabungTranscode(patchBody, alih);

        var patch = await mtx.PatchPathAsync(mtxPath, patchBody, ct);
        switch (patch)
        {
            case CctvMtxCallOutcome.Ok:
                if (sourceBaru is not null)
                    _logger.LogInformation("Kualitas rekaman path {Path} diganti {Dari} -> {Ke}.", mtxPath, swap.CurrentQuality, quality);
                if (simpan.Patch is not null) LogMasaSimpan(mtxPath, get.RecordDeleteAfter, simpan.Patch);
                if (alih is not null) CatatTranscode(cam);
                if (rek.Patch is not null) await ArsipkanAsync(ctx, cam, get, rek.Patch, ct);
                return rek.Status ?? simpan.Status ?? statusKualitas ?? CctvQualitySyncStatus.Sesuai;
            case CctvMtxCallOutcome.Unreachable:
                TandaiMati();
                return CctvQualitySyncStatus.Menunggu;
            case CctvMtxCallOutcome.NotFound:
                return CctvQualitySyncStatus.KodeBelumDiisi;
            default:
                if (GetStatus(mtxPath) != CctvQualitySyncStatus.Menunggu)
                    _logger.LogWarning("MediaMTX menolak mengubah source path {Path}.", mtxPath);
                return CctvQualitySyncStatus.Menunggu;
        }
    }

    // ==================== hapus path ====================

    // Kamera yang pernah dikelola dihapus: hapus path-nya dari MediaMTX. True = sudah tidak ada.
    // Kunci tidak valid / sinkron dimatikan -> tidak disentuh (false, dicoba lagi tick berikutnya).
    public async Task<bool> DeletePathAsync(CctvMediaMtxClient mtx, string mtxPath, CancellationToken ct)
    {
        if (!Enabled || !_protector.IsKeyValid) return false;
        if (CctvCameraService.IsLiveAlias(mtxPath) || CctvMosaicRules.IsMosaicPath(mtxPath)) return false;

        await _lock.WaitAsync(ct);
        try
        {
            var hasil = await mtx.DeleteConfigPathAsync(mtxPath, ct);
            switch (hasil)
            {
                case CctvMtxCallOutcome.Ok:
                    TandaiHidup();
                    _logger.LogInformation("Path {Path} dihapus dari MediaMTX (kamera dihapus di Master Kamera; file rekaman tetap).", mtxPath);
                    return true;
                case CctvMtxCallOutcome.NotFound:
                    TandaiHidup();
                    return true;
                case CctvMtxCallOutcome.Unreachable:
                    TandaiMati();
                    return false;
                default:
                    _logger.LogWarning("MediaMTX menolak menghapus path {Path} — dicoba lagi pada sinkron berikutnya.", mtxPath);
                    return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Hapus path {Path} gagal ({Jenis}).", mtxPath, ex.GetType().Name);
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    // ==================== satu tick penuh ====================

    public async Task RunTickAsync(CctvMediaMtxClient mtx, CctvSyncTargets targets, CctvStorageService? store, CancellationToken ct)
    {
        if (!Enabled) return;

        Retain(targets.Cameras.Select(c => c.MtxPath));
        var ctx = new LokasiCtx(mtx, targets, store);

        var managed = 0;
        var inMtx = 0;
        var countValid = true;
        var mtxMatiDiTickIni = false;

        foreach (var cam in targets.Cameras)
        {
            // Sekali tak terjangkau di tick ini, sisanya ditandai tanpa menunggu timeout per kamera.
            if (mtxMatiDiTickIni)
            {
                SetStatus(cam.MtxPath, cam.IsManaged ? CctvQualitySyncStatus.Menunggu : StatusSaatMtxMati(cam.RecordQuality));
                continue;
            }

            var (status, ada) = await ApplyCameraCoreLockedAsync(ctx, cam, ct);
            mtxMatiDiTickIni = _mtxDown;

            if (!cam.IsManaged || status is CctvQualitySyncStatus.KunciSalah or CctvQualitySyncStatus.IpTidakValid) continue;
            managed++;
            if (ada == true) inMtx++;
            else if (ada is null) countValid = false;   // tidak diketahui (MediaMTX bermasalah)
        }

        if (mtxMatiDiTickIni) countValid = false;
        _counts = countValid ? new CountSnapshot(managed, inMtx) : null;
        SimpanRecordPath(ctx);

        // Prompt 103: arsip rekaman lama (ganti nama tertunda, pemulihan path arsip, kedaluwarsa).
        if (!mtxMatiDiTickIni && store is not null)
        {
            await _lock.WaitAsync(ct);
            try
            {
                await ProsesArsipAsync(ctx, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                WarnArsip("tick", $"Proses arsip rekaman lama gagal ({ex.GetType().Name}) — dicoba lagi tick berikutnya.");
            }
            finally
            {
                _lock.Release();
            }
        }

        // Path kamera terhapus yang pernah dikelola: hapus dari MediaMTX kalau masih ada.
        if (mtxMatiDiTickIni || targets.DeletedManagedPaths.Count == 0) return;
        if (!_protector.IsKeyValid)
        {
            WarnKeyOnce(null);
            return;
        }

        var hidup = new HashSet<string>(targets.Cameras.Select(c => c.MtxPath), StringComparer.OrdinalIgnoreCase);
        var names = await mtx.ListConfigPathNamesAsync(ct);
        if (names is null) return;
        var ada2 = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);

        foreach (var path in targets.DeletedManagedPaths)
        {
            if (hidup.Contains(path) || !ada2.Contains(path)) continue;
            await DeletePathAsync(mtx, path, ct);
        }
    }

    // ==================== Prompt 103: lokasi rekaman (recordPath) ====================

    // Konteks satu penerapan / satu tick: pathdefaults dibaca paling banyak sekali, recordPath yang berlaku
    // per path dicatat (dipakai memutuskan ganti nama folder arsip yang tertunda).
    private sealed class LokasiCtx
    {
        public LokasiCtx(CctvMediaMtxClient mtx, CctvSyncTargets targets, CctvStorageService? store)
        {
            Mtx = mtx;
            Targets = targets;
            Store = store;
        }

        public CctvMediaMtxClient Mtx { get; }
        public CctvSyncTargets Targets { get; }
        public CctvStorageService? Store { get; }
        public IReadOnlyList<CctvSyncStorage> Storages => Targets.AllStorages;
        public Dictionary<string, string?> CurrentRecordPath { get; } = new(StringComparer.OrdinalIgnoreCase);

        private bool _defaultsDibaca;
        private string? _defaultsRecordPath;
        private string? _defaultsDeleteAfter;

        // (Ok, recordPath pathdefaults). Ok = false: MediaMTX tidak bisa dibaca (coba lagi nanti).
        public async Task<(bool Ok, string? RecordPath)> DefaultsAsync(CancellationToken ct)
        {
            var ok = await BacaDefaultsAsync(ct);
            return (ok, _defaultsRecordPath);
        }

        // Tambahan A: recordDeleteAfter pathdefaults (masa simpan bawaan server).
        public async Task<(bool Ok, string? DeleteAfter)> DefaultDeleteAfterAsync(CancellationToken ct)
        {
            var ok = await BacaDefaultsAsync(ct);
            return (ok, _defaultsDeleteAfter);
        }

        private async Task<bool> BacaDefaultsAsync(CancellationToken ct)
        {
            if (_defaultsDibaca) return true;
            var d = await Mtx.GetPathDefaultsAsync(ct);
            if (d.Outcome != CctvMtxCallOutcome.Ok || d.Config is null) return false;
            _defaultsRecordPath = Teks(d.Config, "recordPath");
            _defaultsDeleteAfter = Teks(d.Config, "recordDeleteAfter");
            _defaultsDibaca = true;
            return true;
        }

        private static string? Teks(System.Text.Json.Nodes.JsonObject o, string name) =>
            o.TryGetPropertyValue(name, out var v) && v is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var s)
                ? s
                : null;
    }

    private sealed record RencanaRekam(string? Patch, string? Status);

    // ==================== Prompt 103 Tambahan A: masa simpan (recordDeleteAfter) ====================

    // recordDeleteAfter yang seharusnya berlaku untuk kamera ini. Null = jangan sentuh.
    //  - retention_days terisi            -> "<hari*24>h"
    //  - kosong, pernah diatur Terakarsa  -> kembali ke bawaan (mtx_extra_json, lalu pathdefaults)
    //  - kosong, tidak pernah diatur      -> tidak disentuh (persis seperti sebelum Tambahan A)
    // Ok = false: pathdefaults tidak terbaca (coba lagi tick berikutnya).
    private static async Task<(bool Ok, string? Desired)> DeleteAfterYangBerlakuAsync(LokasiCtx ctx, CctvSyncCamera cam, CancellationToken ct)
    {
        if (cam.RetentionDays is int d && d > 0) return (true, CctvRecordPath.RetentionValue(d));
        if (!cam.RetentionEverSet) return (true, null);

        var extra = ExtraField(cam.MtxExtraJson, "recordDeleteAfter");
        if (extra is not null) return (true, extra);
        return await ctx.DefaultDeleteAfterAsync(ct);
    }

    private async Task<RencanaRekam> RencanaDeleteAfterAsync(LokasiCtx ctx, CctvSyncCamera cam, string? current, CancellationToken ct)
    {
        var (ok, desired) = await DeleteAfterYangBerlakuAsync(ctx, cam, ct);
        if (!ok) return new(null, CctvQualitySyncStatus.Menunggu);
        if (desired is null || CctvRecordPath.SameDuration(desired, current)) return new(null, null);
        return new(desired, null);
    }

    private void LogMasaSimpan(string path, string? dari, string ke) =>
        _logger.LogInformation("Masa simpan rekaman path {Path} diganti {Dari} -> {Ke}.", path, dari ?? "-", ke);

    // ==================== Prompt 105: transcode live (runOnAvailable) ====================

    // PATCH transcode terakhir per path. Kalau MediaMTX menjawab OK tetapi nilainya tetap beda, PATCH yang
    // sama tidak diulang tiap tick (tiap PATCH memutus kamera) -- dicoba lagi setelah jeda ini.
    private static readonly TimeSpan TranscodeJeda = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, (string Perintah, DateTime At)> _transcodePatch = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _transcodeWarn = new(StringComparer.OrdinalIgnoreCase);

    private string? PerintahTranscode(CctvSyncCamera cam) =>
        cam.TranscodeH264 && CctvPathRules.IsValidPath(cam.MtxPath) ? CctvTranscode.Command(_options, cam.MtxPath) : null;

    private System.Text.Json.Nodes.JsonObject? RencanaTranscode(CctvSyncCamera cam, CctvMtxSourceResult get)
    {
        var desired = PerintahTranscode(cam);
        var patch = CctvTranscode.BuildPatch(get, cam.MtxPath, desired);
        if (patch is null) return null;

        if (_transcodePatch.TryGetValue(cam.MtxPath, out var t) && t.Perintah == (desired ?? string.Empty)
            && DateTime.UtcNow - t.At < TranscodeJeda)
        {
            if (_transcodeWarn.TryAdd(cam.MtxPath, true))
                _logger.LogWarning("MediaMTX menerima perubahan transcode path {Path} tetapi nilainya tidak berlaku — dicoba lagi {Menit} menit lagi.",
                    cam.MtxPath, (int)TranscodeJeda.TotalMinutes);
            return null;
        }
        return patch;
    }

    private static void GabungTranscode(System.Text.Json.Nodes.JsonObject body, System.Text.Json.Nodes.JsonObject? alih)
    {
        if (alih is null) return;
        foreach (var (k, v) in alih) body[k] = v?.DeepClone();
    }

    // Perintahnya sendiri tidak di-log.
    private void CatatTranscode(CctvSyncCamera cam)
    {
        _transcodePatch[cam.MtxPath] = (PerintahTranscode(cam) ?? string.Empty, DateTime.UtcNow);
        _transcodeWarn.TryRemove(cam.MtxPath, out _);
        _logger.LogInformation("Transcode live path {Path} {Status}.", cam.MtxPath,
            cam.TranscodeH264 ? "dipasang / diperbarui" : "dilepas");
    }

    // Path tujuan "<path>_h264" harus ada di konfigurasi supaya ffmpeg boleh mengirim (tanpa mediamtx.yml).
    // record: false -> hasil transcode tidak ikut direkam. Gagal -> dicoba lagi tick berikutnya.
    private async Task PastikanPathTranscodeAsync(CctvMediaMtxClient mtx, CctvSyncCamera cam, CancellationToken ct)
    {
        if (PerintahTranscode(cam) is null) return;
        var alias = CctvCameraService.LiveAlias(cam.MtxPath);
        if (await mtx.ConfigPathExistsAsync(alias, ct) != CctvMtxCallOutcome.NotFound) return;

        var hasil = await mtx.AddConfigPathAsync(alias,
            new System.Text.Json.Nodes.JsonObject { ["source"] = "publisher", ["record"] = false }, ct);
        if (hasil == CctvMtxCallOutcome.Ok)
        {
            _transcodeWarn.TryRemove(alias, out _);
            _logger.LogInformation("Path transcode {Alias} didaftarkan ke MediaMTX.", alias);
        }
        else if (_transcodeWarn.TryAdd(alias, true))
        {
            _logger.LogWarning("MediaMTX menolak mendaftarkan path transcode {Alias} ({Hasil}) — dicoba lagi tick berikutnya.", alias, hasil);
        }
    }

    // recordPath yang harus di-PATCH (null = jangan sentuh) + status penanda bila ada masalah.
    private async Task<RencanaRekam> RencanaRecordPathAsync(LokasiCtx ctx, CctvSyncCamera cam, string? current, CancellationToken ct)
    {
        // Belum ada lokasi sama sekali -> tanpa panggilan tambahan, recordPath tidak disentuh.
        if (ctx.Storages.Count == 0) return new(null, null);

        if (string.IsNullOrWhiteSpace(cam.StorageRoot))
        {
            // Bawaan server: hanya dikembalikan kalau recordPath masih di folder lokasi Terakarsa.
            var curRoot = CctvRecordPath.RootOf(current);
            if (curRoot is null || !ctx.Storages.Any(s => CctvRecordPath.Same(s.RootPath, curRoot))) return new(null, null);

            var target = ExtraRecordPath(cam.MtxExtraJson);
            if (target is null)
            {
                var (ok, def) = await ctx.DefaultsAsync(ct);
                if (!ok) return new(null, CctvQualitySyncStatus.Menunggu);
                target = def;
            }
            if (string.IsNullOrWhiteSpace(target) || CctvRecordPath.Same(target, current)) return new(null, null);
            return new(target, null);
        }

        var (ok2, defaults) = await ctx.DefaultsAsync(ct);
        if (!ok2) return new(null, CctvQualitySyncStatus.Menunggu);

        var desired = CctvRecordPath.Build(cam.StorageRoot, defaults);
        if (desired is null)
        {
            if (GetStatus(cam.MtxPath) != CctvQualitySyncStatus.PolaRekamanTidakDidukung)
                _logger.LogWarning("recordPath bawaan MediaMTX bukan <folder>\\%path\\<pola file> — lokasi rekaman {Path} tidak diterapkan.", cam.MtxPath);
            return new(null, CctvQualitySyncStatus.PolaRekamanTidakDidukung);
        }
        if (CctvRecordPath.Same(desired, current)) return new(null, null);

        // Tidak ada pindah ke folder yang tidak terjangkau (MediaMTX akan gagal menulis rekaman).
        if (!CctvArchiveFolders.Exists(cam.StorageRoot))
        {
            if (GetStatus(cam.MtxPath) != CctvQualitySyncStatus.LokasiTidakTerjangkau)
                _logger.LogWarning("Lokasi rekaman {Root} untuk path {Path} tidak terjangkau — kamera tetap merekam di lokasi lama.",
                    cam.StorageRoot, cam.MtxPath);
            return new(null, CctvQualitySyncStatus.LokasiTidakTerjangkau);
        }
        return new(desired, null);
    }

    // Body add path baru: recordPath lokasi kalau bisa (null = ikut bawaan / mtx_extra_json).
    private async Task<RencanaRekam> RecordPathUntukAddAsync(LokasiCtx ctx, CctvSyncCamera cam, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cam.StorageRoot)) return new(null, null);
        var (ok, defaults) = await ctx.DefaultsAsync(ct);
        if (!ok) return new(null, CctvQualitySyncStatus.Menunggu);
        var desired = CctvRecordPath.Build(cam.StorageRoot, defaults);
        if (desired is null) return new(null, CctvQualitySyncStatus.PolaRekamanTidakDidukung);
        if (!CctvArchiveFolders.Exists(cam.StorageRoot)) return new(null, CctvQualitySyncStatus.LokasiTidakTerjangkau);
        return new(desired, null);
    }

    private static string? ExtraRecordPath(string? extraJson) => ExtraField(extraJson, "recordPath");

    // Satu field teks dari mtx_extra_json (null = tidak ada / JSON rusak).
    private static string? ExtraField(string? extraJson, string name)
    {
        if (string.IsNullOrWhiteSpace(extraJson)) return null;
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(extraJson) is System.Text.Json.Nodes.JsonObject o
                   && o.TryGetPropertyValue(name, out var v)
                   && v is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var s)
                   && !string.IsNullOrWhiteSpace(s)
                ? s
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // ==================== Prompt 103: arsip rekaman lama ====================

    private const int GantiNamaPercobaan = 3;
    private static readonly TimeSpan GantiNamaJeda = TimeSpan.FromMilliseconds(1500);

    // Dipanggil setelah PATCH recordPath berhasil. Folder lama berisi rekaman -> catat arsip, ganti nama
    // folder, daftarkan path arsip. Tidak pernah melempar (gagal = dicoba lagi tick berikutnya).
    private async Task ArsipkanAsync(LokasiCtx ctx, CctvSyncCamera cam, CctvMtxSourceResult lama, string baru, CancellationToken ct)
    {
        ctx.CurrentRecordPath[cam.MtxPath] = baru;
        var oldRp = lama.RecordPath;
        _logger.LogInformation("Lokasi rekaman path {Path} dipindah: {Dari} -> {Ke}.",
            cam.MtxPath, CctvRecordPath.RootOf(oldRp) ?? "(pola lain)", CctvRecordPath.RootOf(baru) ?? baru);

        if (ctx.Store is null || string.IsNullOrWhiteSpace(oldRp) || CctvRecordPath.Same(oldRp, baru)) return;

        try
        {
            var oldRoot = CctvRecordPath.RootOf(oldRp);
            int? dari = oldRoot is null ? null
                : ctx.Storages.FirstOrDefault(s => CctvRecordPath.Same(s.RootPath, oldRoot))?.StorageId;
            var sudah = await ctx.Store.GetArchiveRowsAsync(null, cam.MtxPath, openOnly: false, ct);
            var n = sudah.Count == 0 ? 1 : sudah.Max(a => a.ArchiveNo) + 1;

            if (oldRoot is null)
            {
                await ctx.Store.CreateArchiveAsync(new CctvArchiveNew(cam.CameraId, cam.MtxPath, n,
                    CctvRecordPath.ArchiveName(cam.MtxPath, n), oldRp, lama.RecordFormat, lama.RecordDeleteAfter,
                    null, null, dari, cam.StorageId, null, CctvArchiveStatus.TidakDidukung,
                    "pola recordPath lama bukan <folder>\\%path\\<pola file>"), ct);
                _logger.LogWarning("Path {Path}: pola recordPath lama tidak didukung — rekaman lama tidak diarsip (tetap di folder lamanya).", cam.MtxPath);
                return;
            }

            // Tambahan A: arsip memakai masa simpan kamera kalau diatur (selain itu nilai lama).
            var (okRd, rdKamera) = await DeleteAfterYangBerlakuAsync(ctx, cam, ct);
            var deleteAfter = okRd && rdKamera is not null ? rdKamera : lama.RecordDeleteAfter;

            var folderLama = $"{oldRoot}\\{cam.MtxPath}";
            if (CctvArchiveFolders.HasAnyFile(folderLama) == false) return;   // tidak ada rekaman di folder lama

            while (CctvArchiveFolders.Exists($"{oldRoot}\\{CctvRecordPath.ArchiveName(cam.MtxPath, n)}")) n++;
            var nama = CctvRecordPath.ArchiveName(cam.MtxPath, n);
            var row = new CctvArchiveRow
            {
                CameraId = cam.CameraId,
                MtxPath = cam.MtxPath,
                ArchiveNo = n,
                ArchivePath = nama,
                RecordPath = oldRp,
                RecordFormat = lama.RecordFormat,
                DeleteAfter = deleteAfter,
                SourceFolder = folderLama,
                ArchiveFolder = $"{oldRoot}\\{nama}",
                Status = CctvArchiveStatus.Menunggu
            };
            row.ArchiveId = await ctx.Store.CreateArchiveAsync(new CctvArchiveNew(row.CameraId, row.MtxPath, n, nama,
                oldRp, row.RecordFormat, row.DeleteAfter, row.SourceFolder, row.ArchiveFolder, dari, cam.StorageId,
                CctvRecordPath.ExpiresAt(DateTime.Now, row.DeleteAfter), CctvArchiveStatus.Menunggu, null), ct);

            // MediaMTX baru memuat ulang path: segmen terakhir mungkin belum dilepas -> beberapa kali coba.
            string? err = null;
            for (var i = 0; i < GantiNamaPercobaan; i++)
            {
                err = CctvArchiveFolders.TryRename(row.SourceFolder, row.ArchiveFolder);
                if (err is null) break;
                await Task.Delay(GantiNamaJeda, ct);
            }

            if (err is null) await AktifkanArsipAsync(ctx, row, null, ct);
            else await SetArsipAsync(ctx, row, CctvArchiveStatus.Menunggu, err, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            WarnArsip(cam.MtxPath, $"Rekaman lama path {cam.MtxPath} gagal dicatat sebagai arsip ({ex.GetType().Name}) — folder lama tetap di tempatnya.");
        }
    }

    // Tick: semua arsip terbuka.
    private async Task ProsesArsipAsync(LokasiCtx ctx, CancellationToken ct)
    {
        var rows = (await ctx.Store!.GetArchiveRowsAsync(null, null, openOnly: true, ct))
            .Where(a => a.Status is CctvArchiveStatus.Menunggu or CctvArchiveStatus.Aktif or CctvArchiveStatus.Kedaluwarsa)
            .ToList();
        if (rows.Count == 0) return;

        var names = await ctx.Mtx.ListConfigPathNamesAsync(ct);
        if (names is null) return;   // MediaMTX bermasalah -> tick berikutnya
        var ada = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var hidup = new HashSet<string>(ctx.Targets.Cameras.Select(c => c.MtxPath), StringComparer.OrdinalIgnoreCase);
        var now = DateTime.Now;

        foreach (var row in rows)
        {
            // Tambahan A: masa simpan arsip ikut kameranya (recordDeleteAfter + waktu kedaluwarsa dihitung ulang).
            if (row.Status is CctvArchiveStatus.Menunggu or CctvArchiveStatus.Aktif)
                await SelaraskanMasaSimpanArsipAsync(ctx, row, ada, ct);

            switch (row.Status)
            {
                case CctvArchiveStatus.Menunggu:
                    await LanjutGantiNamaAsync(ctx, row, hidup, ada, ct);
                    break;

                case CctvArchiveStatus.Aktif when row.ExpiresAt is DateTime e && now >= e:
                    if (await HapusPathArsipAsync(ctx, row, ada, ct)) await BersihkanFolderAsync(ctx, row, ct);
                    break;

                case CctvArchiveStatus.Aktif:
                    if (!ada.Contains(row.ArchivePath)) await DaftarkanPathArsipAsync(ctx, row, ct);
                    break;

                case CctvArchiveStatus.Kedaluwarsa:
                    if (await HapusPathArsipAsync(ctx, row, ada, ct)) await BersihkanFolderAsync(ctx, row, ct);
                    break;
            }
        }
    }

    private async Task SelaraskanMasaSimpanArsipAsync(LokasiCtx ctx, CctvArchiveRow row, HashSet<string> adaDiMtx, CancellationToken ct)
    {
        var cam = ctx.Targets.Cameras.FirstOrDefault(c => c.CameraId == row.CameraId);
        if (cam is null) return;   // kamera sudah dihapus -> arsip tetap dengan masa simpannya sendiri

        var (ok, desired) = await DeleteAfterYangBerlakuAsync(ctx, cam, ct);
        if (!ok || desired is null || CctvRecordPath.SameDuration(desired, row.DeleteAfter)) return;

        if (row.Status == CctvArchiveStatus.Aktif && adaDiMtx.Contains(row.ArchivePath) && CctvRecordPath.IsArchivePath(row.ArchivePath))
        {
            var hasil = await ctx.Mtx.PatchPathAsync(row.ArchivePath,
                new System.Text.Json.Nodes.JsonObject { ["recordDeleteAfter"] = desired }, ct);
            if (hasil != CctvMtxCallOutcome.Ok)
            {
                WarnArsip(row.ArchivePath, $"MediaMTX menolak mengubah masa simpan path arsip {row.ArchivePath} ({hasil}) — dicoba lagi tick berikutnya.");
                return;
            }
        }

        var expires = CctvRecordPath.ExpiresAt(row.MovedAt, desired);
        await ctx.Store!.SetArchiveRetentionAsync(row.ArchiveId, desired, expires, ct);
        _logger.LogInformation("Masa simpan arsip {Arsip} ikut kamera: {Dari} -> {Ke}.", row.ArchivePath, row.DeleteAfter ?? "-", desired);
        row.DeleteAfter = desired;
        row.ExpiresAt = expires;
    }

    private async Task LanjutGantiNamaAsync(LokasiCtx ctx, CctvArchiveRow row, HashSet<string> hidup,
        HashSet<string> adaDiMtx, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(row.SourceFolder) || string.IsNullOrEmpty(row.ArchiveFolder)) return;

        if (hidup.Contains(row.MtxPath))
        {
            // recordPath kamera tick ini belum diketahui (MediaMTX gagal dibaca) -> tunggu.
            if (!ctx.CurrentRecordPath.TryGetValue(row.MtxPath, out var cur)) return;

            // Kamera kembali merekam ke folder ini: rekaman lama tetap bisa diputar dari path kamera.
            if (CctvRecordPath.Same(CctvRecordPath.FolderFor(cur, row.MtxPath), row.SourceFolder))
            {
                await SetArsipAsync(ctx, row, CctvArchiveStatus.Batal, "kamera kembali merekam di folder ini", ct);
                return;
            }
        }

        if (!CctvArchiveFolders.Exists(row.SourceFolder))
        {
            if (CctvArchiveFolders.Exists(row.ArchiveFolder)) await AktifkanArsipAsync(ctx, row, adaDiMtx, ct);
            else await SetArsipAsync(ctx, row, CctvArchiveStatus.Batal, "folder lama tidak ditemukan", ct);
            return;
        }

        var err = CctvArchiveFolders.TryRename(row.SourceFolder, row.ArchiveFolder);
        if (err is null) await AktifkanArsipAsync(ctx, row, adaDiMtx, ct);
        else if (err != row.LastError) await SetArsipAsync(ctx, row, CctvArchiveStatus.Menunggu, err, ct);
    }

    private async Task AktifkanArsipAsync(LokasiCtx ctx, CctvArchiveRow row, HashSet<string>? adaDiMtx, CancellationToken ct)
    {
        await SetArsipAsync(ctx, row, CctvArchiveStatus.Aktif, null, ct);
        _logger.LogInformation("Folder rekaman lama path {Path} jadi arsip {Folder}.", row.MtxPath, row.ArchiveFolder);
        if (adaDiMtx is null || !adaDiMtx.Contains(row.ArchivePath)) await DaftarkanPathArsipAsync(ctx, row, ct);
    }

    // Path arsip: tanpa source, record: false, recordPath = pola lama (masih memuat %path -> folder arsip).
    // recordFormat & recordDeleteAfter lama ikut supaya playback & penghapusan MediaMTX sama seperti dulu.
    private async Task DaftarkanPathArsipAsync(LokasiCtx ctx, CctvArchiveRow row, CancellationToken ct)
    {
        if (!CctvRecordPath.IsArchivePath(row.ArchivePath)) return;

        var body = new System.Text.Json.Nodes.JsonObject
        {
            ["record"] = false,
            ["recordPath"] = row.RecordPath
        };
        if (!string.IsNullOrWhiteSpace(row.RecordFormat)) body["recordFormat"] = row.RecordFormat;
        if (!string.IsNullOrWhiteSpace(row.DeleteAfter)) body["recordDeleteAfter"] = row.DeleteAfter;

        var hasil = await ctx.Mtx.AddConfigPathAsync(row.ArchivePath, body, ct);
        if (hasil == CctvMtxCallOutcome.Ok)
        {
            _logger.LogInformation("Path arsip {Arsip} didaftarkan ke MediaMTX (rekaman lama {Path}).", row.ArchivePath, row.MtxPath);
            _arsipWarn.TryRemove(row.ArchivePath, out _);
        }
        else
        {
            WarnArsip(row.ArchivePath, $"MediaMTX menolak mendaftarkan path arsip {row.ArchivePath} ({hasil}) — dicoba lagi tick berikutnya.");
        }
    }

    // Kedaluwarsa: hapus path arsip dari MediaMTX. True = sudah tidak ada.
    private async Task<bool> HapusPathArsipAsync(LokasiCtx ctx, CctvArchiveRow row, HashSet<string> adaDiMtx, CancellationToken ct)
    {
        if (!adaDiMtx.Contains(row.ArchivePath)) return true;
        if (!CctvRecordPath.IsArchivePath(row.ArchivePath)) return false;   // pengaman: hanya path arsip

        var hasil = await ctx.Mtx.DeleteConfigPathAsync(row.ArchivePath, ct);
        if (hasil is CctvMtxCallOutcome.Ok or CctvMtxCallOutcome.NotFound)
        {
            _logger.LogInformation("Path arsip {Arsip} dihapus dari MediaMTX (masa simpan habis).", row.ArchivePath);
            return true;
        }
        WarnArsip(row.ArchivePath, $"MediaMTX menolak menghapus path arsip {row.ArchivePath} ({hasil}) — dicoba lagi tick berikutnya.");
        return false;
    }

    // Folder arsip dihapus HANYA kalau sudah kosong; masih berisi -> KEDALUWARSA, dicek lagi tiap tick.
    private async Task BersihkanFolderAsync(LokasiCtx ctx, CctvArchiveRow row, CancellationToken ct)
    {
        var err = string.IsNullOrEmpty(row.ArchiveFolder) ? null : CctvArchiveFolders.TryDeleteEmptyTree(row.ArchiveFolder);
        if (err is null)
        {
            await SetArsipAsync(ctx, row, CctvArchiveStatus.Selesai, null, ct);
            _logger.LogInformation("Arsip {Arsip} selesai: path dihapus, folder arsip kosong dihapus.", row.ArchivePath);
        }
        else if (row.Status != CctvArchiveStatus.Kedaluwarsa || err != row.LastError)
        {
            await SetArsipAsync(ctx, row, CctvArchiveStatus.Kedaluwarsa, err, ct);
        }
    }

    private static async Task SetArsipAsync(LokasiCtx ctx, CctvArchiveRow row, string status, string? err, CancellationToken ct)
    {
        await ctx.Store!.SetArchiveStatusAsync(row.ArchiveId, status, err, ct);
        row.Status = status;
        row.LastError = err;
    }

    // Satu peringatan per kunci sampai pesannya berubah (log tidak membanjiri tiap tick).
    private readonly ConcurrentDictionary<string, string> _arsipWarn = new(StringComparer.OrdinalIgnoreCase);

    private void WarnArsip(string key, string pesan)
    {
        if (_arsipWarn.TryGetValue(key, out var lama) && lama == pesan) return;
        _arsipWarn[key] = pesan;
        _logger.LogWarning("{Pesan}", pesan);
    }

    // ==================== bantuan ====================

    // MediaMTX mati: saat menyala lagi path dari yml kembali ke source yml (= sub). Kamera MAIN pasti
    // menunggu sinkron; kamera SUB akan sesuai sendiri -> status tidak diketahui (tanpa penanda).
    private static string? StatusSaatMtxMati(string quality) =>
        quality == CctvRecordQuality.Main ? CctvQualitySyncStatus.Menunggu : null;

    private void SetStatus(string mtxPath, string? status)
    {
        if (status is null) _status.TryRemove(mtxPath, out _);
        else _status[mtxPath] = status;
    }

    // Satu peringatan saja (tidak berulang) -- tanpa isi kunci maupun kode.
    private void WarnKeyOnce(string? pathGagalDibuka)
    {
        if (_keyWarned) return;
        _keyWarned = true;
        var masalah = CctvSecretProtector.KeyProblem(_options.CameraSecretKey);
        if (masalah is not null)
            _logger.LogWarning("Cctv:CameraSecretKey {Masalah} — kamera yang punya kode TIDAK disentuh di MediaMTX (status \"kunci enkripsi belum diisi/salah\").", masalah);
        else
            _logger.LogWarning("Kode kamera {Path} tidak bisa dibuka dengan Cctv:CameraSecretKey (kunci salah atau data rusak) — kamera itu TIDAK disentuh di MediaMTX.", pathGagalDibuka);
    }

    private void TandaiMati()
    {
        if (_mtxDown) return;
        _mtxDown = true;
        _logger.LogWarning("MediaMTX API tidak terjangkau — sinkron path / kualitas rekaman ditunda sampai tersambung kembali.");
    }

    private void TandaiHidup()
    {
        if (!_mtxDown) return;
        _mtxDown = false;
        _logger.LogInformation("MediaMTX API tersambung kembali — sinkron path / kualitas rekaman dilanjutkan.");
    }
}

// Prompt 97: tiap Cctv:QualitySyncSeconds (default 30) cocokkan path semua kamera hidup di cctv.cameras.
// Prompt 101: sinkron path penuh (CctvQualitySync.RunTickAsync). Path MediaMTX yang tidak terdaftar di
// cctv.cameras tidak pernah disentuh. Cctv:PathSyncEnabled = false -> service ini tidak berjalan.
public class CctvQualitySyncHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly CctvQualitySync _sync;
    private readonly CctvOptions _options;
    private readonly ILogger<CctvQualitySyncHostedService> _logger;
    private bool _dbErrorLogged;

    public CctvQualitySyncHostedService(IServiceScopeFactory scopes, CctvQualitySync sync,
        IOptions<CctvOptions> options, ILogger<CctvQualitySyncHostedService> logger)
    {
        _scopes = scopes;
        _sync = sync;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.PathSyncEnabled)
        {
            _logger.LogInformation("Cctv:PathSyncEnabled = false — API ini tidak mengubah konfigurasi path MediaMTX.");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(5, _options.QualitySyncSeconds));

        // Beri waktu API selesai start.
        try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Mis. database tidak terjangkau -- satu peringatan sampai pulih.
                if (!_dbErrorLogged)
                {
                    _dbErrorLogged = true;
                    _logger.LogWarning("Sinkron path kamera gagal membaca daftar kamera ({Jenis}: {Pesan}).",
                        ex.GetType().Name, ex.Message);
                }
            }

            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var targets = await scope.ServiceProvider.GetRequiredService<CctvCameraService>().GetSyncTargetsAsync(ct);
        var mtx = scope.ServiceProvider.GetRequiredService<CctvMediaMtxClient>();
        var store = scope.ServiceProvider.GetRequiredService<CctvStorageService>();   // Prompt 103: arsip

        if (_dbErrorLogged)
        {
            _dbErrorLogged = false;
            _logger.LogInformation("Sinkron path kamera: daftar kamera terbaca kembali.");
        }

        await _sync.RunTickAsync(mtx, targets, store, ct);
    }
}
