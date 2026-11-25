using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace TerakarsaApp.Tv.Services;

// Prompt 99: SALINAN dari TerakarsaApp.Mobile Services/SertifikatLokal.cs (yang itu memakai
// ServerResolver Mobile). Mengambil sertifikat server lokal untuk DITAMPILKAN (TOFU) -- callback
// di sini sengaja menerima apa saja karena tujuannya melihat sertifikat, bukan memercayainya.
// Yang dipercaya saat dipakai hanya fingerprint tersimpan (TvPrefs.LocalCertSha256).
internal static class SertifikatLokal
{
    public static async Task<(bool Ok, string Pesan, string SidikJari)> AmbilAsync(string webBaseUrl)
    {
        if (!Uri.TryCreate(TvServerResolver.ApiBaseUrlFrom(webBaseUrl), UriKind.Absolute, out var api))
            return (false, "Alamat lokal belum benar.", string.Empty);

        if (api.Scheme != "https")
            return (false, "Alamat lokal bukan https — tidak ada sertifikat untuk diambil.", string.Empty);

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(api.Host, api.Port).WaitAsync(TimeSpan.FromSeconds(3));

            await using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
            await ssl.AuthenticateAsClientAsync(api.Host);

            var cert = ssl.RemoteCertificate;
            if (cert is null) return (false, "Server tidak mengirim sertifikat.", string.Empty);

            using var x509 = X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
            return (true, $"{x509.Subject} (berlaku s/d {x509.NotAfter:dd MMM yyyy})",
                    TvServerResolver.SidikJari(x509));
        }
        catch (Exception ex)
        {
            return (false, ex.Message, string.Empty);
        }
    }
}
