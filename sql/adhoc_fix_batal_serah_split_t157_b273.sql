/* =============================================================
   ADHOC -- Rapikan 2 bundle yang rusak karena "Batal Serah" pada kiriman
   hasil PEMECAHAN (Prompt 82) (2026-12-01).

   Akar masalah: SIS_WorkflowLog_Manage CANCEL_HANDOVER hanya men-soft-delete
   baris Kirim. Baris Hilang, missing_qty, bundle anak, dan bundles.qty dari
   pemecahan yang sama TIDAK ikut dibatalkan -> Sigma qty_delta <> bundles.qty.
   (Perbaikan SP-nya di luar script ini.)

   1. T157 (B26-009071, PO 755.AGS.2611, step Sew + QC)
      Kirim 01/12 10:58: Masuk 50 = OK 5 + anak Reject 1 (T157-1) + Hilang 44.
      Hilang 44 salah input -- sebenarnya OK 49. Kirim lalu di-Batal Serah 13:39.
      Perbaikan = kiriman dikembalikan seolah diinput benar:
        - log Kirim 51205 dihidupkan lagi: qty_ok 49, qty_delta -1, qty_after 49
          (received_at/penerima ke Trim tetap seperti semula, 10:58)
        - log Hilang 51206 di-soft-delete
        - bundles 16434: qty 49, missing_qty 0, needs_reprint 1
        - anak T157-1 (Reject 1) & bundle_splits 11579 (Masuk 50) TIDAK diubah:
          50 = 49 + 1 + 0
      SYARAT: T157 belum dikirim ulang dan belum diproses step setelah Sew + QC.

   2. B273 (B26-007747, PO 543.AGS.2609)
      Kirim 18/11 13:56: Masuk 52 = OK 48 + anak Reject 4. Di-Batal Serah 14:09,
      lalu dikirim ulang 14:10 dengan OK 48 (log 45770) -- tapi qty_delta-nya 0
      karena bundles.qty sudah 48. Pengurangan -4 (lahirnya anak) ikut hilang
      bersama baris Kirim yang dibatalkan.
      Perbaikan: log 45770 qty_delta 0 -> -4. Tidak ada yang lain berubah.

   Cara pakai:
     1. Jalankan apa adanya (@DryRun = 1): semua perubahan dijalankan lalu
        di-ROLLBACK, hasil cek sebelum/sesudah ditampilkan.
     2. Kalau hasil cek "OK", isi @UserId, ganti @DryRun = 0, jalankan lagi.
   Aman dijalankan ulang: bagian yang sudah diterapkan dilewati.
   ============================================================= */

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @DryRun BIT = 1;     -- 1 preview (rollback) | 0 eksekusi
DECLARE @UserId INT = NULL;  -- WAJIB saat eksekusi: dbo.Users.Id pelaksana

IF @DryRun = 0 AND (@UserId IS NULL OR NOT EXISTS (SELECT 1 FROM users WHERE id = @UserId))
BEGIN
    RAISERROR('Isi @UserId dengan user yang valid sebelum eksekusi.', 16, 1);
    RETURN;
END
DECLARE @Actor INT = ISNULL(@UserId, 1);   -- dry run: placeholder, toh di-rollback

DECLARE @Now DATETIME2 = SYSDATETIME();

-- ---------- KONDISI SEBELUM ----------
PRINT '=== SEBELUM ===';
SELECT b.bundle_id, b.serial, b.qty, b.missing_qty, b.[status], b.needs_reprint,
       ISNULL((SELECT SUM(l.qty_delta) FROM article_workflow_logs l
               WHERE l.bundle_id = b.bundle_id AND l.deleted_at IS NULL), 0) AS sum_delta_hidup
FROM bundles b
WHERE b.bundle_id IN (16434, 16601, 14296, 14826)
ORDER BY b.bundle_id;

BEGIN TRAN;

-- =============================================================
-- 1. T157
-- =============================================================
IF EXISTS (SELECT 1 FROM article_workflow_logs WHERE workflow_log_id = 51205
           AND deleted_at IS NULL AND qty_after = 49)
BEGIN
    PRINT 'T157: sudah diterapkan, dilewati.';
