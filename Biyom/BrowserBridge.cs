using Biyom.Bridge;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace Biyom;

public sealed class BrowserBridge : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;
    public BrowserBridge(Func<BrowserRequest, CancellationToken, Task<BridgeReply>> handle)
        => worker = Task.Run(() => ListenAsync(handle));

    private async Task ListenAsync(Func<BrowserRequest, CancellationToken, Task<BridgeReply>> handle)
    {
        using var clients = new SemaphoreSlim(4);
        var handlers = new List<Task>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                handlers.RemoveAll(task => task.IsCompleted);
                await clients.WaitAsync(stop.Token);
                var pipe = new NamedPipeServerStream(Protocol.PipeName, PipeDirection.InOut, 4,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await pipe.WaitForConnectionAsync(stop.Token);
                    handlers.Add(HandleAsync(pipe, handle, clients));
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                {
                    pipe.Dispose();
                    clients.Release();
                    if (!stop.IsCancellationRequested) await Task.Delay(100, stop.Token);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { await Task.WhenAll(handlers); }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, Func<BrowserRequest, CancellationToken, Task<BridgeReply>> handle,
        SemaphoreSlim clients)
    {
        try
        {
            await using (pipe)
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(72));
                BridgeReply reply;
                try
                {
                    var request = await Protocol.ReadAsync<BrowserRequest>(pipe, timeout.Token);
                    Protocol.Validate(request);
                    if (Protocol.WaitsForDownloadConfirmation(request.Action))
                        timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    reply = await handle(request, timeout.Token);
                }
                catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidDataException or UnauthorizedAccessException or IOException)
                { reply = new(false, ex.Message); }
                await Protocol.WriteAsync(pipe, reply, timeout.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        finally { clients.Release(); }
    }

    public void Dispose() => stop.Cancel();
}
