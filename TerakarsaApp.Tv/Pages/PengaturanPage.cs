using TerakarsaApp.Tv.Services;

namespace TerakarsaApp.Tv.Pages;

// Prompt 99: Pengaturan server (dibuka dari menu Back). Semua bisa dioperasikan dengan D-pad dan
// keyboard layar TV. Back = kembali tanpa menyimpan. Rahasia perangkat TIDAK pernah ditampilkan --
// hanya 8 karakter pertama ID TV.
public class PengaturanPage : ContentPage
{
    private static readonly string[] ModeLabel = ["Auto", "Lokal", "Internet"];
    private static readonly string[] ModeNilai = [TvPrefs.ModeAuto, TvPrefs.ModeLocal, TvPrefs.ModePublic];

    private readonly TvServerResolver _resolver;
    private readonly TvIdentity _identity;

    private readonly Entry _lokal = Gaya.Isian("http://192.168.8.233");
    private readonly Entry _publik = Gaya.Isian("https://app.terakarsa.id");
    private readonly Picker _mode = new()
    {
        Title = "Mode",
        FontSize = 20,
        HeightRequest = 60,
        TextColor = Gaya.Teks,
        TitleColor = Gaya.Redup,
        BackgroundColor = Gaya.Tombol
    };
    private readonly Entry _sidikJari = Gaya.Isian("Kosongkan kalau alamat lokal memakai http://");
    private readonly Label _hasil = Gaya.Keterangan(string.Empty, 18);
    private readonly Button _btnSimpan;
    private readonly Button _btnUji;
    private bool _sibuk;

    // Dibaca TvPage setelah halaman ini ditutup.
    public bool Disimpan { get; private set; }

