using TerakarsaApp.Tv.Services;

namespace TerakarsaApp.Tv;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddSingleton<TvServerResolver>();

        var app = builder.Build();

        // Jaringan berubah (keluar/masuk WiFi pabrik) -> cek ulang alamat; TvPage memuat ulang
        // WebView di alamat baru lewat TvServerResolver.Changed.
        var resolver = app.Services.GetRequiredService<TvServerResolver>();
        Connectivity.Current.ConnectivityChanged += async (_, _) => await resolver.RefreshAsync();

        return app;
    }
}
