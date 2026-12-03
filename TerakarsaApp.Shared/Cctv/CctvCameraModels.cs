namespace TerakarsaApp.Shared.Cctv;

// Prompt 91: DTO master kamera module CCTV (schema cctv).
// Kamera = satu path MediaMTX. Prompt 101: kode verifikasi kamera disimpan TERENKRIPSI di DB dan
// TIDAK PERNAH ada di DTO response (hanya HasRtspSecret). Request simpan boleh membawa kode baru
// (write-only, dari form ke API).

public static class CctvCameraStatus
{
    public const string Online = "ONLINE";
    public const string Offline = "OFFLINE";
    public const string Unknown = "UNKNOWN";   // server MediaMTX tidak terjangkau
}

// Prompt 97: kualitas rekaman per kamera (kolom cctv.cameras.record_quality).
public static class CctvRecordQuality
{
    public const string Sub = "SUB";     // aliran ...02 (768x432)
    public const string Main = "MAIN";   // aliran ...01 (1920x1080)
}

// Prompt 97: status sinkron kualitas ke MediaMTX -- hanya di memori API, tidak disimpan di DB.
// Prompt 101: diperluas jadi status sinkron path penuh (kamera dikelola = IP + kode tersimpan).
// Null = belum dicek / tidak diketahui.
public static class CctvQualitySyncStatus
{
    public const string Sesuai = "SESUAI";
    public const string Menunggu = "MENUNGGU";             // MediaMTX tak terjangkau / PATCH / add gagal
    public const string TidakDidukung = "TIDAK_DIDUKUNG";  // source path bukan pola .../Streaming/Channels/<ch><01|02>
    public const string PathTidakAda = "PATH_TIDAK_ADA";   // path tidak ada di konfigurasi MediaMTX
    // Prompt 101
    public const string KodeBelumDiisi = "KODE_BELUM_DIISI"; // tidak dikelola DAN path tidak ada di MediaMTX
    public const string KunciSalah = "KUNCI_SALAH";          // Cctv:CameraSecretKey kosong / salah -> tidak disentuh
    public const string IpTidakValid = "IP_TIDAK_VALID";     // kode ada, tetapi IP tidak bisa dipakai membentuk source
    // Prompt 103: lokasi rekaman
    public const string LokasiTidakTerjangkau = "LOKASI_TIDAK_TERJANGKAU"; // folder lokasi tujuan tidak ada / terkunci -> belum dipindah
    public const string PolaRekamanTidakDidukung = "POLA_REKAMAN_TIDAK_DIDUKUNG"; // recordPath bawaan bukan <root>\%path\<pola>
}

// Prompt 105: codec video menurut MediaMTX ("H264", "H265", "MPEG-4 Video", ...).
public static class CctvVideoCodec
{
    public static bool IsH265(string? codec) => codec is not null
        && (codec.Contains("265", StringComparison.OrdinalIgnoreCase)
            || codec.Contains("HEVC", StringComparison.OrdinalIgnoreCase));

    public static string Text(string? codec) => codec switch
    {
        null or "" => "tidak diketahui",
        "H264" => "H.264",
        _ when IsH265(codec) => "H.265",
        _ => codec
    };
}

public class CctvCameraDto
{
    public int CameraId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Area { get; set; }
    public string MtxPath { get; set; } = string.Empty;
    public string? IpAddress { get; set; }
    public string? SerialNo { get; set; }
    public int? NvrChannel { get; set; }
    public int SortOrder { get; set; }
    public bool IsVisible { get; set; }
    public string? Note { get; set; }
    public string? ResourceNames { get; set; }
    public string? DivisionNames { get; set; }
    public string RecordQuality { get; set; } = CctvRecordQuality.Sub;

    // Prompt 97: dari service sinkron kualitas (memori API), lihat CctvQualitySyncStatus.
    public string? QualitySyncStatus { get; set; }

    // Prompt 101: kode verifikasi sudah tersimpan (isinya tidak pernah dikirim).
    public bool HasRtspSecret { get; set; }
    public int RtspPort { get; set; } = 554;
    public int RtspChannel { get; set; } = 1;

    // Prompt 103: lokasi rekaman. Null = bawaan server.
    public int? StorageId { get; set; }
    public string? StorageName { get; set; }

    // Prompt 103 Tambahan A: masa simpan (hari; null = bawaan server) + statistik rekaman (null = belum dihitung).
    public int? RetentionDays { get; set; }
    public CctvRecordingStatsDto? Stats { get; set; }

