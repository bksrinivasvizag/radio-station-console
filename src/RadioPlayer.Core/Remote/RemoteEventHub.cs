using System.Collections.Concurrent;
using System.Threading.Channels;

namespace RadioPlayer.Core.Remote;

/// <summary>The open /api/events connections. Each one has a small queue so that a stalled phone can never block the others.</summary>
internal sealed class RemoteEventHub
{
    private readonly ConcurrentDictionary<int, Channel<string>> _clients = new();
    private int _nextId;

    public int Count => _clients.Count;

    public Subscription Subscribe()
    {
        var ch = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        int id = Interlocked.Increment(ref _nextId);
        _clients[id] = ch;
        return new Subscription(this, id, ch.Reader);
    }

    /// <summary>Send one ready-made SSE frame to everybody.</summary>
    public void Broadcast(string frame)
    {
        foreach (var ch in _clients.Values) ch.Writer.TryWrite(frame);
    }

    /// <summary>End every connection (the server is stopping).</summary>
    public void CompleteAll()
    {
        foreach (var (id, ch) in _clients.ToArray())
        {
            ch.Writer.TryComplete();
            _clients.TryRemove(id, out _);
        }
    }

    public static string Frame(string name, string json) => $"event: {name}\ndata: {json}\n\n";

    public sealed class Subscription : IDisposable
    {
        private readonly RemoteEventHub _hub;
        private readonly int _id;
        public ChannelReader<string> Reader { get; }

        internal Subscription(RemoteEventHub hub, int id, ChannelReader<string> reader) { _hub = hub; _id = id; Reader = reader; }

        public void Dispose()
        {
            if (_hub._clients.TryRemove(_id, out var ch)) ch.Writer.TryComplete();
        }
    }
}
