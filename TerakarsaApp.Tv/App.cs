using TerakarsaApp.Tv.Pages;
using TerakarsaApp.Tv.Services;

namespace TerakarsaApp.Tv;

// Prompt 99: app Android TV "Terakarsa CCTV" -- pembungkus WebView layar penuh untuk /cctv-tv/.
// Tanpa login user: identitas TV (uid + rahasia) diotorisasi dari Terakarsa -> CCTV -> TV.
public class App : Application
{
    private readonly TvServerResolver _resolver;

    public App(TvServerResolver resolver)
    {
        _resolver = resolver;
        UserAppTheme = AppTheme.Dark;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new TvPage(_resolver));
        // App kembali ke depan -> cek ulang alamat (mode Auto). Saat dibuka: TvPage.MulaiAsync.
        window.Resumed += async (_, _) => await _resolver.RefreshAsync();
        return window;
    }
}