    public PengaturanPage(TvServerResolver resolver, TvIdentity identity)
    {
        _resolver = resolver;
        _identity = identity;
        BackgroundColor = Gaya.Latar;

        foreach (var m in ModeLabel) _mode.Items.Add(m);
        _mode.SelectedIndex = Math.Max(0, Array.IndexOf(ModeNilai, TvPrefs.UrlMode));
        _lokal.Text = TvPrefs.LocalBaseUrl;
        _publik.Text = TvPrefs.PublicBaseUrl;
        _sidikJari.Text = TvPrefs.LocalCertSha256;
        _sidikJari.Keyboard = Keyboard.Plain;

        _btnUji = Gaya.BuatTombol("Uji koneksi");
        _btnSimpan = Gaya.BuatTombol("Simpan");
        var btnAmbil = Gaya.BuatTombol("Ambil sidik jari dari server lokal");
        var btnKembali = Gaya.BuatTombol("Kembali");

        _btnUji.Clicked += async (_, _) => await UjiAsync();
        _btnSimpan.Clicked += async (_, _) => await SimpanAsync();
        btnAmbil.Clicked += async (_, _) => await AmbilSidikJariAsync();
        btnKembali.Clicked += async (_, _) => await TutupAsync();

        var info = Gaya.Keterangan(
            $"Versi app {AppInfo.VersionString} ({AppInfo.BuildString}) · ID TV {_identity.ShortId} · " +
            $"Sedang memakai: {_resolver.Label} ({_resolver.ActiveBaseUrl})", 18);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(64, 40),
                Spacing = 14,
                MaximumWidthRequest = 1100,
                Children =
                {
                    Gaya.Judul("Pengaturan server"),
                    info,
                    Gaya.Keterangan(Platforms.Android.DecoderInfo.Ringkasan(), 16),
                    Label("Alamat lokal (web TMOS di jaringan pabrik)"),
                    Gaya.Berbingkai(_lokal),
                    Label("Alamat publik"),
                    Gaya.Berbingkai(_publik),
                    Label("Mode"),
                    Gaya.Berbingkai(_mode),
                    Gaya.Keterangan("Auto: coba alamat lokal dulu, tidak terjangkau → alamat publik. " +
                                    "Lokal / Internet: dipaksa.", 16),
                    Label("Sidik jari sertifikat lokal (hanya untuk https self-signed)"),
                    Gaya.Berbingkai(_sidikJari),
                    new HorizontalStackLayout
                    {
                        Spacing = 14,
                        Children = { _btnUji, btnAmbil }
                    },
                    _hasil,
                    new HorizontalStackLayout
                    {
                        Spacing = 14,
                        Margin = new Thickness(0, 10, 0, 0),
                        Children = { _btnSimpan, btnKembali }
                    }
                }
            }
        };
    }

    private static Label Label(string teks) => new()
    {
        Text = teks,
        FontSize = 18,
        FontAttributes = FontAttributes.Bold,
        TextColor = Gaya.Teks,
        Margin = new Thickness(0, 8, 0, 0)
    };

    protected override void OnAppearing()
    {
        base.OnAppearing();
        TvKeys.Back -= BackDitekan;
        TvKeys.Back += BackDitekan;
        _lokal.Focus();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        TvKeys.Back -= BackDitekan;
    }

    private void BackDitekan() => Dispatcher.Dispatch(async () => await TutupAsync());

    private async Task TutupAsync()
    {
        if (_sibuk) return;
        if (Navigation.ModalStack.Count > 0) await Navigation.PopModalAsync(animated: false);
    }

    private async Task UjiAsync()
    {
        if (_sibuk) return;
        _sibuk = true;
        _btnUji.IsEnabled = false;
        _hasil.TextColor = Gaya.Redup;
        _hasil.Text = "Menguji koneksi...";
        try
        {
            var lokal = (_lokal.Text ?? string.Empty).Trim().TrimEnd('/');
            var publik = (_publik.Text ?? string.Empty).Trim().TrimEnd('/');
            var tLokal = TvServerResolver.UjiAsync(lokal, TvServerResolver.UjiManualTimeout);
            var tPublik = TvServerResolver.UjiAsync(publik, TvServerResolver.UjiManualTimeout);
            await Task.WhenAll(tLokal, tPublik);

            var (okL, pesanL) = tLokal.Result;
            var (okP, pesanP) = tPublik.Result;
            _hasil.TextColor = okL || okP ? Gaya.Teks : Gaya.Peringatan;
            _hasil.Text = $"Lokal: {(okL ? "" : "GAGAL — ")}{pesanL}\nPublik: {(okP ? "" : "GAGAL — ")}{pesanP}";
        }
        finally
        {
            _sibuk = false;
            _btnUji.IsEnabled = true;
            _btnUji.Focus();
        }
    }

    private async Task AmbilSidikJariAsync()
    {
        if (_sibuk) return;
        _sibuk = true;
        _hasil.TextColor = Gaya.Redup;
        _hasil.Text = "Mengambil sertifikat server lokal...";
        try
        {
            var (ok, pesan, sidik) = await SertifikatLokal.AmbilAsync((_lokal.Text ?? string.Empty).Trim());
            if (!ok)
            {
                _hasil.TextColor = Gaya.Peringatan;
                _hasil.Text = pesan;
                return;
            }

            // Belum dipercaya sampai Simpan ditekan (TOFU: owner mencocokkan dulu).
            _sidikJari.Text = sidik;
            _hasil.TextColor = Gaya.Teks;
            _hasil.Text = $"{pesan}\nSidik jari diisi. Cocokkan dengan server, lalu tekan Simpan.";
        }
        finally
        {
            _sibuk = false;
        }
    }

    private async Task SimpanAsync()
    {
        if (_sibuk) return;

        var lokal = (_lokal.Text ?? string.Empty).Trim().TrimEnd('/');
        var publik = (_publik.Text ?? string.Empty).Trim().TrimEnd('/');

        if (!TvPrefs.AlamatValid(lokal) || !TvPrefs.AlamatValid(publik))
        {
            _hasil.TextColor = Gaya.Peringatan;
            _hasil.Text = "Alamat harus diawali http:// atau https://, mis. http://192.168.8.233";
            return;
        }

        TvPrefs.LocalBaseUrl = lokal;
        TvPrefs.PublicBaseUrl = publik;
        TvPrefs.UrlMode = ModeNilai[Math.Clamp(_mode.SelectedIndex, 0, ModeNilai.Length - 1)];
        TvPrefs.LocalCertSha256 = _sidikJari.Text;

        Disimpan = true;
        await TutupAsync();
    }
}
