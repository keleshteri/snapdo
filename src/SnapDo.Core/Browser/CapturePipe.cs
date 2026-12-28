namespace SnapDo.Core.Browser;

/// <summary>The named pipe the browser host uses to hand captures to the running SnapDo (current user only).</summary>
public static class CapturePipe
{
    public static string Name => $"SnapDo.Capture.{Environment.UserDomainName}.{Environment.UserName}";

    /// <summary>A capture is processed for at most this long before the host gives up on the running app.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
}
