using System.IO;
using System.IO.Pipes;
using System.Windows.Threading;
using SnapDo.Core;
using SnapDo.Core.Browser;

namespace SnapDo.App.Browser;

/// <summary>
/// Listens on <see cref="CapturePipe"/> for captures from the browser host and hands them to the UI thread.
/// Only processes of the same Windows user can connect.
/// </summary>
internal sealed class CaptureServer : IDisposable
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    private readonly Dispatcher _dispatcher;
    private readonly Func<BrowserCapture, BrowserReply> _handle;
    private readonly CancellationTokenSource _stop = new();

    public CaptureServer(Dispatcher dispatcher, Func<BrowserCapture, BrowserReply> handle)
    {
        _dispatcher = dispatcher;
        _handle = handle;
        _ = Task.Run(ListenAsync);
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(CapturePipe.Name, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                // Serve this one while the loop opens the next instance for the next caller.
                _ = ServeAsync(pipe);
                pipe = null;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Log.Error("Browser capture pipe", ex);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), _stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using var _ = pipe;
        try
        {
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(ReadTimeout);

            var line = await reader.ReadLineAsync(timeout.Token);
            if (line is null || line.Length > NativeMessaging.MaxIncomingBytes)
            {
                return;
            }
            var reply = BrowserCapture.Parse(line) is { } capture
                ? await _dispatcher.InvokeAsync(() => _handle(capture))
                : new BrowserReply(false, "SnapDo didn't understand the message.");
            await writer.WriteLineAsync(reply.ToJson());
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // The caller went away or took too long.
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
