using Android.Graphics;
using AColor = Android.Graphics.Color;
using Android.Net.Http;
using Android.Webkit;
using Java.Interop;
using TerakarsaApp.Tv.Services;
using AWebView = Android.Webkit.WebView;

namespace TerakarsaApp.Tv.Platforms.Android;

// Prompt 99: glue WebView Android untuk TV. MAUI WebView hanya wadah; WebViewClient &
// WebChromeClient diganti (pola sama dengan TerakarsaApp.Mobile TerakarsaWebViewGlue):
//   - WebView hanya boleh membuka alamat lokal/publik dari Pengaturan (navigasi lain dibatalkan).
//   - Halaman gagal dimuat -> callback ke halaman native (layar "Tidak bisa terhubung"), halaman
//     error bawaan WebView tidak pernah terlihat.
//   - Renderer mati -> callback (WebView dibuat ulang), app tidak crash.
//   - Sertifikat self-signed server LOKAL hanya diterima bila fingerprint cocok (sama dengan Mobile).
//   - Jembatan JS "TerakarsaTv.getDevice()" untuk identitas perangkat.
public sealed class TvWebViewCallbacks
{
    public required Action<string> PageStarted { get; init; }
    public required Action<string> PageFinished { get; init; }
    public required Action<string> LoadFailed { get; init; }
    public required Action<AWebView> RendererGone { get; init; }
}

public static class TvWebViewGlue
{
    public const string BridgeName = "TerakarsaTv";

    public static void Pasang(AWebView view, TvIdentity identity, TvWebViewCallbacks cb, Func<string?> urlHalaman)
    {
        var s = view.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;                     // localStorage halaman TV
        s.MediaPlaybackRequiresUserGesture = false;     // video live mulai sendiri
        s.SetSupportZoom(false);
        s.BuiltInZoomControls = false;
        s.DisplayZoomControls = false;
        s.CacheMode = CacheModes.Default;
        s.AllowFileAccess = false;
        s.AllowContentAccess = false;
        s.SetGeolocationEnabled(false);

        // Latar hitam: tidak ada kilatan putih saat memuat.
        view.SetBackgroundColor(AColor.Black);

        // Teks tidak bisa diseleksi (tekan lama).
        view.LongClickable = false;
        view.HapticFeedbackEnabled = false;
        view.SetOnLongClickListener(new AbaikanTekanLama());

        view.Focusable = true;
        view.FocusableInTouchMode = true;

        view.SetWebViewClient(new TvWebViewClient(cb));
        view.SetWebChromeClient(new TvWebChromeClient());
        view.AddJavascriptInterface(new TvJsBridge(identity, urlHalaman), BridgeName);
    }

    // Muat URL. tanpaCache = alamat berganti / "Muat ulang": abaikan cache untuk muatan ini saja
    // (dikembalikan ke normal di OnPageFinished).
    public static void Muat(AWebView view, string url, bool tanpaCache)
    {
        view.Settings.CacheMode = tanpaCache ? CacheModes.NoCache : CacheModes.Default;
        view.StopLoading();
        view.LoadUrl(url);
    }

    private sealed class AbaikanTekanLama : Java.Lang.Object, global::Android.Views.View.IOnLongClickListener
    {
        public bool OnLongClick(global::Android.Views.View? v) => true;
    }
}

public class TvWebViewClient : WebViewClient
{
    private readonly TvWebViewCallbacks _cb;

    public TvWebViewClient(TvWebViewCallbacks cb)
    {
        _cb = cb;
    }

    // Navigasi (halaman utama & frame) ke host selain alamat lokal/publik dibatalkan.
    public override bool ShouldOverrideUrlLoading(AWebView? view, IWebResourceRequest? request)
    {
        var url = request?.Url?.ToString();
        return !TvServerResolver.IsAllowedUrl(url);
    }

    public override void OnPageStarted(AWebView? view, string? url, Bitmap? favicon)
    {
        base.OnPageStarted(view, url, favicon);
        _cb.PageStarted(url ?? string.Empty);
    }

    public override void OnPageFinished(AWebView? view, string? url)
    {
        base.OnPageFinished(view, url);
        if (view is not null) view.Settings.CacheMode = CacheModes.Default;
        _cb.PageFinished(url ?? string.Empty);
    }

