using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using SnapDo.Core;
using SnapDo.Core.Browser;

namespace SnapDo.App.Browser;

/// <summary>
/// SnapDo.exe started by Chrome or Edge as the extension's native messaging host. No window opens:
/// each message is handed to the running SnapDo over a named pipe (starting SnapDo if needed),
/// or, failing that, saved straight to the task database.
/// </summary>
internal static class BrowserHost
{
    private static readonly TimeSpan StartWait = TimeSpan.FromSeconds(10);

    public static int Run(IReadOnlyList<string> args)
    {
        if (!NativeHostRegistration.IsAllowedCaller(args))
        {
            Log.Info($"Browser host refused a caller that isn't the SnapDo extension: {args.FirstOrDefault()}");
            return 1;
        }

        // The browser (in the foreground) started this process, so it may let SnapDo bring its popup forward.
        AllowSetForegroundWindow(AsfwAny);

        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        try
        {
            while (NativeMessaging.Read(input) is { } json)
            {
                var reply = BrowserCapture.Parse(json) is { } capture
                    ? Handle(capture)
                    : new BrowserReply(false, "SnapDo didn't understand the message.");
                NativeMessaging.Write(output, reply.ToJson());
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            Log.Error("Browser host stopped", ex);
            return 1;
        }
        return 0;
    }

    private static BrowserReply Handle(BrowserCapture capture)
    {
        if (TrySend(capture, CapturePipe.ConnectTimeout) is { } reply)
        {
            return reply;
        }

        // SnapDo isn't running: start it quietly in the tray and try again.
        if (Environment.ProcessPath is { } exe)
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe, StartupRegistration.StartupArgument) { UseShellExecute = false });
                if (TrySend(capture, StartWait) is { } afterStart)
                {
                    return afterStart;
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Log.Error("Browser host couldn't start SnapDo", ex);
            }
        }

        // Last resort: save it directly. The task list shows it next time it refreshes.
        var text = TaskText.Normalize(capture.Text);
        if (text.Length == 0)
        {
            return new BrowserReply(false, "Start SnapDo, then try again.");
        }
        try
        {
            var store = new TaskStore(AppPaths.DatabasePath);
            store.Initialize();
            store.Add(text, capture.Source());
            return new BrowserReply(true, "Saved");
        }
        catch (Exception ex)
        {
            Log.Error("Browser host couldn't save the task", ex);
            return new BrowserReply(false, "Couldn't save the task. See snapdo.log.");
        }
    }

    /// <summary>Sends a capture to the running SnapDo; null if it isn't listening.</summary>
    private static BrowserReply? TrySend(BrowserCapture capture, TimeSpan timeout)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", CapturePipe.Name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect((int)timeout.TotalMilliseconds);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, leaveOpen: true);
            writer.WriteLine(capture.ToJson());
            return reader.ReadLine() is { } line ? BrowserReply.Parse(line) : null;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private const int AsfwAny = -1;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
