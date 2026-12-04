namespace Biyom;

internal sealed class DownloadPreparation<T> : IDisposable where T : class
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly long expiresAt;
    private readonly Task<T?> preparation;

    internal DownloadPreparation(Func<CancellationToken, Task<T?>> prepare, long expiresAt)
    {
        this.expiresAt = expiresAt;
        preparation = prepare(cancellation.Token);
    }

    internal bool IsRunning => !preparation.IsCompleted;

    internal async Task<T?> TakeAsync(CancellationToken token) =>
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() <= expiresAt ? await preparation.WaitAsync(token) : null;

    public void Dispose()
    {
        cancellation.Cancel();
        _ = DisposeAfterPreparationAsync();
    }

    private async Task DisposeAfterPreparationAsync()
    {
        try { await preparation.ConfigureAwait(false); }
        finally { cancellation.Dispose(); }
    }
}
