namespace TerakarsaApp.Tv.Pages;

// Prompt 99: warna & pembantu tampilan app TV. UI code-only (tanpa XAML), latar gelap seperti
// halaman /cctv-tv/. Semua tombol punya tanda fokus yang jelas (D-pad): latar terang + bingkai.
public static class Gaya
{
    public static readonly Color Latar = Color.FromArgb("#0E1116");
    public static readonly Color Panel = Color.FromArgb("#1A1F28");
    public static readonly Color Tombol = Color.FromArgb("#232A35");
    public static readonly Color Garis = Color.FromArgb("#3A4352");
    public static readonly Color Teks = Color.FromArgb("#F2F4F7");
    public static readonly Color Redup = Color.FromArgb("#A9B2BF");
    public static readonly Color Fokus = Color.FromArgb("#F2F4F7");
    public static readonly Color TeksFokus = Color.FromArgb("#0E1116");
    public static readonly Color Peringatan = Color.FromArgb("#E7A75A");
    public static readonly Color Ok = Color.FromArgb("#4CC38A");

    public static Label Judul(string teks) => new()
    {
        Text = teks,
        FontSize = 30,
        FontAttributes = FontAttributes.Bold,
        TextColor = Teks
    };

    public static Label Keterangan(string teks, double ukuran = 18) => new()
    {
        Text = teks,
        FontSize = ukuran,
        TextColor = Redup
    };

    public static Button BuatTombol(string teks)
    {
        var b = new Button
        {
            Text = teks,
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            HeightRequest = 60,
            CornerRadius = 10,
            Padding = new Thickness(24, 0),
            BackgroundColor = Tombol,
            TextColor = Teks,
            BorderColor = Garis,
            BorderWidth = 2
        };

        VisualStateManager.SetVisualStateGroups(b, new VisualStateGroupList
        {
            new VisualStateGroup
            {
                Name = "CommonStates",
                States =
                {
                    Keadaan("Normal", Tombol, Teks, Garis),
                    Keadaan("Focused", Fokus, TeksFokus, Fokus),
                    Keadaan("Pressed", Fokus, TeksFokus, Fokus),
                    Keadaan("Disabled", Panel, Redup, Garis)
                }
            }
        });

        return b;
    }

    public static Entry Isian(string placeholder) => new()
    {
        Placeholder = placeholder,
        PlaceholderColor = Redup,
        FontSize = 20,
        HeightRequest = 60,
        TextColor = Teks,
        BackgroundColor = Tombol,
        Keyboard = Keyboard.Url,
        IsSpellCheckEnabled = false,
        IsTextPredictionEnabled = false
    };

    // Bingkai terang saat Entry / Picker difokus D-pad.
    public static View Berbingkai(View isi)
    {
        var bingkai = new Border
        {
            Content = isi,
            Stroke = Garis,
            StrokeThickness = 2,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(4, 0)
        };
        isi.Focused += (_, _) => bingkai.Stroke = Fokus;
        isi.Unfocused += (_, _) => bingkai.Stroke = Garis;
        return bingkai;
    }

    private static VisualState Keadaan(string nama, Color latar, Color teks, Color garis) => new()
    {
        Name = nama,
        Setters =
        {
            new Setter { Property = VisualElement.BackgroundColorProperty, Value = latar },
            new Setter { Property = Button.TextColorProperty, Value = teks },
            new Setter { Property = Button.BorderColorProperty, Value = garis }
        }
    };
}