    // Prompt 105: live H.265 diubah server ke H.264 (path "<MtxPath>_h264").
    public bool TranscodeH264 { get; set; }

    public bool IsMain => RecordQuality == CctvRecordQuality.Main;

    // Prompt 102: jenis lensa (CctvLensType) + pengaturan fisheye yang berlaku (bawaan kalau fisheye_json
    // kosong). Fisheye null = kamera biasa.
    public string LensType { get; set; } = CctvLensType.Normal;
    public CctvFisheyeConfig? Fisheye { get; set; }
    public bool IsFisheye => CctvLensType.IsFisheye(LensType);

    // Dari MediaMTX (bukan dari SP).
    public string Status { get; set; } = CctvCameraStatus.Unknown;
    public string? VideoCodec { get; set; }    // mis. "H264", "H265" -- null kalau tidak diketahui

    // 2026-11-24: path ubahan H264 untuk live view (MediaMTX "<MtxPath>_h264", hasil ffmpeg) bila
    // path itu siap. Null = live view memakai MtxPath. Rekaman/playback tetap dari MtxPath.
    public string? LivePath { get; set; }

    // H265 tidak bisa diputar di kebanyakan browser.
    public bool IsH265 => CctvVideoCodec.IsH265(VideoCodec);

    public string StationText
    {
        get
        {
            var parts = new[] { ResourceNames, DivisionNames }.Where(s => !string.IsNullOrWhiteSpace(s));
            var text = string.Join(", ", parts);
            return text.Length == 0 ? "—" : text;
        }
    }
}

public class CctvCameraListResponse
{
    public bool MtxReachable { get; set; }
    public List<CctvCameraDto> Cameras { get; set; } = new();

    // Prompt 101: hasil satu tick sinkron penuh -- jumlah kamera dikelola vs jumlah path-nya yang ada
    // di konfigurasi MediaMTX. Null = belum ada tick penuh (atau MediaMTX tak terjangkau).
    public int? ManagedCount { get; set; }
    public int? ManagedInMtxCount { get; set; }

    // Prompt 103 Tambahan A: masa simpan bawaan server (recordDeleteAfter pathdefaults, jam). Null = tidak terbaca.
    public double? DefaultRetentionHours { get; set; }
}

public class CctvCameraLinkDto
{
    public int CameraLinkId { get; set; }
    public int? ResourceId { get; set; }
    public string? ResourceName { get; set; }
    public int? DivisionId { get; set; }
    public string? DivisionName { get; set; }
}

public class CctvCameraDetailDto
{
    public int CameraId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Area { get; set; }
    public string MtxPath { get; set; } = string.Empty;
    public string? IpAddress { get; set; }
    public string? SerialNo { get; set; }
    public int? NvrChannel { get; set; }
    public int SortOrder { get; set; }
    public bool IsVisible { get; set; }
    public string? Note { get; set; }
    public string RecordQuality { get; set; } = CctvRecordQuality.Sub;
    public string? QualitySyncStatus { get; set; }   // Prompt 97, lihat CctvQualitySyncStatus
    // Prompt 101: user & kode tidak pernah dikirim -- hanya penanda kode sudah tersimpan.
    public int RtspPort { get; set; } = 554;
    public int RtspChannel { get; set; } = 1;
    public bool HasRtspSecret { get; set; }
    // Prompt 102: lihat CctvCameraDto. FisheyeIsDefault = fisheye_json kosong (ikut bawaan).
    public string LensType { get; set; } = CctvLensType.Normal;
    public CctvFisheyeConfig? Fisheye { get; set; }
    public bool FisheyeIsDefault { get; set; } = true;
    // Prompt 103: lokasi rekaman. Null = bawaan server.
    public int? StorageId { get; set; }
    public string? StorageName { get; set; }
    // Prompt 103 Tambahan A
    public int? RetentionDays { get; set; }
    public CctvRecordingStatsDto? Stats { get; set; }
    public double? DefaultRetentionHours { get; set; }   // recordDeleteAfter pathdefaults (null = tidak terbaca)
    // Prompt 105: VideoCodec = codec yang sedang diterima server rekaman (null = tidak diketahui).
    public bool TranscodeH264 { get; set; }
    public string? VideoCodec { get; set; }
    public List<CctvCameraLinkDto> Links { get; set; } = new();
}

