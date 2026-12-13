using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PcInfo.Core.DiskUsage;

namespace PcInfo.Platform;

/// <summary>
/// Быстрый скан целого диска NTFS чтением главной таблицы файлов (как WizTree): только с правами администратора и
/// только для корня диска; том открывается на чтение, ничего не пишется. Не NTFS, нет прав, ошибка чтения - null
/// (окно сканирует обычным обходом).
/// </summary>
public static class MftScanner
{
    private const uint GENERIC_READ = 0x80000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    private const uint FSCTL_GET_NTFS_VOLUME_DATA = 0x00090064;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

    public static bool Applies(string root, bool admin)
    {
        if (!admin || root.Length is < 2 or > 3 || root[1] != ':') return false;
        try { return string.Equals(new DriveInfo(root[..2]).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    public static ScanResult? TryScan(string root, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var vol = CreateFile(@"\\.\" + root[..2], GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (vol.IsInvalid) return null;
        var vd = new byte[128];
        if (!DeviceIoControl(vol, FSCTL_GET_NTFS_VOLUME_DATA, IntPtr.Zero, 0, vd, vd.Length, out _, IntPtr.Zero)) return null;
        // NTFS_VOLUME_DATA_BUFFER: BytesPerSector@40, BytesPerCluster@44, BytesPerFileRecordSegment@48, MftValidDataLength@56, MftStartLcn@64
        var bytesPerSector = BinaryPrimitives.ReadInt32LittleEndian(vd.AsSpan(40));
        var bytesPerCluster = BinaryPrimitives.ReadInt32LittleEndian(vd.AsSpan(44));
        var recSize = BinaryPrimitives.ReadInt32LittleEndian(vd.AsSpan(48));
        var mftValid = BinaryPrimitives.ReadInt64LittleEndian(vd.AsSpan(56));
        var mftStart = BinaryPrimitives.ReadInt64LittleEndian(vd.AsSpan(64));
        if (recSize is < 512 or > 4096 || bytesPerCluster <= 0 || bytesPerSector <= 0) return null;
        using var fs = new FileStream(vol, FileAccess.Read, 0, false);
        var rec0 = new byte[recSize];
        fs.Position = mftStart * bytesPerCluster;
        if (fs.Read(rec0, 0, recSize) != recSize || !MftParser.ApplyFixups(rec0, bytesPerSector)) return null;
        var runs = MftParser.DataRuns(rec0);
        if (runs is null || runs.Count == 0) return null;
        var records = new List<MftRecord>((int)Math.Min(int.MaxValue, mftValid / recSize));
        long index = 0, files = 0;
        var chunk = new byte[recSize * 1024]; // 1 МБ за чтение
        var lastReport = 0L;
        foreach (var run in runs)
        {
            if (run.Lcn is not { } lcn) { index += run.Length * bytesPerCluster / recSize; continue; }
            var left = Math.Min(run.Length * bytesPerCluster, mftValid - index * recSize);
            fs.Position = lcn * bytesPerCluster;
            while (left > 0)
            {
                ct.ThrowIfCancellationRequested();
                var want = (int)Math.Min(chunk.Length, left);
                var got = 0;
                while (got < want) { var n = fs.Read(chunk, got, want - got); if (n <= 0) break; got += n; }
                if (got < recSize) break;
                for (var off = 0; off + recSize <= got; off += recSize, index++)
                {
                    var span = chunk.AsSpan(off, recSize);
                    if (!MftParser.ApplyFixups(span, bytesPerSector)) continue;
                    if (MftParser.Parse(span, index) is { InUse: true } r)
                    {
                        records.Add(r);
                        if (!r.IsDir) files++;
                    }
                }
                left -= got;
                if (progress is not null && sw.ElapsedMilliseconds - lastReport > 200)
                {
                    lastReport = sw.ElapsedMilliseconds;
                    progress.Report(new ScanProgress(files, 0, root));
                }
                if (got < want) break;
            }
            if (index * recSize >= mftValid) break;
        }
        var tree = MftParser.Build(records, root.Length == 2 ? root + "\\" : root);
        progress?.Report(new ScanProgress(tree.Files, tree.Size, root));
        return new ScanResult(tree, 0, sw.Elapsed.TotalSeconds);
    }
}
