using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerakarsaApp.API.Authorization;
using TerakarsaApp.API.Services;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Controllers;

// Prompt 103: lokasi rekaman (halaman "Lokasi rekaman"). Owner saja: module CCTV + CCTV_KODE
// (keputusan owner 1 Des 2026, tanpa module baru). Kecuali "alerts" -- teks peringatan untuk banner
// CCTV Live, cukup module CCTV. Nama path arsip MediaMTX tidak pernah ada di response.
[ApiController]
[Route("api/cctv/storages")]
[Authorize]
[RequireModule("CCTV")]
public class CctvStorageController : ControllerBase
{
    private readonly CctvStorageService _storage;

    public CctvStorageController(CctvStorageService storage)
    {
        _storage = storage;
    }

    private int CurrentUserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    [RequireModule(CctvCameraController.KodeModule)]
    public async Task<IActionResult> Overview(CancellationToken ct) => Ok(await _storage.GetOverviewAsync(ct));

    // Pilihan dropdown "Lokasi rekaman" di Master Kamera.
    [HttpGet("options")]
    [RequireModule(CctvCameraController.KodeModule)]
    public async Task<IActionResult> Options(CancellationToken ct) => Ok(await _storage.GetOptionsAsync(ct));

    // Banner CCTV Live: lokasi tidak terjangkau / sisa ruang < 10% / disk perlu dicek / bermasalah.
    [HttpGet("alerts")]
    public async Task<IActionResult> Alerts(CancellationToken ct) => Ok(await _storage.GetAlertsAsync(ct));

    [HttpPost]
    [RequireModule(CctvCameraController.KodeModule)]
    public Task<IActionResult> Add([FromBody] CctvStorageSaveRequest request) =>
        Hasil(_storage.AddAsync(request, CurrentUserId));

    [HttpPut("{id:int}")]
    [RequireModule(CctvCameraController.KodeModule)]
    public Task<IActionResult> Update(int id, [FromBody] CctvStorageSaveRequest request) =>
        Hasil(_storage.UpdateAsync(id, request, CurrentUserId));

    [HttpDelete("{id:int}")]
    [RequireModule(CctvCameraController.KodeModule)]
    public Task<IActionResult> Delete(int id) => Hasil(_storage.DeleteAsync(id, CurrentUserId));

    private static async Task<IActionResult> Hasil(Task<(bool Success, string Error, int Id)> task)
    {
        var (success, error, id) = await task;
        if (!success) return new BadRequestObjectResult(error);
        return new OkObjectResult(id);
    }
}