public class CctvCameraSaveRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Area { get; set; }
    public string? MtxPath { get; set; }       // hanya dipakai saat tambah manual
    public string? IpAddress { get; set; }
    public string? SerialNo { get; set; }
    public int? NvrChannel { get; set; }
    public int SortOrder { get; set; }
    public bool IsVisible { get; set; } = true;
    public string? Note { get; set; }
    // Prompt 97: SUB | MAIN. Null = tidak diubah (UPDATE) / SUB (CREATE).
    public string? RecordQuality { get; set; }

    // Prompt 102: NORMAL | FISHEYE. Null = tidak diubah (UPDATE) / NORMAL (CREATE).
    // Arah fisheye (fisheye_json) disimpan terpisah lewat PUT api/cctv/cameras/{id}/fisheye.
    public string? LensType { get; set; }

    // Prompt 101: pembentuk source RTSP. Null = tidak diubah (UPDATE) / bawaan 554 & 1 (CREATE).
    public int? RtspPort { get; set; }
    public int? RtspChannel { get; set; }
    // Hanya boleh dikirim user ber-module CCTV_KODE (API menolak 403). Kosong = tidak diubah.
    // Write-only: tidak pernah dikembalikan API. Dienkripsi di API sebelum masuk DB.
    public string? RtspUser { get; set; }
    public string? RtspSecret { get; set; }

    // Prompt 103: lokasi rekaman. Null = tidak diubah, 0 = bawaan server, >0 = lokasi.
    // Hanya boleh dikirim user ber-module CCTV_KODE (API menolak 403).
    public int? StorageId { get; set; }

    // Prompt 103 Tambahan A: masa simpan. Null = tidak diubah, 0 = bawaan server, 1-365 = hari. Hanya CCTV_KODE.
    public int? RetentionDays { get; set; }

    // Prompt 105: transcode live H.265 -> H.264. Null = tidak diubah (UPDATE) / mati (CREATE).
    public bool? TranscodeH264 { get; set; }

    public bool HasCredential => !string.IsNullOrWhiteSpace(RtspUser) || !string.IsNullOrEmpty(RtspSecret);

    // Jangan sampai kode ikut tercetak kalau objek ini tidak sengaja di-log.
    public override string ToString() => $"CctvCameraSaveRequest {{ Name = {Name}, MtxPath = {MtxPath}, Kode = {(string.IsNullOrEmpty(RtspSecret) ? "-" : "***")} }}";
}

// Prompt 101: ringkasan "Impor kode dari server rekaman". TIDAK memuat user maupun kode.
public class CctvImportResultDto
{
    public int Imported { get; set; }
    public List<CctvImportSkipDto> Skipped { get; set; } = new();
    public List<CctvImportIpChangeDto> IpChanges { get; set; } = new();
}

public class CctvImportSkipDto
{
    public string Name { get; set; } = string.Empty;
    public string MtxPath { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;   // lihat CctvImportSkipReason
}

public static class CctvImportSkipReason
{
    public const string PathTidakAda = "Path tidak ada di server rekaman";
    public const string PolaTidakDidukung = "Pola source tidak didukung";
    public const string SudahPunyaKode = "Sudah punya kode";
    public const string GagalDibaca = "Server rekaman menolak / gagal dibaca";
    public const string GagalDisimpan = "Gagal disimpan ke database";
}

public class CctvImportIpChangeDto
{
    public string Name { get; set; } = string.Empty;
    public string MtxPath { get; set; } = string.Empty;
    public string? OldIp { get; set; }
    public string NewIp { get; set; } = string.Empty;
}

public class CctvCameraLinksRequest
{
    public List<int> ResourceIds { get; set; } = new();
    public List<int> DivisionIds { get; set; } = new();
}

public class CctvLookupItemDto
{
    public string Kind { get; set; } = string.Empty;   // RESOURCE | DIVISION
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? GroupName { get; set; }             // nama divisi untuk RESOURCE
}

// Prompt 94: kamera untuk sebuah transaksi (cctv.SIS_Camera_ForEvent).
public class CctvEventCameraDto
{
    public int CameraId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Area { get; set; }
    public string MtxPath { get; set; } = string.Empty;
    public string MatchedBy { get; set; } = string.Empty;   // RESOURCE | DIVISION | AREA
    // Prompt 102: null = kamera biasa
    public CctvFisheyeConfig? Fisheye { get; set; }
}

public class CctvForEventResponse
{
    public List<CctvEventCameraDto> Cameras { get; set; } = new();   // tertaut resource / divisi
    public List<CctvEventCameraDto> Others { get; set; } = new();    // kamera lain di area yang sama
}

public class CctvSyncResultDto
{
    public bool Reachable { get; set; }
    public int PathCount { get; set; }
    public int Added { get; set; }
}
