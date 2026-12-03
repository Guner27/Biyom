namespace Biyom.Bridge;

public sealed record BrowserImageChunk(byte[] Data);

public static class BrowserImage
{
    public const int MaxBytes = 16 * 1024 * 1024;
    public const int ChunkBytes = 32 * 1024;

    public static bool IsMime(string? mime) =>
        mime is { Length: > 6 and <= 128 } && mime.StartsWith("image/", StringComparison.Ordinal) &&
        mime[6..].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.' or '_');

    public static async Task RelayAsync(Stream nativeInput, Stream pipe, int length, CancellationToken token)
    {
        while (length > 0)
        {
            int expected = Math.Min(length, ChunkBytes);
            var chunk = await Protocol.ReadAsync<BrowserImageChunk>(nativeInput, token);
            if (chunk.Data?.Length != expected) throw new InvalidDataException("Tarayıcı görselinin bir parçası eksik.");
            await pipe.WriteAsync(chunk.Data, token);
            length -= expected;
        }
        await pipe.FlushAsync(token);
    }

    public static async Task ReceiveAsync(Stream pipe, Stream destination, int length, CancellationToken token)
    {
        var buffer = new byte[Math.Min(length, ChunkBytes)];
        while (length > 0)
        {
            var chunk = buffer.AsMemory(0, Math.Min(length, buffer.Length));
            await pipe.ReadExactlyAsync(chunk, token);
            await destination.WriteAsync(chunk, token);
            length -= chunk.Length;
        }
    }
}
