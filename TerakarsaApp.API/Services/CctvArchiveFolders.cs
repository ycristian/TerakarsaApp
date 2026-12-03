namespace TerakarsaApp.API.Services;

// Prompt 103: SATU-SATUNYA tempat API menyentuh folder rekaman. Yang boleh (create_schema_cctv.sql
// aturan 7): membuat folder induk lokasi, mengganti nama folder kamera jadi folder arsip, menghapus
// folder arsip yang SUDAH KOSONG, dan membaca sisa ruang. Tidak ada method yang membaca isi, menyalin,
// memindahkan, atau menghapus FILE -- HasAnyFile hanya melihat ada/tidaknya nama file.
// Semua method tidak melempar: hasil gagal = pesan pendek (Indonesia) tanpa isi file.
public static class CctvArchiveFolders
{
    // Folder induk lokasi (dipanggil saat lokasi disimpan). Null = berhasil / sudah ada.
    public static string? EnsureRoot(string root)
    {
        try
        {
            Directory.CreateDirectory(root);
            return Directory.Exists(root) ? null : "folder tidak terbentuk";
        }
        catch (Exception ex)
        {
            return Pendek(ex);
        }
    }

    public static bool Exists(string? dir)
    {
        try { return !string.IsNullOrEmpty(dir) && Directory.Exists(dir); }
        catch { return false; }
    }

    // Ada file (di folder itu atau subfoldernya)? Null = tidak bisa dibaca (anggap berisi).
    public static bool? HasAnyFile(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any();
        }
        catch
        {
            return null;
        }
    }

    // Ganti nama folder kamera -> folder arsip (satu drive, tidak pernah menyalin). Null = berhasil.
    public static string? TryRename(string source, string target)
    {
        try
        {
            if (!Directory.Exists(source)) return "folder lama tidak ditemukan";
            if (Directory.Exists(target) || File.Exists(target)) return "folder arsip dengan nama itu sudah ada";
            if (!string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
                return "folder arsip harus di drive yang sama";

            Directory.Move(source, target);
            return null;
        }
        catch (IOException ex)
        {
            return "folder masih dipakai (" + Pendek(ex) + ")";
        }
        catch (Exception ex)
        {
            return Pendek(ex);
        }
    }

    // Hapus folder arsip HANYA kalau tidak ada satu file pun (subfolder kosong ikut dihapus, dari yang
    // paling dalam, satu per satu tanpa recursive). Null = terhapus / memang sudah tidak ada.
    public static string? TryDeleteEmptyTree(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            if (HasAnyFile(dir) != false) return "folder arsip masih berisi file";

            var subs = Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories)
                .OrderByDescending(d => d.Length)
                .ToList();
            foreach (var d in subs) Directory.Delete(d, recursive: false);
            Directory.Delete(dir, recursive: false);
            return null;
        }
        catch (Exception ex)
        {
            return Pendek(ex);
        }
    }

    // Prompt 103 Tambahan A: statistik satu folder rekaman -- HANYA nama, ukuran, dan waktu file lewat
    // enumerasi folder; isi file tidak pernah dibuka. Waktu mulai rekaman dari nama file (pola nama file
    // recordPath); nama tidak cocok -> waktu tulis terakhir file. Folder tidak ada -> Exists = false.
    public sealed record FolderStats(bool Exists, long Bytes, int Files, DateTime? Oldest, DateTime? Newest, string? Error);

    public static FolderStats Scan(string? dir, string? filePattern, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(dir)) return new(false, 0, 0, null, null, null);
        try
        {
            var root = new DirectoryInfo(dir);
            if (!root.Exists) return new(false, 0, 0, null, null, null);

            long bytes = 0;
            var files = 0;
            DateTime? oldest = null, newest = null;
            var opsi = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };

            foreach (var f in root.EnumerateFiles("*", opsi))
            {
                ct.ThrowIfCancellationRequested();
                bytes += f.Length;
                files++;

                var tulis = f.LastWriteTime;
                var mulai = !string.IsNullOrEmpty(filePattern)
                            && CctvRecordPath.TryParseSegmentTime(Path.GetRelativePath(root.FullName, f.FullName), filePattern, out var t)
                    ? t
                    : tulis;
                if (oldest is null || mulai < oldest) oldest = mulai;
                var akhir = tulis > mulai ? tulis : mulai;
                if (newest is null || akhir > newest) newest = akhir;
            }
            return new(true, bytes, files, oldest, newest, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new(false, 0, 0, null, null, Pendek(ex));
        }
    }

    // Sisa ruang drive tempat folder lokasi. Folder tidak ada / drive terkunci (BitLocker) -> tidak terjangkau.
    public static (bool Reachable, long? Total, long? Free) Space(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return (false, null, null);
            var drive = Path.GetPathRoot(root);
            if (string.IsNullOrEmpty(drive)) return (false, null, null);
            var info = new DriveInfo(drive);
            if (!info.IsReady) return (false, null, null);
            return (true, info.TotalSize, info.TotalFreeSpace);
        }
        catch
        {
            return (false, null, null);
        }
    }

    private static string Pendek(Exception ex)
    {
        var msg = $"{ex.GetType().Name}: {ex.Message}";
        return msg.Length > 250 ? msg[..250] : msg;
    }
}
