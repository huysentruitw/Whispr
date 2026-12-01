namespace Whispr.Transport;

/// <summary>
/// Runs the work of a session one at a time, in the order it was queued, while different sessions run in parallel.
/// Used by transports without native support for sessions.
/// </summary>
public sealed class SessionSequencer
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Session> _sessions = [];

    /// <summary>
    /// Queues work for a session, which starts when the work queued before it for the same session has finished,
    /// even when that work failed.
    /// </summary>
    /// <param name="sessionId">The session ID.</param>
    /// <param name="work">The work to run.</param>
    /// <returns>A task that completes when the work has finished.</returns>
    public Task Enqueue(string sessionId, Func<Task> work)
    {
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                _sessions[sessionId] = session = new Session();

            session.PendingCount++;
            session.Tail = Run(sessionId, session, session.Tail, work);
            return session.Tail;
        }
    }

    private async Task Run(string sessionId, Session session, Task previous, Func<Task> work)
    {
        // Yields, so the work never runs inside the lock of Enqueue
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);

        try
        {
            await work();
        }
        finally
        {
            lock (_lock)
            {
                if (--session.PendingCount == 0)
                    _sessions.Remove(sessionId);
            }
        }
    }

    private sealed class Session
    {
        public Task Tail { get; set; } = Task.CompletedTask;

        public int PendingCount { get; set; }
    }
}
