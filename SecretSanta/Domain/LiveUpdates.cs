using System.Threading.Channels;

namespace SecretSanta.Domain;

// Only signal a change. Each Blazor circuit re-reads its own authorized data.
public sealed class LiveUpdates(ILogger<LiveUpdates> logger)
{
    private event Action<string?>? Changed;
    internal void DirectoryChanged() => Changed?.Invoke(null);
    internal void MatchChanged(string uid) => Changed?.Invoke(uid);

    public async Task Watch(string? eventId, Func<Task> refresh, CancellationToken token)
    {
        // A batch of invites or deliveries needs one refresh, not a queue of queries.
        var queue = Channel.CreateBounded<bool>(1);
        void Notify(string? uid)
        {
            if (uid == null || uid == eventId) queue.Writer.TryWrite(true);
        }

        Changed += Notify;
        try
        {
            while (await queue.Reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                await Task.Delay(200, token);
                if (!queue.Reader.TryRead(out _)) continue;
                try { await refresh(); }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) break;
                    logger.LogWarning("Could not refresh live bot data ({Type})", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { Changed -= Notify; }
    }
}
