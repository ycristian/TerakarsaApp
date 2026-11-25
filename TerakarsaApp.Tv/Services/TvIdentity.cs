using System.Security.Cryptography;
using System.Text.Json;

namespace TerakarsaApp.Tv.Services;

// Prompt 99: identitas TV untuk otorisasi Prompt 98 (header X-Tv-Device / X-Tv-Secret yang dikirim
// halaman /cctv-tv/). Dibuat sekali:
//   DeviceUid    : GUID "N" (Preferences -- bukan rahasia, 8 karakter pertama tampil di Pengaturan)
//   DeviceSecret : 32 byte acak base64url (SecureStorage). TIDAK PERNAH di-log / ditampilkan.
// SecureStorage gagal dibaca (terjadi di sebagian perangkat setelah restore) -> uid DAN rahasia baru
// dibuat bersama. uid lama tidak bisa dipakai dengan rahasia baru (server menolak uid sama + rahasia
// beda), jadi TV meminta otorisasi ulang sebagai TV baru -- perilaku yang benar.
public sealed class TvIdentity
{
    private const string UidKey = "TvDeviceUid";
    private const string SecretKey = "TvDeviceSecret";

    public string Uid { get; }
    private readonly string _secret;
    public string Info { get; }

    private TvIdentity(string uid, string secret)
    {
        Uid = uid;
        _secret = secret;
        var d = DeviceInfo.Current;
        Info = $"{d.Manufacturer} {d.Model} · Android TV {d.VersionString}".Trim();
    }

    public string ShortId => Uid.Length >= 8 ? Uid[..8] : Uid;

    // JSON untuk jembatan JS TerakarsaTv.getDevice(): { "uid", "secret", "info" }.
    public string ToBridgeJson() =>
        JsonSerializer.Serialize(new Dictionary<string, string> { ["uid"] = Uid, ["secret"] = _secret, ["info"] = Info });

    public static async Task<TvIdentity> LoadAsync()
    {
        var uid = Preferences.Get(UidKey, string.Empty);

        string? secret = null;
        try
        {
            secret = await SecureStorage.Default.GetAsync(SecretKey);
        }
        catch (Exception)
        {
            // Kunci keystore hilang / data rusak: buang, buat identitas baru di bawah.
            try { SecureStorage.Default.Remove(SecretKey); } catch (Exception) { }
            secret = null;
        }

        if (UidValid(uid) && SecretValid(secret)) return new TvIdentity(uid, secret!);

        uid = Guid.NewGuid().ToString("N");
        secret = Base64Url(RandomNumberGenerator.GetBytes(32));

        try
        {
            await SecureStorage.Default.SetAsync(SecretKey, secret);
            Preferences.Set(UidKey, uid);
        }
        catch (Exception)
        {
            // Tidak bisa disimpan: identitas hanya berlaku selama app berjalan (TV minta
            // otorisasi lagi setelah dibuka ulang). uid juga tidak disimpan supaya tidak
            // tertinggal tanpa rahasia pasangannya.
        }

        return new TvIdentity(uid, secret);
    }

    private static bool UidValid(string? uid) => uid is { Length: 32 } && uid.All(Uri.IsHexDigit);

    private static bool SecretValid(string? s) => s is { Length: >= 40 and <= 64 };

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