END
ELSE
BEGIN
    DECLARE @T157Ok BIT = 1, @T157Why VARCHAR(200) = NULL;

    IF NOT EXISTS (SELECT 1 FROM bundles WHERE bundle_id = 16434 AND serial = 'B26-009071'
                   AND qty = 5 AND missing_qty = 44 AND deleted_at IS NULL)
        SELECT @T157Ok = 0, @T157Why = 'bundles 16434 tidak lagi qty 5 / missing 44';
    ELSE IF NOT EXISTS (SELECT 1 FROM article_workflow_logs WHERE workflow_log_id = 51205
                        AND bundle_id = 16434 AND log_kind = 'Kirim' AND split_id = 11579
                        AND deleted_at IS NOT NULL AND delete_reason = 'Batal serah (stasiun)'
                        AND lock_id IS NULL)
        SELECT @T157Ok = 0, @T157Why = 'log Kirim 51205 tidak dalam kondisi batal serah / sudah di-lock';
    ELSE IF NOT EXISTS (SELECT 1 FROM article_workflow_logs WHERE workflow_log_id = 51206
                        AND bundle_id = 16434 AND log_kind = 'Hilang' AND split_id = 11579
                        AND deleted_at IS NULL AND lock_id IS NULL)
        SELECT @T157Ok = 0, @T157Why = 'log Hilang 51206 tidak hidup / sudah di-lock';
    -- tidak boleh ada kiriman/log lain di T157 setelah Creation (dikirim ulang / diproses lanjut)
    ELSE IF EXISTS (SELECT 1 FROM article_workflow_logs WHERE bundle_id = 16434
                    AND deleted_at IS NULL AND workflow_log_id NOT IN (50815, 51206))
        SELECT @T157Ok = 0, @T157Why = 'T157 sudah punya log lain (dikirim ulang?) -- cek manual';

    IF @T157Ok = 0
    BEGIN
        ROLLBACK;
        RAISERROR('T157 DIBATALKAN: %s.', 16, 1, @T157Why);
        RETURN;
    END

    UPDATE article_workflow_logs
    SET deleted_at = NULL, deleted_by = NULL, delete_reason = NULL,
        qty_ok = 49, qty_delta = -1, qty_after = 49,
        updated_at = @Now, updated_by = @Actor
    WHERE workflow_log_id = 51205;

    UPDATE article_workflow_logs
    SET deleted_at = @Now, deleted_by = @Actor,
        delete_reason = 'Koreksi: salah input hilang 44, sebenarnya OK 49 (adhoc)'
    WHERE workflow_log_id = 51206;

    UPDATE bundles
    SET qty = 49, missing_qty = 0, needs_reprint = 1,
        updated_at = @Now, updated_by = @Actor
    WHERE bundle_id = 16434;

    PRINT 'T157: diterapkan.';
END

-- =============================================================
-- 2. B273
-- =============================================================
IF EXISTS (SELECT 1 FROM article_workflow_logs WHERE workflow_log_id = 45770
           AND deleted_at IS NULL AND qty_delta = -4)
BEGIN
    PRINT 'B273: sudah diterapkan, dilewati.';
END
ELSE
BEGIN
    IF NOT EXISTS (SELECT 1 FROM article_workflow_logs WHERE workflow_log_id = 45770
                   AND bundle_id = 14296 AND log_kind = 'Kirim' AND split_id = 8056
                   AND qty_delta = 0 AND qty_after = 48 AND deleted_at IS NULL AND lock_id IS NULL)
       OR NOT EXISTS (SELECT 1 FROM article_workflow_logs WHERE workflow_log_id = 45766
                      AND bundle_id = 14296 AND qty_delta = -4 AND deleted_at IS NOT NULL
                      AND delete_reason = 'Batal serah (stasiun)')
       OR NOT EXISTS (SELECT 1 FROM bundles WHERE bundle_id = 14296 AND serial = 'B26-007747'
                      AND qty = 48 AND deleted_at IS NULL)
    BEGIN
        ROLLBACK;
        RAISERROR('B273 DIBATALKAN: kondisi log 45770/45766 atau bundles 14296 sudah berubah / di-lock -- cek manual.', 16, 1);
        RETURN;
    END

    UPDATE article_workflow_logs
    SET qty_delta = -4, updated_at = @Now, updated_by = @Actor
    WHERE workflow_log_id = 45770;

    PRINT 'B273: diterapkan.';
END

-- ---------- CEK SESUDAH ----------
PRINT '=== SESUDAH ===';
SELECT b.bundle_id, b.serial, b.qty, b.missing_qty, b.[status], b.needs_reprint,
       s.sum_delta_hidup,
       CASE WHEN s.sum_delta_hidup = b.qty THEN 'OK' ELSE 'TIDAK COCOK' END AS cek_qty
FROM bundles b
CROSS APPLY (SELECT ISNULL(SUM(l.qty_delta), 0) AS sum_delta_hidup
             FROM article_workflow_logs l
             WHERE l.bundle_id = b.bundle_id AND l.deleted_at IS NULL) s
WHERE b.bundle_id IN (16434, 16601, 14296, 14826)
ORDER BY b.bundle_id;

-- Invarian pemecahan T157: Masuk = OK induk + Sigma anak + Hilang
SELECT sp.split_id, sp.source_qty_before AS Masuk, k.qty_after AS QtyOk, ch.qty AS Anak,
       b.missing_qty AS Hilang,
       CASE WHEN sp.source_qty_before = k.qty_after + ch.qty + b.missing_qty
            THEN 'OK' ELSE 'TIDAK COCOK' END AS cek_invarian
FROM bundle_splits sp
JOIN bundles b ON b.bundle_id = sp.source_bundle_id
OUTER APPLY (SELECT TOP 1 l.qty_after FROM article_workflow_logs l
             WHERE l.split_id = sp.split_id AND l.bundle_id = sp.source_bundle_id
               AND l.log_kind = 'Kirim' AND l.deleted_at IS NULL) k
OUTER APPLY (SELECT ISNULL(SUM(r.qty), 0) AS qty FROM bundle_split_results r
             WHERE r.split_id = sp.split_id) ch
WHERE sp.split_id = 11579;

IF @DryRun = 1
BEGIN
    ROLLBACK;
    PRINT 'DRY RUN -- semua perubahan di-ROLLBACK.';
END
ELSE
BEGIN
    COMMIT;
    PRINT 'SELESAI -- perubahan disimpan.';
END
