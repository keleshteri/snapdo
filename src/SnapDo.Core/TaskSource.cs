namespace SnapDo.Core;

/// <summary>Where a task was captured: the foreground app and, for browsers, the page URL.</summary>
public sealed record TaskSource(
    string? AppName,
    string? ProcessName,
    string? ExePath,
    string? WindowTitle,
    string? Url)
{
    /// <summary>Short human label, e.g. "Slack · #design (Acme)".</summary>
    public string Label => SourceContext.Describe(this);

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(AppName) && string.IsNullOrWhiteSpace(ProcessName) &&
        string.IsNullOrWhiteSpace(WindowTitle) && string.IsNullOrWhiteSpace(Url);
}
