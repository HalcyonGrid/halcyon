using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Halcyon.Whip.Client.Tests;

/// <summary>
/// A WHIP server in the test process whose answers each test scripts. It reads every request that arrives without waiting for
/// the answers to earlier ones, so a test can hold the answer to one request until a later request has arrived and then let it go
/// (a late answer), or send an answer nobody asked for, or close the connection.
/// </summary>
internal sealed class ScriptedWhipPeer : IDisposable
{
    public const byte RcFound = 10, RcNotFound = 11, RcError = 12, RcOk = 13;
    public const byte Get = 10, Put = 11, StatusGet = 15;
    public const string Password = "secret";
    public const string ZeroId = "00000000000000000000000000000000";

    public sealed record Request(int Connection, byte Type, string Id, byte[] Body);

    public sealed class Answer
    {
        public byte Code { get; }
        public string Id { get; }
        public byte[] Data { get; }
        private Answer(byte code, string id, byte[] data) { Code = code; Id = id; Data = data; }
        public static Answer Of(byte code, string id, byte[]? data = null) => new(code, id, data ?? []);
        public static Answer Text(byte code, string id, string text) => new(code, id, Encoding.ASCII.GetBytes(text));
        /// <summary>Return this from a script to send no answer at all.</summary>
        public static readonly Answer None = new(0, ZeroId, []);
    }

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<int, (TcpClient Client, SemaphoreSlim Write)> _connections = new();
    private readonly ConcurrentQueue<Request> _requests = new();
    private int _accepted;

    /// <summary>The stored assets: ID to serialized body.</summary>
    public ConcurrentDictionary<string, byte[]> Stored { get; } = new();

    /// <summary>Answers a request; null means the default answer, <see cref="Answer.None"/> means none.</summary>
    public Func<Request, Task<Answer?>> Script { get; set; } = _ => Task.FromResult<Answer?>(null);

    /// <summary>How long the peer takes to start the handshake of each connection it accepts (a connection being made takes this long).</summary>
    public TimeSpan HandshakeDelay { get; set; } = TimeSpan.Zero;

    /// <summary>How long the peer waits, after reading a PUT's header, before it reads the body (a slow reader of a large body).</summary>
    public TimeSpan BodyReadDelay { get; set; } = TimeSpan.Zero;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int ConnectionsAccepted => Volatile.Read(ref _accepted);
    public IReadOnlyCollection<Request> Requests => _requests.ToArray();

