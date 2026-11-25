using TerakarsaApp.Tv.Platforms.Android;
using TerakarsaApp.Tv.Services;
using AWebView = Android.Webkit.WebView;

namespace TerakarsaApp.Tv.Pages;

// Prompt 99: satu-satunya layar utama. Lapisan (atas ke bawah):
//   menu Back      -> Kembali ke CCTV / Muat ulang / Pengaturan server / Keluar (D-pad)
//   layar error    -> "Tidak bisa terhubung ke server. Mencoba lagi…" (coba lagi tiap 10 detik)
//   WebView        -> {alamat aktif}/cctv-tv/index.html layar penuh (semua tampilan CCTV ada di web)
//
// Alamat: TvServerResolver (lokal dulu di mode Auto). Dicek ulang saat app dibuka, jaringan
// berubah, app kembali ke depan (App / MauiProgram), dan tiap 5 menit selama memakai alamat
// publik. Pindah alamat = muat ulang tanpa cache.
public class TvPage : ContentPage
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PublicRecheckInterval = TimeSpan.FromMinutes(5);

    private readonly TvServerResolver _resolver;
    private TvIdentity? _identity;

    private readonly ContentView _webHost = new() { BackgroundColor = Colors.Black };
    private WebView? _web;
    private AWebView? _native;
    private volatile string? _urlHalaman;     // dicatat OnPageStarted, dibaca jembatan JS

    private string? _urlTertunda;             // dimuat begitu handler WebView siap
    private bool _tertundaTanpaCache;
    private bool _gagal;                      // muatan saat ini gagal

    private readonly Grid _errorLayer;
    private readonly Label _errorAlamat;
    private readonly Grid _menuLayer;
    private readonly Button _btnKembali;
    private readonly Label _status;

    private IDispatcherTimer? _retryTimer;
    private IDispatcherTimer? _publicTimer;
    private bool _sudahMulai;
    private bool _bukaPengaturan;
    private PengaturanPage? _pengaturan;

    public TvPage(TvServerResolver resolver)
    {
        _resolver = resolver;
        BackgroundColor = Colors.Black;
        NavigationPage.SetHasNavigationBar(this, false);

        // ---------- layar error ----------
        _errorAlamat = Gaya.Keterangan(string.Empty, 20);
        _errorAlamat.HorizontalTextAlignment = TextAlignment.Center;
        _errorLayer = new Grid
        {
            BackgroundColor = Gaya.Latar,
            IsVisible = false,
            Children =
            {
                new VerticalStackLayout
                {
                    Spacing = 24,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center,
                    Children =
                    {
                        new Label
                        {
                            Text = "TERAKARSA · CCTV",
                            FontSize = 22,
                            FontAttributes = FontAttributes.Bold,
                            TextColor = Gaya.Redup,
                            CharacterSpacing = 2,
                            HorizontalTextAlignment = TextAlignment.Center
                        },
                        new Label
                        {
                            Text = "Tidak bisa terhubung ke server. Mencoba lagi…",
                            FontSize = 40,
                            FontAttributes = FontAttributes.Bold,
                            TextColor = Gaya.Peringatan,
                            HorizontalTextAlignment = TextAlignment.Center
                        },
                        _errorAlamat,
                        new Label
                        {
                            Text = "Tekan Back pada remote untuk menu.",
                            FontSize = 20,
                            TextColor = Gaya.Redup,
                            HorizontalTextAlignment = TextAlignment.Center
                        }
                    }
                }
            }
        };

        // ---------- menu Back ----------
        _btnKembali = Gaya.BuatTombol("Kembali ke CCTV");
        var btnMuatUlang = Gaya.BuatTombol("Muat ulang");
        var btnPengaturan = Gaya.BuatTombol("Pengaturan server");
        var btnKeluar = Gaya.BuatTombol("Keluar");

        _btnKembali.Clicked += (_, _) => TutupMenu();
        btnMuatUlang.Clicked += (_, _) => { TutupMenu(); Muat(tanpaCache: true); };
        btnPengaturan.Clicked += async (_, _) => await BukaPengaturanAsync();
        btnKeluar.Clicked += (_, _) => Platform.CurrentActivity?.FinishAndRemoveTask();

        _status = Gaya.Keterangan(string.Empty, 16);

        _menuLayer = new Grid
        {
            BackgroundColor = Color.FromRgba(0, 0, 0, 0.75),
            IsVisible = false,
            Children =
            {
                new Border
                {
                    BackgroundColor = Gaya.Panel,
                    Stroke = Gaya.Garis,
                    StrokeThickness = 2,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
                    Padding = new Thickness(36, 32),
                    WidthRequest = 560,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center,
                    Content = new VerticalStackLayout
                    {
                        Spacing = 14,
                        Children =
                        {
                            Gaya.Judul("Terakarsa CCTV"),
                            _btnKembali,
                            btnMuatUlang,
                            btnPengaturan,
                            btnKeluar,
                            _status
                        }
                    }
                }
            }
        };

        Content = new Grid { Children = { _webHost, _errorLayer, _menuLayer } };
    }

    // ==================== siklus halaman ====================

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        TvKeys.Back -= BackDitekan;
        TvKeys.Back += BackDitekan;
        _resolver.Changed -= AlamatBerubah;
        _resolver.Changed += AlamatBerubah;

        if (!_sudahMulai)
        {
            _sudahMulai = true;
            await MulaiAsync();
            return;
        }

        // Kembali dari Pengaturan: alamat bisa berubah -> cek ulang, muat ulang tanpa cache.
        if (_bukaPengaturan)
        {
            _bukaPengaturan = false;
            var disimpan = _pengaturan?.Disimpan == true;
            _pengaturan = null;
            if (disimpan)
            {
                var berubah = await _resolver.RefreshAsync();   // berubah -> AlamatBerubah memuat ulang
                if (!berubah) Muat(tanpaCache: true);
            }
            else
            {
                FokusKeWeb();
            }
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        TvKeys.Back -= BackDitekan;
        _resolver.Changed -= AlamatBerubah;
    }

    private async Task MulaiAsync()
    {
        _identity = await TvIdentity.LoadAsync();
        await _resolver.RefreshAsync();

        _retryTimer = Dispatcher.CreateTimer();
        _retryTimer.Interval = RetryInterval;
        _retryTimer.IsRepeating = false;
        _retryTimer.Tick += async (_, _) => await CobaLagiAsync();

        // Memakai alamat publik di mode Auto: tiap 5 menit cek apakah TV sudah kembali ke jaringan pabrik.
        _publicTimer = Dispatcher.CreateTimer();
        _publicTimer.Interval = PublicRecheckInterval;
        _publicTimer.IsRepeating = true;
        _publicTimer.Tick += async (_, _) =>
        {
            if (TvPrefs.UrlMode == TvPrefs.ModeAuto && !_resolver.IsLocal) await _resolver.RefreshAsync();
        };
        _publicTimer.Start();

        BuatWebView();
        Muat(tanpaCache: false);
    }

    // ==================== WebView ====================

    private void BuatWebView()
    {
        var web = new WebView { BackgroundColor = Colors.Black };
        web.HandlerChanged += (_, _) =>
        {
            if (web != _web || _identity is null) return;
            if (web.Handler?.PlatformView is not AWebView platform) return;

            _native = platform;
            TvWebViewGlue.Pasang(platform, _identity, new TvWebViewCallbacks
            {
                PageStarted = url => _urlHalaman = url,
                PageFinished = HalamanSelesai,
                LoadFailed = GagalMuat,
                RendererGone = RendererMati
            }, () => _urlHalaman);

            if (_urlTertunda is not null)
            {
                var url = _urlTertunda;
                _urlTertunda = null;
                TvWebViewGlue.Muat(platform, url, _tertundaTanpaCache);
            }
        };

        _web = web;
        _webHost.Content = web;
    }

    private void Muat(bool tanpaCache)
    {
        _retryTimer?.Stop();
        _gagal = false;
        // Langsung file statis: IIS (web.config hasil publish Blazor) mengalihkan folder /cctv-tv/ ke
        // index.html Blazor -- lewat sana TV harus menyalakan seluruh app Blazor dulu (lambat).
        var url = $"{_resolver.ActiveBaseUrl.TrimEnd('/')}/cctv-tv/index.html";
        _errorAlamat.Text = $"{_resolver.ActiveBaseUrl} ({_resolver.Label})";

        if (_native is null)
        {
            _urlTertunda = url;
            _tertundaTanpaCache = tanpaCache;
            return;
        }

        TvWebViewGlue.Muat(_native, url, tanpaCache);
    }

    private void HalamanSelesai(string url)
    {
        if (_gagal || !TvServerResolver.IsAllowedUrl(url)) return;
        _errorLayer.IsVisible = false;
        _webHost.IsVisible = true;
        FokusKeWeb();
    }

    private void GagalMuat(string alasan)
    {
        _gagal = true;
        _webHost.IsVisible = false;
        _errorLayer.IsVisible = true;
        _errorAlamat.Text = $"{_resolver.ActiveBaseUrl} ({_resolver.Label}) — {alasan}";
        _retryTimer?.Stop();
        _retryTimer?.Start();
    }

    // Coba lagi: cek alamat dulu (mode Auto bisa pindah lokal <-> publik), lalu muat.
    private async Task CobaLagiAsync()
    {
        var berubah = await _resolver.RefreshAsync();
        if (!berubah) Muat(tanpaCache: false);
    }

    private void AlamatBerubah() => Dispatcher.Dispatch(() => Muat(tanpaCache: true));

    // Renderer WebView mati: buang WebView lama, buat yang baru, muat lagi.
    private void RendererMati(AWebView mati)
    {
        Dispatcher.Dispatch(() =>
        {
            if (mati != _native) return;

            var lama = _web;
            _native = null;
            _web = null;
            _webHost.Content = null;
            try { lama?.Handler?.DisconnectHandler(); } catch (Exception) { }
            try { mati.Destroy(); } catch (Exception) { }

            BuatWebView();
            Muat(tanpaCache: false);
        });
    }

    private void FokusKeWeb()
    {
        if (_menuLayer.IsVisible || _native is null) return;
        _native.Focusable = true;
        _native.FocusableInTouchMode = true;
        _native.RequestFocus();
    }

    // ==================== menu Back ====================

    // Back: menu terbuka -> tutup. Selain itu tanya halaman web dulu (window.cctvTvBack): halaman
    // memakai Back untuk keluar dari layar penuh satu kamera / melanjutkan pergantian halaman yang
    // dijeda. Halaman tidak memakainya (atau tidak menjawab dalam 1 detik) -> buka menu.
    private bool _tanyaBack;

    private void BackDitekan() => Dispatcher.Dispatch(async () =>
    {
        if (_menuLayer.IsVisible)
        {
            TutupMenu();
            return;
        }

        if (_tanyaBack) return;
        _tanyaBack = true;
        try
        {
            if (await HalamanPakaiBackAsync()) return;
            BukaMenu();
        }
        finally
        {
            _tanyaBack = false;
        }
    });

    private async Task<bool> HalamanPakaiBackAsync()
    {
        var web = _native;
        if (web is null || _gagal || _errorLayer.IsVisible || !TvServerResolver.IsAllowedUrl(_urlHalaman)) return false;

        var hasil = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            web.EvaluateJavascript("(window.cctvTvBack && window.cctvTvBack()) ? 'ya' : 'tidak'",
                new JsHasil(s => hasil.TrySetResult(s)));
        }
        catch (Exception)
        {
            return false;
        }

        var selesai = await Task.WhenAny(hasil.Task, Task.Delay(1000));
        return selesai == hasil.Task && (hasil.Task.Result ?? string.Empty).Contains("ya", StringComparison.Ordinal);
    }

    private sealed class JsHasil : Java.Lang.Object, Android.Webkit.IValueCallback
    {
        private readonly Action<string?> _selesai;

        public JsHasil(Action<string?> selesai) => _selesai = selesai;

        public void OnReceiveValue(Java.Lang.Object? value) => _selesai(value?.ToString());
    }

    private void BukaMenu()
    {
        _status.Text = $"Alamat: {_resolver.ActiveBaseUrl} ({_resolver.Label})";
        _menuLayer.IsVisible = true;
        // WebView di belakang tidak boleh mengambil fokus D-pad selama menu terbuka.
        if (_native is not null)
        {
            _native.Focusable = false;
            _native.FocusableInTouchMode = false;
        }
        _btnKembali.Focus();
    }

    private void TutupMenu()
    {
        _menuLayer.IsVisible = false;
        FokusKeWeb();
    }

    private async Task BukaPengaturanAsync()
    {
        if (_identity is null || _bukaPengaturan) return;
        _menuLayer.IsVisible = false;
        _bukaPengaturan = true;
        _pengaturan = new PengaturanPage(_resolver, _identity);
        await Navigation.PushModalAsync(_pengaturan, animated: false);
    }
}
