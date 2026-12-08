using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Framework
{
    /// <summary>
    /// One call from a region to another region or to a grid service, made through <see cref="GridKeyRequest.Pooled"/> so that calls share connections (handoff brief 123 item G5). It has the shape of the
    /// <see cref="HttpWebRequest"/> the senders were written against: set <see cref="Method"/>, <see cref="ContentType"/>, <see cref="Timeout"/> and <see cref="Headers"/>, write the body to
    /// <see cref="GetRequestStream"/>, and read the answer from <see cref="GetResponse"/> or <see cref="GetResponseAsync()"/>. An <see cref="HttpWebRequest"/> is the wrong tool for it: the runtime shares one
    /// client for all of them only while they all have the same redirect, time-out and proxy settings (the first request made in the process decides which), and a global certificate callback ends sharing
    /// altogether; senders with different time-outs therefore opened a connection each, and a crossing paid a handshake per call. What the senders saw of an <see cref="HttpWebRequest"/> stays:
    /// a status of 400 or more is a <see cref="WebException"/> (<see cref="WebExceptionStatus.ProtocolError"/>) whose <see cref="WebException.Response"/> is a <see cref="PooledResponse"/>, any other status is
    /// an answer (a 3xx is never followed), a call that could not connect is a <see cref="WebException"/> with the <see cref="System.Net.Sockets.SocketException"/> inside it
    /// (<see cref="Communications.Clients.RegionClient.IsRegionNotAtAddress"/>), and one that ran out of time is <see cref="WebExceptionStatus.Timeout"/>. (A name that does not resolve and a connection reset in the middle of an answer are <see cref="WebExceptionStatus.ConnectFailure"/> here, where an <see cref="HttpWebRequest"/> said <see cref="WebExceptionStatus.NameResolutionFailure"/> and <see cref="WebExceptionStatus.ReceiveFailure"/>; no caller branches on the status.) The body is sent whole with its length, and the answer is read
    /// whole before <see cref="GetResponse"/> returns, within <see cref="Timeout"/> (these are small messages). Nothing is sent before <see cref="GetResponse"/>.
    /// </summary>
    public sealed class PooledRequest
    {
        private readonly HttpClient _client;
        private readonly string _uri;
        private readonly MemoryStream _body = new MemoryStream();
        private readonly CancellationTokenSource _aborted = new CancellationTokenSource();
        private bool _bodyAsked;

        public PooledRequest(string uri)
        {
            _uri = uri ?? throw new ArgumentNullException(nameof(uri));
            _client = GridKeyRequest.Pooled;
            if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri parsed) || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
                throw new UriFormatException("Not an http address: " + uri);
        }

        public string Method { get; set; } = "GET";

        public string ContentType { get; set; }

        /// <summary>Kept for the senders that state it; the length of what was written to <see cref="GetRequestStream"/> is what is sent.</summary>
        public long ContentLength { get; set; }

        /// <summary>Milliseconds the whole call may take, from sending to the last byte of the answer. Like <see cref="HttpWebRequest.Timeout"/>: 100 seconds if not set.</summary>
        public int Timeout { get; set; } = 100000;

        /// <summary>Kept for the senders that state it; <see cref="Timeout"/> bounds the whole call.</summary>
        public int ReadWriteTimeout { get; set; } = 300000;

        /// <summary>
        /// The answer is read to its end (so the connection goes back to the pool) but not kept: <see cref="PooledResponse.GetResponseStream"/> is empty. For a sender that wants the status alone (the chat relay, the
        /// neighbour messages, the wait for a presence).
        /// </summary>
        public bool DiscardBody { get; set; }

        public WebHeaderCollection Headers { get; } = new WebHeaderCollection();

        /// <summary>The body: write it, then close it. Nothing is on the wire until <see cref="GetResponse"/>.</summary>
        public Stream GetRequestStream()
        {
            _bodyAsked = true;
            return new KeptBuffer(_body);
        }

        public Task<Stream> GetRequestStreamAsync()
        {
            return Task.FromResult(GetRequestStream());
        }

        /// <summary>Cancels the call: a call waiting for its answer fails with <see cref="WebExceptionStatus.RequestCanceled"/>.</summary>
        public void Abort()
        {
            _aborted.Cancel();
        }

        public PooledResponse GetResponse()
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(_aborted.Token))
            {
                limit.CancelAfter(Timeout);
                PooledResponse response = null;
                try
                {
                    using (HttpRequestMessage message = Message())
                    using (HttpResponseMessage answer = _client.Send(message, HttpCompletionOption.ResponseHeadersRead, limit.Token))
                    {
                        // The body is read with the token so that Timeout holds through it: a Stream.CopyTo takes none, and an answer that stalls after its headers would wait on the socket.
                        ArraySegment<byte> content = ReadBody(answer, limit.Token);
                        response = new PooledResponse(answer, content, new Uri(_uri));
                    }
                }
                catch (Exception e) when (!(e is WebException))
                {
                    throw Failure(e, limit.Token, CancellationToken.None);
                }
                return Checked(response);
            }
        }

        public Task<PooledResponse> GetResponseAsync()
        {
            return GetResponseAsync(CancellationToken.None);
        }

        /// <summary>As <see cref="HttpExtensions"/> does for an <see cref="HttpWebRequest"/>: when <paramref name="milliseconds"/> pass, the call is cancelled and an <see cref="OperationCanceledException"/> is thrown.</summary>
        public async Task<PooledResponse> GetResponseAsync(int milliseconds)
        {
            using (CancellationTokenSource cancel = new CancellationTokenSource(milliseconds))
                return await GetResponseAsync(cancel.Token).ConfigureAwait(false);
        }

        public async Task<PooledResponse> GetResponseAsync(CancellationToken cancellation)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(_aborted.Token, cancellation))
            {
                limit.CancelAfter(Timeout);
                PooledResponse response = null;
                try
                {
                    using (HttpRequestMessage message = Message())
                    using (HttpResponseMessage answer = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
                    {
                        ArraySegment<byte> content = await ReadBodyAsync(answer, limit.Token).ConfigureAwait(false);
                        response = new PooledResponse(answer, content, new Uri(_uri));
                    }
                }
                catch (Exception e) when (!(e is WebException))
                {
                    throw Failure(e, limit.Token, cancellation);
                }
                return Checked(response);
            }
        }

        /// <summary>A body is presized from its Content-Length up to this much; a longer one grows the buffer as it arrives.</summary>
        private const int PresizeLimit = 1 << 20;

        private ArraySegment<byte> ReadBody(HttpResponseMessage answer, CancellationToken token)
        {
            return ReadBodyAsync(answer, token).GetAwaiter().GetResult();
        }

        private async Task<ArraySegment<byte>> ReadBodyAsync(HttpResponseMessage answer, CancellationToken token)
        {
            using (Stream stream = await answer.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            {
                if (DiscardBody)
                {
                    await stream.CopyToAsync(Stream.Null, token).ConfigureAwait(false);
                    return ArraySegment<byte>.Empty;
                }

                long announced = answer.Content.Headers.ContentLength ?? 0;
                MemoryStream content = new MemoryStream(announced > 0 ? (int)Math.Min(announced, PresizeLimit) : 0);
                await stream.CopyToAsync(content, token).ConfigureAwait(false);
                // The buffer itself, with the length that was written: no copy of it.
                return content.TryGetBuffer(out ArraySegment<byte> buffer) ? buffer : new ArraySegment<byte>(content.ToArray());
            }
        }

        private HttpRequestMessage Message()
        {
            HttpRequestMessage message = new HttpRequestMessage(new HttpMethod(Method), _uri);
            bool carriesBody = _bodyAsked || Method == "POST" || Method == "PUT" || Method == "PATCH";
            if (carriesBody)
            {
                message.Content = new ByteArrayContent(_body.ToArray());
                if (!string.IsNullOrEmpty(ContentType))
                    message.Content.Headers.TryAddWithoutValidation("Content-Type", ContentType);
            }

            foreach (string name in Headers.AllKeys)
            {
                if (!message.Headers.TryAddWithoutValidation(name, Headers.GetValues(name)) && message.Content != null)
                    message.Content.Headers.TryAddWithoutValidation(name, Headers.GetValues(name));
            }

            // An HttpWebRequest says it, and a receiver that logs its callers sees the same call as before.
            message.Headers.Connection.Add("Keep-Alive");
            return message;
        }

        private static PooledResponse Checked(PooledResponse response)
        {
            if ((int)response.StatusCode >= 400)
                throw new WebException("The remote server returned an error: (" + (int)response.StatusCode + ") " + response.StatusDescription + ".", null, WebExceptionStatus.ProtocolError, response);
            return response;
        }

        private Exception Failure(Exception e, CancellationToken limit, CancellationToken caller)
        {
            if (caller.IsCancellationRequested)
                return new OperationCanceledException(e.Message, e, caller);
            if (limit.IsCancellationRequested || e is OperationCanceledException || e.InnerException is OperationCanceledException)
            {
                // Aborted by the sender, or out of time: the limit token is cancelled by either, and the time-out only when the sender did not abort.
                return _aborted.IsCancellationRequested
                    ? new WebException("The request was aborted: The request was canceled.", e, WebExceptionStatus.RequestCanceled, null)
                    : new WebException("The operation has timed out.", e, WebExceptionStatus.Timeout, null);
            }

            bool connect = false;
            for (Exception inner = e; inner != null; inner = inner.InnerException)
                connect |= inner is System.Net.Sockets.SocketException;
            return new WebException(e.Message, e, connect ? WebExceptionStatus.ConnectFailure : WebExceptionStatus.UnknownError, null);
        }

        /// <summary>The buffer of the body: a sender closes the stream it wrote to, and what it wrote stays.</summary>
        private sealed class KeptBuffer : Stream
        {
            private readonly MemoryStream _inner;

            public KeptBuffer(MemoryStream inner) { _inner = inner; }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => _inner.Length;
            public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
            public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _inner.WriteAsync(buffer, offset, count, cancellationToken);
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => _inner.WriteAsync(buffer, cancellationToken);
            public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }
    }

    /// <summary>The answer to a <see cref="PooledRequest"/>, read whole. A <see cref="WebResponse"/>, so it travels in <see cref="WebException.Response"/> as an <see cref="HttpWebResponse"/> did.</summary>
    public sealed class PooledResponse : WebResponse
    {
        private readonly ArraySegment<byte> _content;
        private readonly Uri _uri;
        private readonly WebHeaderCollection _headers = new WebHeaderCollection();
        private readonly string _contentType;

        internal PooledResponse(HttpResponseMessage answer, ArraySegment<byte> content, Uri uri)
        {
            _content = content;
            _uri = uri;
            StatusCode = answer.StatusCode;
            StatusDescription = answer.ReasonPhrase ?? string.Empty;
            foreach (var header in answer.Headers)
                Add(header.Key, header.Value);
            foreach (var header in answer.Content.Headers)
                Add(header.Key, header.Value);
            _contentType = answer.Content.Headers.ContentType?.ToString() ?? string.Empty;
        }

        public HttpStatusCode StatusCode { get; }

        public string StatusDescription { get; }

        public override WebHeaderCollection Headers => _headers;

        public override bool SupportsHeaders => true;

        public override long ContentLength { get => _content.Count; set => throw new NotSupportedException(); }

        public override string ContentType { get => _contentType; set => throw new NotSupportedException(); }

        public override Uri ResponseUri => _uri;

        public override Stream GetResponseStream()
        {
            return _content.Array == null ? new MemoryStream(Array.Empty<byte>(), writable: false) : new MemoryStream(_content.Array, _content.Offset, _content.Count, writable: false);
        }

        private void Add(string name, System.Collections.Generic.IEnumerable<string> values)
        {
            try
            {
                _headers.Add(name, string.Join(", ", values));
            }
            catch (ArgumentException)
            {
                // a header a collection will not hold (a name or a value with a character it refuses) is not one a sender reads
            }
        }
    }
}
