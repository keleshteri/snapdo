using System.Threading.Channels;

namespace SnapDo.App.Voice;

/// <summary>Runs work items one at a time, in order, on one background thread (tinyasr objects aren't thread-safe).</summary>
internal sealed class SerialWorker : IDisposable
{
    private readonly Channel<Action> _queue = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Thread _thread;

    public SerialWorker(string name)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.Start();
    }

    private void Run()
    {
        while (_queue.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            while (_queue.Reader.TryRead(out var work))
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    Core.Log.Error("Voice worker", ex);
                }
            }
        }
    }

    /// <summary>Queues work without waiting (errors are logged).</summary>
    public void Post(Action work) => _queue.Writer.TryWrite(work);

    /// <summary>Queues work and returns its result (or its exception).</summary>
    public Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_queue.Writer.TryWrite(() =>
            {
                try
                {
                    done.SetResult(work());
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
            }))
        {
            done.SetException(new ObjectDisposedException(nameof(SerialWorker)));
        }
        return done.Task;
    }

    public Task Run(Action work) => Run(() =>
    {
        work();
        return true;
    });

    public void Dispose() => _queue.Writer.TryComplete();
}
