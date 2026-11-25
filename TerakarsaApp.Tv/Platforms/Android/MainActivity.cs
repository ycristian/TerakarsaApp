using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;

namespace TerakarsaApp.Tv;

// Prompt 99: satu activity, landscape terkunci, layar penuh (immersive), layar tetap menyala selama
// app di depan. Intent-filter MAIN dengan LEANBACK_LAUNCHER (launcher Android TV / Google TV) DAN
// LAUNCHER (perangkat biasa). MainLauncher = false supaya filter tidak dobel -- filter di bawah
// sudah membuat activity ini jadi pintu masuk.
//
// Tombol Back remote TIDAK diteruskan ke MAUI / WebView: selalu jadi TvKeys.Back (menu native).
// Panah & OK tetap sampai ke WebView (dipakai halaman /cctv-tv/).
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = false, Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density |
                           ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
[IntentFilter(new[] { Intent.ActionMain },
    Categories = new[] { Intent.CategoryLauncher, Intent.CategoryLeanbackLauncher })]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        Window?.DecorView.SetBackgroundColor(Android.Graphics.Color.Black);
        LayarPenuh();
    }

    protected override void OnResume()
    {
        base.OnResume();
        LayarPenuh();
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) LayarPenuh();
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is not null && e.KeyCode == Keycode.Back)
        {
            if (e.Action == KeyEventActions.Up && !e.IsCanceled) TvKeys.RaiseBack();
            return true;
        }

        return base.DispatchKeyEvent(e);
    }

    // Tanpa status bar & navigation bar. Muncul sementara kalau diusap (bila ada layar sentuh).
    private void LayarPenuh()
    {
        var w = Window;
        if (w is null) return;

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            // Android 15+: edge-to-edge sudah bawaan (SetDecorFitsSystemWindows usang di sana).
            if (!OperatingSystem.IsAndroidVersionAtLeast(35)) w.SetDecorFitsSystemWindows(false);
            var c = w.InsetsController;
            if (c is null) return;
            c.Hide(WindowInsets.Type.SystemBars());
            c.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
        }
        else
        {
#pragma warning disable CA1422, CS0618 // API lama, hanya dipakai di bawah Android 11
            w.DecorView.SystemUiVisibility = (StatusBarVisibility)(
                SystemUiFlags.ImmersiveSticky | SystemUiFlags.Fullscreen |
                SystemUiFlags.HideNavigation | SystemUiFlags.LayoutStable |
                SystemUiFlags.LayoutHideNavigation | SystemUiFlags.LayoutFullscreen);
#pragma warning restore CA1422, CS0618
        }
    }
}

// Tombol Back remote -> halaman yang sedang tampil (TvPage).
public static class TvKeys
{
    public static event Action? Back;

    public static void RaiseBack() => Back?.Invoke();
}
