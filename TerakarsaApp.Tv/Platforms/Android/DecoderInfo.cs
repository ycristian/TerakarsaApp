using Android.Media;

namespace TerakarsaApp.Tv.Platforms.Android;

// 2026-11-25: info decoder video untuk layar Pengaturan -- berapa video H.264 yang bisa diputar
// bersamaan (MediaCodecInfo.CodecCapabilities.MaxSupportedInstances, dilaporkan chip TV). Dipakai
// owner untuk menilai layout 3x3 + persiapan halaman berikutnya (sampai 18 stream sesaat).
// Angka ini batas yang DILAPORKAN vendor; batas nyata bisa lebih kecil (memori / bandwidth chip).
public static class DecoderInfo
{
    private const string Avc = "video/avc";

    public static string Ringkasan()
    {
        try
        {
            var daftar = new MediaCodecList(MediaCodecListKind.RegularCodecs).GetCodecInfos();
            if (daftar is null) return "Decoder H.264: tidak terbaca.";

            var baris = new List<string>();
            foreach (var info in daftar)
            {
                if (info.IsEncoder) continue;
                var jenis = info.GetSupportedTypes();
                if (jenis is null || !jenis.Any(t => string.Equals(t, Avc, StringComparison.OrdinalIgnoreCase))) continue;

                var caps = info.GetCapabilitiesForType(Avc);
                var maks = caps?.MaxSupportedInstances ?? 0;
                var video = caps?.VideoCapabilities;
                var resolusi = video is null ? "" : $", maks {video.SupportedWidths?.Upper}×{video.SupportedHeights?.Upper}";
                baris.Add($"• {info.Name} — {Jenis(info)}, maks {maks} video bersamaan{resolusi}");
            }

            return baris.Count == 0
                ? "Decoder H.264: tidak ada."
                : "Decoder H.264 (video CCTV):\n" + string.Join("\n", baris);
        }
        catch (Exception ex)
        {
            return $"Decoder H.264: gagal dibaca ({ex.Message}).";
        }
    }

    private static string Jenis(MediaCodecInfo info)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            if (info.IsSoftwareOnly) return "software (CPU)";
            if (info.IsHardwareAccelerated) return "hardware";
        }

        // Android < 10: decoder software bawaan Android bernama OMX.google.* / c2.android.*
        var n = info.Name ?? string.Empty;
        return n.StartsWith("OMX.google.", StringComparison.OrdinalIgnoreCase)
               || n.StartsWith("c2.android.", StringComparison.OrdinalIgnoreCase)
            ? "software (CPU)"
            : "hardware";
    }
}
