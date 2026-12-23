namespace SnapDo.Core.Sync;

public enum SyncFailure
{
    /// <summary>Token missing or rejected: stop syncing until the user reconnects.</summary>
    Unauthorized,
    /// <summary>Too many requests: stop this run and try again later.</summary>
    RateLimited,
    /// <summary>No network or the service is down: try again later.</summary>
    Unavailable,
    /// <summary>The remote task doesn't exist (deleted in the service).</summary>
    NotFound,
    /// <summary>The service rejected this one request; other tasks can continue.</summary>
    Rejected,
}

public sealed class SyncException(SyncFailure failure, string message, Exception? inner = null, TimeSpan? retryAfter = null)
    : Exception(message, inner)
{
    public SyncFailure Failure { get; } = failure;

    /// <summary>How long the service asked us to wait before trying again, if it said.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>True when the whole sync run should stop, not just this task.</summary>
    public bool StopsRun => Failure is SyncFailure.Unauthorized or SyncFailure.RateLimited or SyncFailure.Unavailable;
}
