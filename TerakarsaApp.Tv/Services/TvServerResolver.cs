using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TerakarsaApp.Tv.Services;

public class HealthDto
{
    public string? Status { get; set; }
    public string? Server { get; set; }
}

// Prompt 99: alamat server yang dipakai TV. SALINAN MINIMAL dari TerakarsaApp.Mobile
// Services/ServerResolver.cs (tidak di-link: file itu memakai AppPrefs Mobile yang membawa bagian
// login/stasiun dan default alamat lokal yang berbeda). Bedanya: TvPrefs, kunci antar-panggilan,
// dan IsAllowedUrl (WebView hanya boleh membuka alamat lokal/publik).
//
// Mode Auto: GET {api(lokal)}/api/health timeout 1,5 detik. Jalan -> lokal; gagal -> publik.
public class TvServerResolver
{
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan UjiManualTimeout = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _kunci = new(1, 1);

    public event Action? Changed;

    // Alamat web yang sedang dipakai (tanpa garis miring di akhir).
    public string ActiveBaseUrl { get; private set; } = TvPrefs.PublicBaseUrl;

    public bool IsLocal { get; private set; }

    public string Label => IsLocal ? "Lokal" : "Internet";

    public async Task<bool> RefreshAsync()
    {
        await _kunci.WaitAsync();
        try
        {
            var sebelum = ActiveBaseUrl;
            var sebelumLokal = IsLocal;

            var mode = TvPrefs.UrlMode;
            var lokal = TvPrefs.LocalBaseUrl;
            var publik = TvPrefs.PublicBaseUrl;

            if (mode == TvPrefs.ModeLocal)
            {
                ActiveBaseUrl = lokal;
                IsLocal = true;
            }
            else if (mode == TvPrefs.ModePublic)
            {
                ActiveBaseUrl = publik;
                IsLocal = false;
            }
            else
            {
                var (hidup, _) = await UjiAsync(lokal);
                ActiveBaseUrl = hidup ? lokal : publik;
                IsLocal = hidup;
            }

            var berubah = sebelum != ActiveBaseUrl || sebelumLokal != IsLocal;
            if (berubah) Changed?.Invoke();
            return berubah;
        }
        finally
        {
            _kunci.Release();
        }
    }

    public static async Task<(bool Ok, string Pesan)> UjiAsync(string webBaseUrl, TimeSpan? timeout = null)
    {
        if (!TvPrefs.AlamatValid(webBaseUrl)) return (false, "Alamat belum benar.");

        var batas = timeout ?? HealthTimeout;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            using var http = BuatHttpClient(webBaseUrl);
            http.Timeout = batas;

            var hasil = await http.GetFromJsonAsync<HealthDto>("api/health");
            return hasil?.Status == "ok"
                ? (true, $"OK — {hasil.Server} ({stopwatch.Elapsed.TotalSeconds:0.0} detik)")
                : (false, "Server menjawab tapi bukan TMOS.");
        }
        catch (Exception ex)
        {
            if (ex is TaskCanceledException || stopwatch.Elapsed >= batas - TimeSpan.FromMilliseconds(100))
                return (false, $"tidak menjawab dalam {batas.TotalSeconds:0.#} detik");
            return (false, ex.Message);
        }
    }

    // URL boleh dibuka WebView: origin (skema + host + port) sama dengan alamat lokal atau publik.
    public static bool IsAllowedUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        return SamaOrigin(u, TvPrefs.LocalBaseUrl) || SamaOrigin(u, TvPrefs.PublicBaseUrl);
    }

    private static bool SamaOrigin(Uri u, string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var b)
        && string.Equals(u.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(u.Host, b.Host, StringComparison.OrdinalIgnoreCase)
        && u.Port == b.Port;

    // HttpClient untuk API yang diturunkan dari alamat web. Sertifikat self-signed server LOKAL
    // hanya diterima kalau fingerprint-nya cocok dengan TvPrefs.LocalCertSha256 dan host-nya lokal.
    public static HttpClient BuatHttpClient(string webBaseUrl)
    {
        var apiBase = ApiBaseUrlFrom(webBaseUrl);
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
            {
                if (errors == System.Net.Security.SslPolicyErrors.None) return true;
                return cert is not null && CocokSidikJariLokal(cert, apiBase);
            }
        };

        return new HttpClient(handler)
        {
            BaseAddress = new Uri(apiBase),
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public static bool CocokSidikJariLokal(X509Certificate2 cert, string? apiBaseUrl = null)
    {
        var tersimpan = TvPrefs.LocalCertSha256;
        if (string.IsNullOrEmpty(tersimpan)) return false;

        var hostLokal = HostDari(TvPrefs.LocalBaseUrl);
        if (string.IsNullOrEmpty(hostLokal)) return false;

        if (!string.IsNullOrEmpty(apiBaseUrl))
        {
            var hostDiminta = HostDari(apiBaseUrl);
            if (!string.Equals(hostDiminta, hostLokal, StringComparison.OrdinalIgnoreCase)) return false;
        }

        return string.Equals(SidikJari(cert), tersimpan, StringComparison.OrdinalIgnoreCase);
    }

    public static string SidikJari(X509Certificate2 cert) => Convert.ToHexString(SHA256.HashData(cert.RawData));

    public static string SidikJari(byte[] derBytes) => Convert.ToHexString(SHA256.HashData(derBytes));

    public static string? HostDari(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null;

    // SAMA dengan TerakarsaApp.Client/Program.cs ResolveApiBaseUrl (dan Mobile ServerResolver) --
    // kalau yang di sana berubah, ubah juga di sini.
    public static string ApiBaseUrlFrom(string webBaseUrl)
    {
        if (!Uri.TryCreate(webBaseUrl, UriKind.Absolute, out var uri))
            return "https://api.terakarsa.id/";

        if (uri.Host.EndsWith("terakarsa.id", StringComparison.OrdinalIgnoreCase))
            return "https://api.terakarsa.id/";

        var apiPort = uri.Scheme == "https" ? 7130 : 5281;
        return $"{uri.Scheme}://{uri.Host}:{apiPort}/";
    }
}