    // Jaringan putus / server mati / DNS gagal (halaman utama saja; sub-resource diurus halaman web).
    public override void OnReceivedError(AWebView? view, IWebResourceRequest? request, WebResourceError? error)
    {
        base.OnReceivedError(view, request, error);
        if (request is null || !request.IsForMainFrame) return;
        Sembunyikan(view);
        _cb.LoadFailed(error?.Description ?? "gagal");
    }

    // Server menjawab error untuk halaman utama (IIS 5xx, Cloudflare 52x/530, 404 halaman TV belum ter-deploy).
    public override void OnReceivedHttpError(AWebView? view, IWebResourceRequest? request, WebResourceResponse? errorResponse)
    {
        base.OnReceivedHttpError(view, request, errorResponse);
        if (request is null || !request.IsForMainFrame) return;
        var kode = errorResponse?.StatusCode ?? 0;
        if (kode < 400) return;
        Sembunyikan(view);
        _cb.LoadFailed($"HTTP {kode}");
    }

    // Halaman error bawaan WebView tidak boleh terlihat: ganti dengan halaman kosong hitam.
    private static void Sembunyikan(AWebView? view)
    {
        if (view is null) return;
        try
        {
            view.StopLoading();
            view.LoadDataWithBaseURL(null, "<html><body style=\"background:#000\"></body></html>", "text/html", "utf-8", null);
        }
        catch (Exception) { }
    }

    // Renderer mati (kehabisan memori / crash): WAJIB return true supaya proses app tidak ikut mati;
    // WebView ini tidak bisa dipakai lagi -> halaman native membuat yang baru.
    public override bool OnRenderProcessGone(AWebView? view, RenderProcessGoneDetail? detail)
    {
        if (view is not null) _cb.RendererGone(view);
        return true;
    }

    // JANGAN pernah Proceed() tanpa cek fingerprint. Sama dengan TerakarsaApp.Mobile.
    public override void OnReceivedSslError(AWebView? view, SslErrorHandler? handler, SslError? error)
    {
        if (handler is null || error is null)
        {
            handler?.Cancel();
            return;
        }

        if (BolehLanjut(error)) handler.Proceed();
        else handler.Cancel();
    }

    private static bool BolehLanjut(SslError error)
    {
        var hostLokal = TvServerResolver.HostDari(TvPrefs.LocalBaseUrl);
        if (string.IsNullOrEmpty(hostLokal)) return false;

        var hostError = TvServerResolver.HostDari(error.Url);
        if (!string.Equals(hostError, hostLokal, StringComparison.OrdinalIgnoreCase)) return false;

        // SslCertificate.X509Certificate baru ada di API 29+. Di bawahnya sertifikat lokal harus
        // dipasang di trust store perangkat (lihat README Mobile).
        if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return false;

        var cert = error.Certificate?.X509Certificate;
        if (cert is null) return false;

        try
        {
            var der = cert.GetEncoded();
            if (der is null) return false;
            return string.Equals(TvServerResolver.SidikJari(der), TvPrefs.LocalCertSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }
}

public class TvWebChromeClient : WebChromeClient
{
    // Halaman TV tidak butuh kamera / mikrofon / lokasi.
    public override void OnPermissionRequest(PermissionRequest? request) => request?.Deny();

    // Tanpa ini WebView Android menampilkan poster abu-abu + ikon play di setiap <video> sebelum
    // gambar pertama keluar.
    public override Bitmap? DefaultVideoPoster
    {
        get
        {
            var bmp = Bitmap.CreateBitmap(1, 1, Bitmap.Config.Argb8888!);
            bmp?.EraseColor(AColor.Transparent);
            return bmp;
        }
    }
}

// window.TerakarsaTv.getDevice() -> JSON { uid, secret, info }. Hanya menjawab bila halaman yang
// sedang dibuka berasal dari alamat lokal/publik (navigasi lain memang dibatalkan, ini lapis kedua).
// Dipanggil di thread JavaBridge, bukan UI -> URL halaman dibaca dari nilai yang dicatat OnPageStarted.
public class TvJsBridge : Java.Lang.Object
{
    private readonly TvIdentity _identity;
    private readonly Func<string?> _urlHalaman;

    public TvJsBridge(TvIdentity identity, Func<string?> urlHalaman)
    {
        _identity = identity;
        _urlHalaman = urlHalaman;
    }

    [JavascriptInterface]
    [Export("getDevice")]
    public string GetDevice() =>
        TvServerResolver.IsAllowedUrl(_urlHalaman()) ? _identity.ToBridgeJson() : "{}";
}
