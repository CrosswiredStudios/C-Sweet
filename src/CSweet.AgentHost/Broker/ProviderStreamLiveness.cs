using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace CSweet.AgentHost.Broker;

internal sealed class ProviderSilenceException() : TimeoutException(
    "The model provider stopped sending stream updates. The incomplete response was not accepted; saved work is retained.");

/// <summary>Bound network silence, without limiting the duration of an active generation.</summary>
internal static class ProviderStreamLiveness
{
    internal static async IAsyncEnumerable<ChatResponseUpdate> ReadAsync(
        Func<CancellationToken, IAsyncEnumerable<ChatResponseUpdate>> source, TimeSpan silenceLimit,
        TimeProvider clock, [EnumeratorCancellation] CancellationToken token)
    {
        using var silence = new CancellationTokenSource(silenceLimit, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, silence.Token);
        await using var updates = source(linked.Token).GetAsyncEnumerator(linked.Token);
        while (true)
        {
            // Arm only while waiting on the provider, not while the consumer persists or processes a frame.
            silence.CancelAfter(silenceLimit);
            bool moved;
            try { moved = await updates.MoveNextAsync(); }
            catch (OperationCanceledException) when (silence.IsCancellationRequested && !token.IsCancellationRequested)
            {
                throw new ProviderSilenceException();
            }
            finally { silence.CancelAfter(Timeout.InfiniteTimeSpan); }
            if (!moved) yield break;
            // Await cancellation before disposing/releasing capacity. Never abandon MoveNext and dispatch
            // another request while the old transport can still deliver an answer or execute tools.
            token.ThrowIfCancellationRequested();
            if (silence.IsCancellationRequested) throw new ProviderSilenceException();
            yield return updates.Current;
        }
    }
}
