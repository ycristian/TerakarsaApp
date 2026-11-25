using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerakarsaApp.API.Authorization;
using TerakarsaApp.API.Services;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Controllers;

// Prompt 98: halaman admin TV CCTV (/cctv/tv). Hanya user ber-module CCTV (sama dengan halaman
// CCTV lain) -- tidak ada module/permission baru. Aturan status ditegakkan di cctv.SIS_Tv_Manage.
[ApiController]
[Route("api/cctv/tv-admin")]
[Authorize]
[RequireModule("CCTV")]
public class CctvTvController : ControllerBase
{
    private readonly CctvTvService _tv;

    public CctvTvController(CctvTvService tv)
    {
        _tv = tv;
    }

    private int CurrentUserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // Pending dulu, lalu yang diterima, lalu ditolak/dicabut. IsOnline dihitung di server.
    [HttpGet]
    public async Task<IActionResult> GetList(CancellationToken ct) => Ok(await _tv.GetListAsync(ct));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct)
    {
        var d = await _tv.GetByIdAsync(id, ct);
        if (d is null) return NotFound("TV tidak ditemukan.");
        return Ok(d);
    }

    [HttpPost("{id:int}/approve")]
    public Task<IActionResult> Approve(int id, [FromBody] CctvTvApproveRequest request)
        => Hasil(_tv.ApproveAsync(id, request?.Name, CurrentUserId));

    [HttpPost("{id:int}/reject")]
    public Task<IActionResult> Reject(int id) => Hasil(_tv.RejectAsync(id, CurrentUserId));

    [HttpPost("{id:int}/revoke")]
    public Task<IActionResult> Revoke(int id) => Hasil(_tv.RevokeAsync(id, CurrentUserId));

    [HttpPut("{id:int}")]
    public Task<IActionResult> Update(int id, [FromBody] CctvTvSaveRequest request)
        => Hasil(_tv.UpdateAsync(id, request, CurrentUserId));

    [HttpDelete("{id:int}")]
    public Task<IActionResult> Delete(int id) => Hasil(_tv.DeleteAsync(id, CurrentUserId));

    private static async Task<IActionResult> Hasil(Task<(bool Success, string Error, int Id)> task)
    {
        var (success, error, id) = await task;
        if (!success) return new BadRequestObjectResult(error);
        return new OkObjectResult(id);
    }
}
