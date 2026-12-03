using System.Net.Http.Json;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.Client.Services;

// Prompt 91-94: module CCTV (api/cctv/...). Login biasa (JWT) + module CCTV.
public class CctvApiService
{
    private readonly HttpClient _http;

    public CctvApiService(HttpClient http)
    {
        _http = http;
    }

    // Base URL API (dipakai pemutar video: URL stream dibangun di klien dari base ini).
    public string ApiBaseUrl => _http.BaseAddress?.ToString().TrimEnd('/') ?? string.Empty;

    // ==================== kamera (Prompt 91) ====================

    public async Task<CctvCameraListResponse> GetCamerasAsync(bool onlyVisible = false, string? area = null)
    {
        var url = $"api/cctv/cameras?onlyVisible={onlyVisible.ToString().ToLowerInvariant()}";
        if (!string.IsNullOrWhiteSpace(area)) url += $"&area={Uri.EscapeDataString(area)}";

        var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode) return new();
        return await response.Content.ReadFromJsonAsync<CctvCameraListResponse>() ?? new();
    }

    public async Task<CctvCameraDetailDto?> GetCameraAsync(int id)
    {
        var response = await _http.GetAsync($"api/cctv/cameras/{id}");
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<CctvCameraDetailDto>();
    }

    public async Task<List<CctvLookupItemDto>> GetLookupAsync()
    {
        var response = await _http.GetAsync("api/cctv/cameras/lookup");
        if (!response.IsSuccessStatusCode) return new();
        return await response.Content.ReadFromJsonAsync<List<CctvLookupItemDto>>() ?? new();
    }

    public Task<(bool Success, string Error, int Id)> CreateCameraAsync(CctvCameraSaveRequest request) =>
        Kirim(_http.PostAsJsonAsync("api/cctv/cameras", request));

    public Task<(bool Success, string Error, int Id)> UpdateCameraAsync(int id, CctvCameraSaveRequest request) =>
        Kirim(_http.PutAsJsonAsync($"api/cctv/cameras/{id}", request));

    public Task<(bool Success, string Error, int Id)> DeleteCameraAsync(int id) =>
        Kirim(_http.DeleteAsync($"api/cctv/cameras/{id}"));

    public Task<(bool Success, string Error, int Id)> SetLinksAsync(int id, CctvCameraLinksRequest request) =>
        Kirim(_http.PutAsJsonAsync($"api/cctv/cameras/{id}/links", request));

    // Prompt 102: simpan "Atur 5 arah". fisheyeJson null = kembalikan ke bawaan.
    public Task<(bool Success, string Error, int Id)> SetFisheyeAsync(int id, string? fisheyeJson) =>
        Kirim(_http.PutAsJsonAsync($"api/cctv/cameras/{id}/fisheye", new CctvFisheyeSaveRequest { FisheyeJson = fisheyeJson }));

    // Prompt 101: impor user/kode/IP dari server rekaman (module CCTV_KODE). Ringkasan tanpa user/kode.
    public async Task<(bool Success, string Error, CctvImportResultDto? Result)> ImportSourceAsync()
    {
        try
        {
            var response = await _http.PostAsync("api/cctv/cameras/import-source", null);
            if (!response.IsSuccessStatusCode)
                return (false, await PesanGagal(response), null);
            return (true, string.Empty, await response.Content.ReadFromJsonAsync<CctvImportResultDto>());
        }
        catch (HttpRequestException ex)
        {
            return (false, ex.Message, null);
        }
    }

    public async Task<(bool Success, string Error, CctvSyncResultDto? Result)> SyncAsync()
    {
        try
        {
            var response = await _http.PostAsync("api/cctv/cameras/sync", null);
            if (!response.IsSuccessStatusCode)
                return (false, await PesanGagal(response), null);
            return (true, string.Empty, await response.Content.ReadFromJsonAsync<CctvSyncResultDto>());
        }
        catch (HttpRequestException ex)
        {
            return (false, ex.Message, null);
        }
    }

    // Prompt 94: null = gagal (bukan "tidak ada kamera").
    public async Task<CctvForEventResponse?> GetForEventAsync(int? resourceId, int? divisionId)
    {
        var q = new List<string>();
        if (resourceId.HasValue) q.Add($"resourceId={resourceId.Value}");
        if (divisionId.HasValue) q.Add($"divisionId={divisionId.Value}");
        try
        {
            var response = await _http.GetAsync("api/cctv/cameras/for-event" + (q.Count > 0 ? "?" + string.Join("&", q) : ""));
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<CctvForEventResponse>();
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    // ==================== stream (Prompt 92) ====================

    public async Task<CctvStreamTokenDto?> GetStreamTokenAsync(int cameraId, bool live = false)
    {
        try
        {
            var response = await _http.GetAsync($"api/cctv/cameras/{cameraId}/stream-token{(live ? "?live=true" : "")}");
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<CctvStreamTokenDto>();
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    // URL playlist live lewat proxy API (TANPA token -- cctvPlayer.js menambahkan ?t= ke tiap request).
    public string HlsUrl(string path) => $"{ApiBaseUrl}/api/cctv/hls/{Uri.EscapeDataString(path)}/index.m3u8";

    // Endpoint WebRTC (WHEP) MediaMTX :8889 untuk live view.
    // 2026-11-25: sinyal WHEP lewat proxy API (api/cctv/whep/{path}, token ?t= ditambahkan
    // cctvPlayer.js) untuk SEMUA alamat Client, termasuk https://app.terakarsa.id -- halaman https
    // tidak boleh memanggil http://host:8889 langsung. Media tetap langsung browser <-> MediaMTX,
    // jadi tersambung di LAN/Tailscale; dari internet gagal -> cctvPlayer.js pindah ke HLS proxy.
    // baseOverride: CctvStreamTokenDto.WebRtcBaseUrl dari konfigurasi API (dev: MediaMTX langsung).
    public string? WebRtcUrl(string path, string? baseOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(baseOverride))
            return $"{baseOverride.TrimEnd('/')}/{Uri.EscapeDataString(path)}/whep";

        return $"{ApiBaseUrl}/api/cctv/whep/{Uri.EscapeDataString(path)}";
    }

    // ==================== playback (Prompt 93) ====================

    // null = server rekaman tidak terjangkau / gagal.
    public async Task<List<CctvRecordingSpanDto>?> GetRecordingsAsync(string path, string token, DateOnly date)
    {
        try
        {
            var response = await _http.GetAsync(
                $"api/cctv/playback/{Uri.EscapeDataString(path)}/list?date={date:yyyy-MM-dd}&t={Uri.EscapeDataString(token)}");
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<List<CctvRecordingSpanDto>>() ?? new();
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public async Task<CctvRecordingRangeDto?> GetRecordingRangeAsync(string path, string token)
    {
        try
        {
            var response = await _http.GetAsync(
                $"api/cctv/playback/{Uri.EscapeDataString(path)}/range?t={Uri.EscapeDataString(token)}");
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<CctvRecordingRangeDto>();
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    // URL <video src> (fMP4) / unduhan (MP4) lewat proxy API. start dikirim ISO8601 +07:00.
    public string PlaybackUrl(string path, string token, DateTimeOffset start, int durationSec, bool download = false) =>
        $"{ApiBaseUrl}/api/cctv/playback/{Uri.EscapeDataString(path)}/{(download ? "download" : "get")}" +
        $"?start={Uri.EscapeDataString(CctvWaktu.Iso(start))}&duration={durationSec}&t={Uri.EscapeDataString(token)}";

    // ==================== catatan kejadian (Playback) ====================

    // null = gagal memuat (bukan "tidak ada catatan").
    public async Task<List<CctvNoteDto>?> GetNotesAsync(DateOnly date, int? cameraId = null)
    {
        try
        {
            var url = $"api/cctv/notes?date={date:yyyy-MM-dd}" + (cameraId.HasValue ? $"&cameraId={cameraId.Value}" : "");
            var response = await _http.GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<List<CctvNoteDto>>() ?? new();
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public async Task<List<string>> GetNoteTagsAsync()
    {
        try
        {
            var response = await _http.GetAsync("api/cctv/notes/tags");
            if (!response.IsSuccessStatusCode) return new();
            return await response.Content.ReadFromJsonAsync<List<string>>() ?? new();
        }
        catch (HttpRequestException)
        {
            return new();
        }
    }

    public Task<(bool Success, string Error, int Id)> CreateNoteAsync(CctvNoteSaveRequest request) =>
        Kirim(_http.PostAsJsonAsync("api/cctv/notes", request));

    public Task<(bool Success, string Error, int Id)> UpdateNoteAsync(int id, CctvNoteSaveRequest request) =>
        Kirim(_http.PutAsJsonAsync($"api/cctv/notes/{id}", request));

    public Task<(bool Success, string Error, int Id)> DeleteNoteAsync(int id) =>
        Kirim(_http.DeleteAsync($"api/cctv/notes/{id}"));

    // ==================== lokasi rekaman (Prompt 103, module CCTV_KODE) ====================

    // null = gagal / tanpa hak.
    public async Task<CctvStorageOverviewResponse?> GetStorageOverviewAsync()
    {
        try
        {
            var response = await _http.GetAsync("api/cctv/storages");
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<CctvStorageOverviewResponse>();
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public async Task<List<CctvStorageOptionDto>> GetStorageOptionsAsync()
    {
        try
        {
            var response = await _http.GetAsync("api/cctv/storages/options");
            if (!response.IsSuccessStatusCode) return new();
            return await response.Content.ReadFromJsonAsync<List<CctvStorageOptionDto>>() ?? new();
        }
        catch (HttpRequestException)
        {
            return new();
        }
    }

    // Banner CCTV Live (module CCTV). Gagal = tanpa banner.
    public async Task<List<CctvStorageAlertDto>> GetStorageAlertsAsync()
    {
        try
        {
            var response = await _http.GetAsync("api/cctv/storages/alerts");
            if (!response.IsSuccessStatusCode) return new();
            return await response.Content.ReadFromJsonAsync<List<CctvStorageAlertDto>>() ?? new();
        }
        catch (HttpRequestException)
        {
            return new();
        }
    }

    public Task<(bool Success, string Error, int Id)> AddStorageAsync(CctvStorageSaveRequest request) =>
        Kirim(_http.PostAsJsonAsync("api/cctv/storages", request));

    public Task<(bool Success, string Error, int Id)> UpdateStorageAsync(int id, CctvStorageSaveRequest request) =>
        Kirim(_http.PutAsJsonAsync($"api/cctv/storages/{id}", request));

    public Task<(bool Success, string Error, int Id)> DeleteStorageAsync(int id) =>
        Kirim(_http.DeleteAsync($"api/cctv/storages/{id}"));

    // Pindahkan lokasi rekaman banyak kamera sekaligus. storageId 0 = bawaan server.
    public async Task<(bool Success, string Error, int Changed)> MoveCamerasStorageAsync(List<int> cameraIds, int storageId)
    {
        try
        {
            var response = await _http.PutAsJsonAsync("api/cctv/cameras/storage",
                new CctvCameraStorageMoveRequest { CameraIds = cameraIds, StorageId = storageId });
            if (!response.IsSuccessStatusCode) return (false, await PesanGagal(response), 0);
            var hasil = await response.Content.ReadFromJsonAsync<CctvCameraStorageMoveResultDto>();
            return (true, string.Empty, hasil?.Changed ?? 0);
        }
        catch (HttpRequestException ex)
        {
            return (false, ex.Message, 0);
        }
    }

    // Prompt 103 Tambahan A: atur masa simpan banyak kamera sekaligus. retentionDays 0 = bawaan server.
    public async Task<(bool Success, string Error, int Changed)> SetCamerasRetentionAsync(List<int> cameraIds, int retentionDays)
    {
        try
        {
            var response = await _http.PutAsJsonAsync("api/cctv/cameras/retention",
                new CctvCameraRetentionRequest { CameraIds = cameraIds, RetentionDays = retentionDays });
            if (!response.IsSuccessStatusCode) return (false, await PesanGagal(response), 0);
            var hasil = await response.Content.ReadFromJsonAsync<CctvCameraStorageMoveResultDto>();
            return (true, string.Empty, hasil?.Changed ?? 0);
        }
        catch (HttpRequestException ex)
        {
            return (false, ex.Message, 0);
        }
    }

    // ==================== TV CCTV (Prompt 98) ====================

    // null = gagal (bukan "tidak ada TV").
    public async Task<List<CctvTvDto>?> GetTvListAsync()
    {
        try
        {
            var response = await _http.GetAsync("api/cctv/tv-admin");
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<List<CctvTvDto>>();
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public async Task<CctvTvDetailDto?> GetTvAsync(int id)
    {
        try
        {
            var response = await _http.GetAsync($"api/cctv/tv-admin/{id}");
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<CctvTvDetailDto>();
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public Task<(bool Success, string Error, int Id)> ApproveTvAsync(int id, string name) =>
        Kirim(_http.PostAsJsonAsync($"api/cctv/tv-admin/{id}/approve", new CctvTvApproveRequest { Name = name }));

    public Task<(bool Success, string Error, int Id)> RejectTvAsync(int id) =>
        Kirim(_http.PostAsync($"api/cctv/tv-admin/{id}/reject", null));

    public Task<(bool Success, string Error, int Id)> RevokeTvAsync(int id) =>
        Kirim(_http.PostAsync($"api/cctv/tv-admin/{id}/revoke", null));

    public Task<(bool Success, string Error, int Id)> UpdateTvAsync(int id, CctvTvSaveRequest request) =>
        Kirim(_http.PutAsJsonAsync($"api/cctv/tv-admin/{id}", request));

    public Task<(bool Success, string Error, int Id)> DeleteTvAsync(int id) =>
        Kirim(_http.DeleteAsync($"api/cctv/tv-admin/{id}"));

    // ==================== bantuan ====================

    private static async Task<(bool Success, string Error, int Id)> Kirim(Task<HttpResponseMessage> task)
    {
        try
        {
            var response = await task;
            if (!response.IsSuccessStatusCode) return (false, await PesanGagal(response), 0);
            var text = await response.Content.ReadAsStringAsync();
            return (true, string.Empty, int.TryParse(text, out var id) ? id : 0);
        }
        catch (HttpRequestException ex)
        {
            return (false, ex.Message, 0);
        }
    }

    private static async Task<string> PesanGagal(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        // Prompt 101: 403 dengan pesan (mis. user/kode RTSP tanpa module CCTV_KODE) -> tampilkan pesannya.
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            return string.IsNullOrWhiteSpace(text) ? "Anda tidak punya akses module CCTV." : text.Trim('"');
        if (string.IsNullOrWhiteSpace(text)) return $"Gagal ({(int)response.StatusCode}).";
        return text.Trim('"');
    }
}
