using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerakarsaApp.API.Authorization;
using TerakarsaApp.API.Services;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Controllers;

// Prompt 91: master kamera CCTV. Hanya user dengan module CCTV.
// Status kamera dibaca dari MediaMTX di sisi server; alamat MediaMTX tidak pernah
// dikirim ke klien.
[ApiController]
[Route("api/cctv/cameras")]
[Authorize]
[RequireModule("CCTV")]
public class CctvCameraController : ControllerBase
{
    private readonly CctvCameraService _cameraService;
    private readonly CctvStreamTokenService _tokens;
    private readonly CctvOptions _options;

    public CctvCameraController(CctvCameraService cameraService, CctvStreamTokenService tokens,
        Microsoft.Extensions.Options.IOptions<CctvOptions> options)
    {
        _cameraService = cameraService;
        _tokens = tokens;
        _options = options.Value;
    }

    private int CurrentUserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<IActionResult> GetList([FromQuery] bool onlyVisible = false, [FromQuery] string? area = null,
        CancellationToken ct = default)
        => Ok(await _cameraService.GetListAsync(onlyVisible, area, ct));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct)
    {
        var detail = await _cameraService.GetByIdAsync(id, ct);
        if (detail is null) return NotFound();
        detail.DefaultRetentionHours = await _cameraService.DefaultRetentionHoursAsync(ct);   // Tambahan A
        detail.VideoCodec = await _cameraService.GetVideoCodecAsync(detail.MtxPath, ct);          // Prompt 105
        return Ok(detail);
    }

    // Prompt 92: token stream pendek untuk satu kamera hidup (dipakai rute proxy ?t=).
    // live=true (grid Live): path ubahan H264 "<path>_h264" dipakai kalau transcode hidup & siap (Prompt 105).
    // Tanpa live (playback/rekaman): selalu path kamera.
    [HttpGet("{id:int}/stream-token")]
    public async Task<IActionResult> StreamToken(int id, [FromQuery] bool live = false, CancellationToken ct = default)
    {
        var cam = await _cameraService.GetPathAsync(id, ct);
        if (cam is null) return NotFound("Kamera tidak ditemukan.");

        var path = live ? await _cameraService.GetLivePathAsync(cam.Value.MtxPath, cam.Value.TranscodeH264, ct) : cam.Value.MtxPath;
        var (token, expiresAt) = _tokens.Create(path, CurrentUserId);
        return Ok(new CctvStreamTokenDto
        {
            CameraId = id,
            Path = path,
            Name = cam.Value.Name,
            Token = token,
            ExpiresAt = expiresAt,
            WebRtcBaseUrl = string.IsNullOrWhiteSpace(_options.PublicWebRtcBaseUrl)
                ? null
                : _options.PublicWebRtcBaseUrl.TrimEnd('/')
        });
    }

    // Prompt 94: kamera untuk transaksi -- dari resource dulu, kalau tidak ada dari divisi.
    [HttpGet("for-event")]
    public async Task<IActionResult> ForEvent([FromQuery] int? resourceId, [FromQuery] int? divisionId, CancellationToken ct)
        => Ok(await _cameraService.GetForEventAsync(resourceId, divisionId, ct));

    [HttpGet("lookup")]
    public async Task<IActionResult> Lookup(CancellationToken ct) => Ok(await _cameraService.GetLookupAsync(ct));

    // Prompt 101: user / kode RTSP hanya boleh dikirim pemilik module CCTV_KODE -> selain itu 403
    // (ditegakkan di API, bukan hanya disembunyikan di UI).
    public const string KodeModule = "CCTV_KODE";
    private const string TanpaHakKode = "Hanya pemilik module \"CCTV — kode kamera\" yang boleh mengisi user / kode RTSP.";

    private bool BolehIsiKode => User.HasClaim("module", KodeModule);

    // Prompt 103: lokasi rekaman juga hanya owner (module CCTV_KODE, keputusan owner 1 Des 2026).
    private const string TanpaHakLokasi = "Hanya pemilik module \"CCTV — kode kamera\" yang boleh mengubah lokasi rekaman.";
    private const string TanpaHakMasaSimpan = "Hanya pemilik module \"CCTV — kode kamera\" yang boleh mengubah masa simpan rekaman.";
    private const string MasaSimpanTidakValid = "Masa simpan harus 1 sampai 365 hari (kosong = bawaan server).";

    // Tambahan A: null = tidak diubah, 0 = bawaan server, 1-365 = hari.
    private static bool MasaSimpanValid(int? hari) => hari is null || hari == 0 || hari is >= CctvRetention.MinDays and <= CctvRetention.MaxDays;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CctvCameraSaveRequest request)
    {
        if (request.HasCredential && !BolehIsiKode) return StatusCode(StatusCodes.Status403Forbidden, TanpaHakKode);
        if (request.StorageId.HasValue && !BolehIsiKode) return StatusCode(StatusCodes.Status403Forbidden, TanpaHakLokasi);
        if (request.RetentionDays.HasValue && !BolehIsiKode) return StatusCode(StatusCodes.Status403Forbidden, TanpaHakMasaSimpan);
        if (!MasaSimpanValid(request.RetentionDays)) return BadRequest(MasaSimpanTidakValid);
        return await Hasil(_cameraService.CreateAsync(request, CurrentUserId));
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] CctvCameraSaveRequest request)
    {
        if (request.HasCredential && !BolehIsiKode) return StatusCode(StatusCodes.Status403Forbidden, TanpaHakKode);
        if (request.StorageId.HasValue && !BolehIsiKode) return StatusCode(StatusCodes.Status403Forbidden, TanpaHakLokasi);
        if (request.RetentionDays.HasValue && !BolehIsiKode) return StatusCode(StatusCodes.Status403Forbidden, TanpaHakMasaSimpan);
        if (!MasaSimpanValid(request.RetentionDays)) return BadRequest(MasaSimpanTidakValid);
        return await Hasil(_cameraService.UpdateAsync(id, request, CurrentUserId));
    }

    // Prompt 101: impor user/kode/IP/port/channel dari konfigurasi MediaMTX yang sedang jalan untuk kamera
    // yang belum punya kode. Butuh module CCTV (controller) DAN CCTV_KODE. Ringkasan tanpa user / kode.
    [HttpPost("import-source")]
    [RequireModule(KodeModule)]
    public async Task<IActionResult> ImportSource(CancellationToken ct)
    {
        var (success, error, result) = await _cameraService.ImportSourcesAsync(CurrentUserId, ct);
        if (!success) return BadRequest(error);
        return Ok(result);
    }

    // Prompt 103 Tambahan A: atur masa simpan banyak kamera sekaligus. Butuh CCTV DAN CCTV_KODE.
    [HttpPut("retention")]
    [RequireModule(KodeModule)]
    public async Task<IActionResult> SetRetention([FromBody] CctvCameraRetentionRequest request)
    {
        if (!MasaSimpanValid(request.RetentionDays)) return BadRequest(MasaSimpanTidakValid);
        var (success, error, changed) = await _cameraService.SetRetentionAsync(request, CurrentUserId);
        if (!success) return BadRequest(error);
        return Ok(new CctvCameraStorageMoveResultDto { Changed = changed });
    }

    // Prompt 103: pindahkan lokasi rekaman banyak kamera sekaligus. Butuh CCTV (controller) DAN CCTV_KODE.
    [HttpPut("storage")]
    [RequireModule(KodeModule)]
    public async Task<IActionResult> SetStorage([FromBody] CctvCameraStorageMoveRequest request)
    {
        var (success, error, changed) = await _cameraService.SetStorageAsync(request, CurrentUserId);
        if (!success) return BadRequest(error);
        return Ok(new CctvCameraStorageMoveResultDto { Changed = changed });
    }

    [HttpDelete("{id:int}")]
    public Task<IActionResult> Delete(int id)
        => Hasil(_cameraService.DeleteAsync(id, CurrentUserId));

    // Prompt 102: arah 5 potongan kamera fisheye ("Atur 5 arah"). Hak akses = hak edit kamera (module CCTV).
    // Config null = kembalikan ke bawaan. Isi tidak valid -> 400 dengan pesan Indonesia.
    [HttpPut("{id:int}/fisheye")]
    public Task<IActionResult> SetFisheye(int id, [FromBody] CctvFisheyeSaveRequest? request)
        => Hasil(_cameraService.SetFisheyeAsync(id, request?.FisheyeJson, CurrentUserId));

    [HttpPut("{id:int}/links")]
    public Task<IActionResult> SetLinks(int id, [FromBody] CctvCameraLinksRequest request)
        => Hasil(_cameraService.SetLinksAsync(id, request, CurrentUserId));

    // Ambil path dari MediaMTX -> tambah kamera yang belum ada.
    [HttpPost("sync")]
    public async Task<IActionResult> Sync(CancellationToken ct)
    {
        var hasil = await _cameraService.SyncAsync(CurrentUserId, ct);
        if (!hasil.Reachable)
            return BadRequest("Server rekaman tidak terjangkau — tidak ada kamera yang diambil.");
        return Ok(hasil);
    }

    private static async Task<IActionResult> Hasil(Task<(bool Success, string Error, int Id)> task)
    {
        var (success, error, id) = await task;
        if (!success) return new BadRequestObjectResult(error);
        return new OkObjectResult(id);
    }
}
