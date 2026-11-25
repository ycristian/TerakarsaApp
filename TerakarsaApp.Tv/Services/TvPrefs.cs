namespace TerakarsaApp.Tv.Services;

// Prompt 99: pengaturan app TV (Preferences). Pola sama dengan TerakarsaApp.Mobile AppPrefs, tapi
// berdiri sendiri: default alamat lokal TV = http://192.168.8.233 (Mobile: kosong), dan tidak ada
// bagian login/stasiun. Rahasia perangkat TIDAK di sini -- lihat TvIdentity (SecureStorage).
public static class TvPrefs
{
    public const string ModeAuto = "Auto";
    public const string ModeLocal = "Local";
    public const string ModePublic = "Public";

    // Alamat WEB (yang dibuka WebView), bukan alamat API.
    public const string DefaultLocalBaseUrl = "http://192.168.8.233";
    public const string DefaultPublicBaseUrl = "https://app.terakarsa.id";

    public static string LocalBaseUrl
    {
        get => Preferences.Get(nameof(LocalBaseUrl), DefaultLocalBaseUrl);
        set => Preferences.Set(nameof(LocalBaseUrl), Rapikan(value, DefaultLocalBaseUrl));
    }

    public static string PublicBaseUrl
    {
        get => Preferences.Get(nameof(PublicBaseUrl), DefaultPublicBaseUrl);
        set => Preferences.Set(nameof(PublicBaseUrl), Rapikan(value, DefaultPublicBaseUrl));
    }

    // Auto | Local | Public
    public static string UrlMode
    {
        get => Preferences.Get(nameof(UrlMode), ModeAuto);
        set => Preferences.Set(nameof(UrlMode), value is ModeLocal or ModePublic ? value : ModeAuto);
    }

    // Fingerprint SHA-256 sertifikat server lokal (self-signed), hex tanpa pemisah. Hanya untuk host
    // alamat lokal -- alamat publik tetap validasi normal. Default http:// tidak membutuhkannya.
    public static string LocalCertSha256
    {
        get => Preferences.Get(nameof(LocalCertSha256), string.Empty);
        set => Preferences.Set(nameof(LocalCertSha256), Normalisasi(value));
    }

    public static string Normalisasi(string? sidikJari) =>
        new string((sidikJari ?? string.Empty)
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());

    private static string Rapikan(string? url, string bawaan)
    {
        var s = (url ?? string.Empty).Trim().TrimEnd('/');
        return string.IsNullOrEmpty(s) ? bawaan : s;
    }

    // Alamat web yang sah: http/https absolut tanpa path lain.
    public static bool AlamatValid(string? url) =>
        Uri.TryCreate((url ?? string.Empty).Trim(), UriKind.Absolute, out var u)
        && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
        && !string.IsNullOrEmpty(u.Host);
}
