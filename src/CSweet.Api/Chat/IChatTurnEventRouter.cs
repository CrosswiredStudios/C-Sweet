using System.Threading.Channels;
using CSweet.Contracts.Core;

namespace CSweet.Api.Chat;

public interface IChatTurnEventRouter
{
    ChannelReader<ChatTurnTraceEventResponse> Subscribe(Guid turnId);
    void Unsubscribe(Guid turnId, ChannelReader<ChatTurnTraceEventResponse> reader);
    void Publish(ChatTurnTraceEventResponse traceEvent);
    void Complete(Guid turnId);
}

public sealed class ChatTurnEventRouter : IChatTurnEventRouter
{
    private readonly Dictionary<Guid, List<Channel<ChatTurnTraceEventResponse>>> _channels = new();

    public ChannelReader<ChatTurnTraceEventResponse> Subscribe(Guid turnId)
    {
        lock (_channels)
        {
            var channel = Channel.CreateBounded<ChatTurnTraceEventResponse>(32);
            if (!_channels.TryGetValue(turnId, out var readers)) _channels[turnId] = readers = [];
            readers.Add(channel);
            return channel.Reader;
        }
    }

    public void Unsubscribe(Guid turnId, ChannelReader<ChatTurnTraceEventResponse> reader)
    {
        lock (_channels)
        {
            if (!_channels.TryGetValue(turnId, out var readers)) return;
            readers.RemoveAll(x => x.Reader == reader);
            if (readers.Count == 0) _channels.Remove(turnId);
        }
    }

    public void Publish(ChatTurnTraceEventResponse traceEvent)
    {
        lock (_channels)
        {
            if (!_channels.TryGetValue(traceEvent.ChatTurnId, out var readers)) return;
            // A slow subscriber reconnects using its own cursor and the durable snapshot.
            foreach (var channel in readers.ToArray())
                if (!channel.Writer.TryWrite(traceEvent))
                {
                    channel.Writer.TryComplete();
                    readers.Remove(channel);
                }
        }
    }

    public void Complete(Guid turnId)
    {
        lock (_channels)
            if (_channels.Remove(turnId, out var readers))
                foreach (var channel in readers) channel.Writer.TryComplete();
    }
}
