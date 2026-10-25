using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PcInfo.Core.Bench;

namespace PcInfo.Platform;

/// <summary>
/// Файл теста диска без кэша Windows: FILE_FLAG_NO_BUFFERING + WRITE_THROUGH. Такому
/// файлу нужен буфер, выровненный по сектору (берём 4096), и смещения, кратные ему.
/// </summary>
public sealed class BenchFileSystem : IBenchFileSystem
{
    private const FileOptions NoBuffering = (FileOptions)0x20000000;

    public IBenchFile Create(string path, long length)
    {
        var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            NoBuffering | FileOptions.WriteThrough, preallocationSize: length);
        return new UnbufferedFile(handle, path);
    }

    public void Delete(string path) => File.Delete(path);

    public bool Exists(string path) => File.Exists(path);

    public long? FreeSpace(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return root is null ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return null; }
    }

    private sealed unsafe class UnbufferedFile(SafeFileHandle handle, string path) : IBenchFile
    {
        private const int Align = 4096;
        private void* _buffer;
        private int _size;

        public string Path { get; } = path;

        public void PrepareBuffer(int size, int seed)
        {
            Free();
            var rounded = (size + Align - 1) / Align * Align;
            _buffer = NativeMemory.AlignedAlloc((nuint)rounded, Align);
            _size = rounded;
            var span = new Span<byte>(_buffer, rounded);
            new Random(seed).NextBytes(span);
        }

        public void Write(long offset, int count) =>
            RandomAccess.Write(handle, new ReadOnlySpan<byte>(_buffer, Math.Min(count, _size)), offset);

        public void Read(long offset, int count) =>
            RandomAccess.Read(handle, new Span<byte>(_buffer, Math.Min(count, _size)), offset);

        public void Flush() => FlushFileBuffers(handle);

        [DllImport("kernel32.dll")]
        private static extern bool FlushFileBuffers(SafeFileHandle h);

        private void Free()
        {
            if (_buffer is null) return;
            NativeMemory.AlignedFree(_buffer);
            _buffer = null;
        }

        public void Dispose()
        {
            handle.Dispose();
            Free();
        }
    }
}
