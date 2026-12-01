using System.Security.Cryptography;
using System.Text;

namespace TerakarsaApp.API.Services;

// Prompt 101: enkripsi kode verifikasi kamera (password RTSP) untuk kolom cctv.cameras.rtsp_secret.
// AES-GCM 256, kunci 32 byte dari Cctv:CameraSecretKey (base64) -- diisi di server (appsettings server /
// env var Cctv__CameraSecretKey), dev lewat user-secrets, KOSONG di repo. Sengaja TIDAK memakai
// ASP.NET Data Protection: kuncinya bisa hilang saat app pool / profil IIS berganti.
//
// Format kolom: nonce (12 byte, acak per nilai) + tag (16 byte) + ciphertext (UTF-8).
// Kunci kosong / salah TIDAK melempar saat dibuat (API tetap start): IsKeyValid = false, dan
// pemanggil (CctvQualitySync) tidak menyentuh MediaMTX untuk kamera yang punya kode.
// Kunci maupun kode asli tidak pernah ditulis ke log oleh class ini.
public sealed class CctvSecretProtector
{
    public const int KeySize = 32;
    private const int NonceSize = 12;   // AesGcm.NonceByteSizes.MaxSize
    private const int TagSize = 16;     // AesGcm.TagByteSizes.MaxSize

    private readonly byte[]? _key;

    public CctvSecretProtector(string? base64Key)
    {
        _key = ParseKey(base64Key);
    }

    // Kunci terisi, base64 valid, dan tepat 32 byte.
    public bool IsKeyValid => _key is not null;

    // Alasan kunci tidak bisa dipakai (untuk satu Warning di log) -- tanpa isi kunci.
    public static string? KeyProblem(string? base64Key)
    {
        if (string.IsNullOrWhiteSpace(base64Key)) return "kosong";
        try
        {
            var n = Convert.FromBase64String(base64Key.Trim()).Length;
            return n == KeySize ? null : $"panjang {n} byte, harus {KeySize} byte";
        }
        catch (FormatException)
        {
            return "bukan base64";
        }
    }

    public byte[] Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        if (_key is null) throw new InvalidOperationException("Kunci enkripsi kode kamera belum diisi / tidak valid.");

        var plain = Encoding.UTF8.GetBytes(plaintext);
        var hasil = new byte[NonceSize + TagSize + plain.Length];
        var nonce = hasil.AsSpan(0, NonceSize);
        var tag = hasil.AsSpan(NonceSize, TagSize);
        var cipher = hasil.AsSpan(NonceSize + TagSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plain, cipher, tag);
        CryptographicOperations.ZeroMemory(plain);
        return hasil;
    }

    // Gagal (kunci kosong/salah, data rusak/terpotong) -> false, tanpa exception.
    public bool TryUnprotect(byte[]? data, out string plaintext)
    {
        plaintext = string.Empty;
        if (_key is null || data is null || data.Length < NonceSize + TagSize) return false;

        var nonce = data.AsSpan(0, NonceSize);
        var tag = data.AsSpan(NonceSize, TagSize);
        var cipher = data.AsSpan(NonceSize + TagSize);
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain);
            plaintext = Encoding.UTF8.GetString(plain);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    // Untuk administrasi server: kunci baru 32 byte acak (base64).
    public static string GenerateKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeySize));

    public override string ToString() => IsKeyValid ? "CctvSecretProtector (kunci terisi)" : "CctvSecretProtector (kunci tidak valid)";

    private static byte[]? ParseKey(string? base64Key)
    {
        if (KeyProblem(base64Key) is not null) return null;
        return Convert.FromBase64String(base64Key!.Trim());
    }
}
