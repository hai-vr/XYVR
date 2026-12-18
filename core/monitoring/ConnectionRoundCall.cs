using System.Collections.Concurrent;

namespace XYVR.Core;

/// For services which tell us about contacts in separate messages after connecting: notes who was heard of,
/// and reports them once they had the time to arrive.
public class ConnectionRoundCall
{
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(30);

    private sealed class Round
    {
        public readonly ConcurrentDictionary<string, bool> heard = new();
        public readonly CancellationTokenSource cancellation = new();
        public volatile bool answered;
    }

    private Round? _round;

    /// Call this before asking the service for the contacts. It does not need to be awaited.
    /// Nothing is reported if the service did not answer at all, as that says nothing about the contacts.
    public async Task Start(Func<IReadOnlySet<string>, Task> report, TimeSpan? wait = null)
    {
        var round = new Round();
        Interlocked.Exchange(ref _round, round)?.cancellation.Cancel();

        try
        {
            await Task.Delay(wait ?? DefaultWait, round.cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (round.answered) await report(round.heard.Keys.ToHashSet());
    }

    /// The service sent news of contacts, even if it was to say that there are none.
    public void Answered()
    {
        if (_round is { } round) round.answered = true;
    }

    public void Heard(string inAppIdentifier)
    {
        if (_round is not { } round) return;
        round.heard[inAppIdentifier] = true;
        round.answered = true;
    }

    public void Cancel() => Interlocked.Exchange(ref _round, null)?.cancellation.Cancel();
}
