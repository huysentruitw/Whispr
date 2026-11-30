using System.Collections.Concurrent;
using System.Diagnostics;

namespace Whispr.IntegrationTests.TestInfrastructure.Handlers;

[RequiresSession]
internal sealed class PerchHandler : IMessageHandler<PerchTaken>
{
    private static readonly ConcurrentDictionary<string, SessionRecord> Sessions = [];
    private static readonly ConcurrentDictionary<string, int> Attempts = [];

    private static int _sessionlessCount;

    public async ValueTask Handle(Envelope<PerchTaken> envelope, CancellationToken cancellationToken)
    {
        if (envelope.SessionId is null)
        {
            Interlocked.Increment(ref _sessionlessCount);
            return;
        }

        var session = Sessions.GetOrAdd(envelope.SessionId, _ => new SessionRecord());
        var inFlight = Interlocked.Increment(ref session.InFlight);
        InterlockedMax(ref session.MaxInFlight, inFlight);
        var start = Stopwatch.GetTimestamp();

        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);

            var attempt = Attempts.AddOrUpdate(envelope.MessageId, 1, (_, count) => count + 1);
            var succeeded = attempt > envelope.Message.Failures;

            lock (session)
            {
                session.Log.Add(succeeded ? $"{envelope.Message.Sequence}" : $"{envelope.Message.Sequence}!");

                if (succeeded)
                    session.HandledAtUtc[envelope.Message.Sequence] = DateTime.UtcNow;
            }

            if (!succeeded)
                throw new InvalidOperationException($"Failing attempt {attempt} of message {envelope.Message.Sequence}");
        }
        finally
        {
            var end = Stopwatch.GetTimestamp();
            lock (session)
                session.Intervals.Add((start, end));

            Interlocked.Decrement(ref session.InFlight);
        }
    }

    public static int GetSessionlessCount()
        => Volatile.Read(ref _sessionlessCount);

    public static async Task<bool> WaitForHandled(string sessionId, int count, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            while (GetHandledSequences(sessionId).Length < count)
                await Task.Delay(TimeSpan.FromMilliseconds(10), cts.Token);

            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public static string[] GetLog(string sessionId)
    {
        if (!Sessions.TryGetValue(sessionId, out var session))
            return [];

        lock (session)
            return [.. session.Log];
    }

    public static int[] GetHandledSequences(string sessionId)
        => [.. GetLog(sessionId).Where(entry => !entry.EndsWith('!')).Select(int.Parse)];

    public static int GetMaxInFlight(string sessionId)
        => Sessions.TryGetValue(sessionId, out var session) ? Volatile.Read(ref session.MaxInFlight) : 0;

    public static (long Start, long End)[] GetIntervals(string sessionId)
    {
        if (!Sessions.TryGetValue(sessionId, out var session))
            return [];

        lock (session)
            return [.. session.Intervals];
    }

    public static DateTime? GetHandledAtUtc(string sessionId, int sequence)
    {
        if (!Sessions.TryGetValue(sessionId, out var session))
            return null;

        lock (session)
            return session.HandledAtUtc.TryGetValue(sequence, out var handledAtUtc) ? handledAtUtc : null;
    }

    private static void InterlockedMax(ref int location, int value)
    {
        int current;
        do
        {
            current = Volatile.Read(ref location);
            if (current >= value)
                return;
        }
        while (Interlocked.CompareExchange(ref location, value, current) != current);
    }

    private sealed class SessionRecord
    {
        public int InFlight;
        public int MaxInFlight;

        public List<string> Log { get; } = [];

        public List<(long Start, long End)> Intervals { get; } = [];

        public Dictionary<int, DateTime> HandledAtUtc { get; } = [];
    }
}