    public ScriptedWhipPeer()
    {
        _listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    public static string NewId() => Guid.NewGuid().ToString("N");

    public static Asset NewAsset(string id, string name, byte fill) =>
        new(id, 0, false, false, 1_700_000_000, name, "", Enumerable.Repeat(fill, 64).ToArray());

    public static byte[] Body(Asset asset) => asset.Serialize().data;

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch { return; }
            var index = Interlocked.Increment(ref _accepted) - 1;
            _connections[index] = (client, new SemaphoreSlim(1));
            _ = Task.Run(() => Serve(client, index));
        }
    }

    private async Task Serve(TcpClient client, int index)
    {
        try
        {
            var stream = client.GetStream();
            if (HandshakeDelay > TimeSpan.Zero) await Task.Delay(HandshakeDelay, _stop.Token);
            await stream.WriteAsync(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 }, _stop.Token);
            await stream.ReadExactlyAsync(new byte[41], _stop.Token);
            await stream.WriteAsync(new byte[] { 1, 0 }, _stop.Token);
            while (true)
            {
                var header = new byte[37];
                await stream.ReadExactlyAsync(header, _stop.Token);
                if (header[0] == Put && BodyReadDelay > TimeSpan.Zero) await Task.Delay(BodyReadDelay, _stop.Token);
                var body = new byte[BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(33))];
                await stream.ReadExactlyAsync(body, _stop.Token);
                var request = new Request(index, header[0], Encoding.ASCII.GetString(header, 1, 32), body);
                _requests.Enqueue(request);
                _ = Task.Run(() => Answer_(request));
            }
        }
        catch
        {
            // The connection ended.
        }
    }

    private async Task Answer_(Request request)
    {
        Answer? answer;
        try { answer = await Script(request) ?? DefaultAnswer(request); }
        catch { return; }
        if (!ReferenceEquals(answer, Answer.None))
        {
            await SendAsync(request.Connection, answer);
        }
    }

    private Answer DefaultAnswer(Request request)
    {
        switch (request.Type)
        {
            case StatusGet:
                return Answer.Text(RcOk, ZeroId, "WHIP Server Status (scripted peer)");
            case Get:
                return Stored.TryGetValue(request.Id, out var data) ? Answer.Of(RcFound, request.Id, data) : Answer.Of(RcNotFound, request.Id);
            case Put:
                Stored[request.Id] = request.Body;
                return Answer.Of(RcOk, request.Id);
            default:
                return Answer.Text(RcError, request.Id, "unsupported");
        }
    }

    /// <summary>Writes an answer on a connection: for a request, or (unasked) for none. Does nothing if the connection is gone.</summary>
    public async Task SendAsync(int connection, Answer answer)
    {
        if (!_connections.TryGetValue(connection, out var entry)) return;
        var message = new byte[37 + answer.Data.Length];
        message[0] = answer.Code;
        Encoding.ASCII.GetBytes(answer.Id).CopyTo(message, 1);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(33), answer.Data.Length);
        answer.Data.CopyTo(message, 37);
        await entry.Write.WaitAsync();
        try { await entry.Client.GetStream().WriteAsync(message, _stop.Token); }
        catch { /* the client closed it */ }
        finally { entry.Write.Release(); }
    }

    /// <summary>Writes the first part of an answer, waits, then writes the rest (a large answer arriving slowly).</summary>
    public async Task SendInPiecesAsync(int connection, Answer answer, int pieces, TimeSpan gap)
    {
        var entry = _connections[connection];
        var message = new byte[37 + answer.Data.Length];
        message[0] = answer.Code;
        Encoding.ASCII.GetBytes(answer.Id).CopyTo(message, 1);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(33), answer.Data.Length);
        answer.Data.CopyTo(message, 37);
        var size = (message.Length + pieces - 1) / pieces;
        await entry.Write.WaitAsync();
        try
        {
            for (var offset = 0; offset < message.Length; offset += size)
            {
                await entry.Client.GetStream().WriteAsync(message.AsMemory(offset, Math.Min(size, message.Length - offset)), _stop.Token);
                await Task.Delay(gap);
            }
        }
        catch { /* the client closed it */ }
        finally { entry.Write.Release(); }
    }

    /// <summary>Writes only the first bytes of an answer and nothing more (an answer that stalls).</summary>
    public async Task SendPartialAsync(int connection, Answer answer, int bytes)
    {
        var entry = _connections[connection];
        var message = new byte[37 + answer.Data.Length];
        message[0] = answer.Code;
        Encoding.ASCII.GetBytes(answer.Id).CopyTo(message, 1);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(33), answer.Data.Length);
        answer.Data.CopyTo(message, 37);
        await entry.Write.WaitAsync();
        try { await entry.Client.GetStream().WriteAsync(message.AsMemory(0, bytes), _stop.Token); }
        catch { /* the client closed it */ }
        finally { entry.Write.Release(); }
    }

    /// <summary>Closes one connection from the server side, cleanly.</summary>
    public void CloseConnection(int connection)
    {
        if (_connections.TryGetValue(connection, out var entry)) entry.Client.Close();
    }

    /// <summary>Stops accepting and closes every connection: the server is down.</summary>
    public void GoDown()
    {
        _listener.Stop();
        foreach (var entry in _connections.Values) entry.Client.Close();
    }

    public async Task<Request> WaitForRequestAsync(Func<Request, bool> match, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            var found = _requests.FirstOrDefault(match);
            if (found != null) return found;
            await Task.Delay(10);
        }
        throw new TimeoutException("The expected request did not arrive.");
    }

    public async Task WaitForConnectionsAsync(int count, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (ConnectionsAccepted < count)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"Only {ConnectionsAccepted} connections, wanted {count}.");
            await Task.Delay(10);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch { }
        foreach (var entry in _connections.Values) entry.Client.Dispose();
    }
}
