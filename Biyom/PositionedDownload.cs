using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Biyom;

internal sealed class PositionedDownload : IDisposable
{
    private const int DigestSize = 32;
    private const int RecordSize = 1 + DigestSize;
    private readonly SafeFileHandle data;
    private readonly SafeFileHandle receipts;
    private readonly byte[] saved;
    private readonly byte[] readBuffer = new byte[64 * 1024];
    private readonly long fileLength;

    internal PositionedDownload(DownloadJob job, int blockCount)
    {
        string path = job.PartPath;
        EnsureRegularFile(path);
        if (OperatingSystem.IsWindows() && !File.Exists(path))
        {
            using var file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            // File systems without sparse support keep the same layout with normal allocation.
            _ = DeviceIoControl(file, 0x000900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
        }

        data = File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        try
        {
            fileLength = RandomAccess.GetLength(data);
            string receiptPath = DownloadStorage.BlockReceiptPath(job);
            saved = ReadReceipts(job, blockCount);
            receipts = File.OpenHandle(receiptPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read,
                FileOptions.RandomAccess);
        }
        catch
        {
            data.Dispose();
            throw;
        }
    }

    internal static byte[] ReadReceipts(DownloadJob job, int blockCount)
    {
        string path = DownloadStorage.BlockReceiptPath(job);
        EnsureRegularFile(path);
        if (!File.Exists(path)) return [];
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var records = new byte[(int)Math.Min(file.Length, blockCount * RecordSize)];
        file.ReadExactly(records);
        return records;
    }

    internal static bool HasReceipt(byte[] records, int index)
    {
        int offset = index * RecordSize;
        return offset + RecordSize <= records.Length && records[offset] == 1;
    }

    internal async Task<bool> IsValidBlockAsync(int index, long offset, long length, CancellationToken token)
    {
        if (!HasReceipt(saved, index) || offset + length > fileLength) return false;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (length > 0)
        {
            int read = await RandomAccess.ReadAsync(data, readBuffer.AsMemory(0, (int)Math.Min(length, readBuffer.Length)), offset, token);
            if (read == 0) return false;
            hash.AppendData(readBuffer, 0, read);
            offset += read;
            length -= read;
        }
        return hash.GetHashAndReset().AsSpan().SequenceEqual(saved.AsSpan(index * RecordSize + 1, DigestSize));
    }

    internal ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, long offset, CancellationToken token) =>
        RandomAccess.WriteAsync(data, bytes, offset, token);

    internal void Commit(int index, ReadOnlySpan<byte> hash)
    {
        // A receipt may survive a crash only after the bytes it describes were flushed.
        RandomAccess.FlushToDisk(data);
        Span<byte> record = stackalloc byte[RecordSize];
        record[0] = 1;
        hash.CopyTo(record[1..]);
        RandomAccess.Write(receipts, record, index * RecordSize);
        RandomAccess.FlushToDisk(receipts);
    }

    internal void Finish(long total)
    {
        RandomAccess.SetLength(data, total);
        RandomAccess.FlushToDisk(data);
    }

    private static void EnsureRegularFile(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Geçici indirme dosyası bir dosya sistemi bağlantısı.");
        }
        catch (FileNotFoundException) { }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, uint inputSize,
        IntPtr output, uint outputSize, out uint returnedBytes, IntPtr overlapped);

    public void Dispose()
    {
        receipts.Dispose();
        data.Dispose();
    }
}
