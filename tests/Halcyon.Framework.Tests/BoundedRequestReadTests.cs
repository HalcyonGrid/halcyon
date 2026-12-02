using System;
using System.IO;
using System.Net;
using System.Text;
using Halcyon.Framework.Servers.HttpServer;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The opt-in bound on a handler's request body (handoff brief 16 review L5): a body that declares more than the bound, or sends more than it without declaring, is refused without being
    /// read to the end; anything within the bound reads exactly as it did.
    /// </summary>
    [TestFixture]
    public class BoundedRequestReadTests
    {
        /// <summary>A stream that is as long as asked and counts what was read from it.</summary>
        private sealed class EndlessStream : Stream
        {
            public long Served;
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new System.NotSupportedException(); } }
            public override long Position { get { throw new System.NotSupportedException(); } set { throw new System.NotSupportedException(); } }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) { Served += count; return count; }
            public override long Seek(long offset, SeekOrigin origin) { throw new System.NotSupportedException(); }
            public override void SetLength(long value) { throw new System.NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new System.NotSupportedException(); }
        }

        [Test]
        public void ABodyWithinTheBoundReadsAsText()
        {
            using (MemoryStream body = new MemoryStream(Encoding.UTF8.GetBytes("café ☃")))
            {
                Assert.That(RestStreamHandler.TryReadBounded(body, body.Length, 1024, out string text), Is.True);
                Assert.That(text, Is.EqualTo("café ☃"));
            }
        }

        [Test]
        public void ABodyExactlyAtTheBoundIsReadAndOneByteOverIsNot()
        {
            using (MemoryStream at = new MemoryStream(new byte[100]))
                Assert.That(BinaryStreamHandler.TryReadBounded(at, 100, 100, out byte[] data) && data.Length == 100, Is.True);
            using (MemoryStream over = new MemoryStream(new byte[101]))
                Assert.That(BinaryStreamHandler.TryReadBounded(over, -1, 100, out _), Is.False, "an undeclared length is counted as it is read");
        }

        [Test]
        public void ABodyThatDeclaresMoreThanTheBoundIsRefusedWithoutReadingIt()
        {
            EndlessStream stream = new EndlessStream();

            Assert.That(RestStreamHandler.TryReadBounded(stream, 5L * 1024 * 1024 * 1024, 1024, out _), Is.False);
            Assert.That(stream.Served, Is.EqualTo(0));
        }

        [Test]
        public void ABodyThatDeclaresNothingAndNeverEndsIsStoppedNearTheBound()
        {
            EndlessStream stream = new EndlessStream();

            Assert.That(BinaryStreamHandler.TryReadBounded(stream, -1, 1024, out _), Is.False);
            Assert.That(stream.Served, Is.LessThanOrEqualTo(1024 + 8192), "at most a chunk past the bound");
        }

        [Test]
        public void AByteOrderMarkIsNotTextAsWithAStreamReader()
        {
            byte[] withBom = new byte[] { 0xEF, 0xBB, 0xBF, (byte)'o', (byte)'k' };
            using (MemoryStream body = new MemoryStream(withBom))
            {
                Assert.That(RestStreamHandler.TryReadBounded(body, withBom.Length, 1024, out string text), Is.True);
                Assert.That(text, Is.EqualTo("ok"));
            }
        }
        /// <summary>A request whose declared length the test chooses (-1 is a chunked body, which declares none) and a response that only keeps its status.</summary>
        private sealed class FakeRequest : OSHttpRequest
        {
            private readonly long m_declared;
            public FakeRequest(long declared) { m_declared = declared; }
            public override long ContentLength { get { return m_declared; } }
        }

        private sealed class FakeResponse : OSHttpResponse
        {
            private int m_status = 200;
            public override int StatusCode { get { return m_status; } set { m_status = value; } }
        }

        [TestCase(5L * 1024 * 1024, TestName = "ARestHandlerAnswers413ForADeclaredLengthOverItsBoundAndDoesNotRunTheMethod")]
        [TestCase(-1L, TestName = "ARestHandlerAnswers413ForAChunkedBodyOverItsBoundAndDoesNotRunTheMethod")]
        public void ARestHandlerRefusesAnOversizedBodyWith413(long declared)
        {
            bool ran = false;
            RestStreamHandler handler = new RestStreamHandler("PUT", "/x", (request, path, param, req, resp) => { ran = true; return "ok"; }) { MaxRequestBytes = 1024 };
            FakeResponse response = new FakeResponse();

            byte[] answer = handler.Handle("/x", new MemoryStream(new byte[4096]), new FakeRequest(declared), response);

            Assert.That(response.StatusCode, Is.EqualTo(413));
            Assert.That(answer, Is.Empty);
            Assert.That(ran, Is.False, "the method never saw the body");
        }

        [TestCase(5L * 1024 * 1024, TestName = "ABinaryHandlerAnswers413ForADeclaredLengthOverItsBoundAndDoesNotRunTheMethod")]
        [TestCase(-1L, TestName = "ABinaryHandlerAnswers413ForAChunkedBodyOverItsBoundAndDoesNotRunTheMethod")]
        public void ABinaryHandlerRefusesAnOversizedBodyWith413(long declared)
        {
            bool ran = false;
            BinaryStreamHandler handler = new BinaryStreamHandler("POST", "/x", (BinaryMethod)((data, path, param) => { ran = true; return "ok"; })) { MaxRequestBytes = 1024 };
            FakeResponse response = new FakeResponse();

            byte[] answer = handler.Handle("/x", new MemoryStream(new byte[4096]), new FakeRequest(declared), response);

            Assert.That(response.StatusCode, Is.EqualTo(413));
            Assert.That(answer, Is.Empty);
            Assert.That(ran, Is.False);
        }

        [Test]
        public void ABodyWithinTheBoundReachesTheHandlersMethodAndNoStatusIsSet()
        {
            string seen = null;
            RestStreamHandler rest = new RestStreamHandler("PUT", "/x", (request, path, param, req, resp) => { seen = request; return "ok"; }) { MaxRequestBytes = 1024 };
            FakeResponse response = new FakeResponse();

            Assert.That(Encoding.UTF8.GetString(rest.Handle("/x", new MemoryStream(Encoding.UTF8.GetBytes("hello")), new FakeRequest(5), response)), Is.EqualTo("ok"));
            Assert.That(seen, Is.EqualTo("hello"));
            Assert.That(response.StatusCode, Is.EqualTo(200));

            byte[] got = null;
            BinaryStreamHandler binary = new BinaryStreamHandler("POST", "/x", (BinaryMethod)((data, path, param) => { got = data; return "ok"; })) { MaxRequestBytes = 1024 };
            binary.Handle("/x", new MemoryStream(new byte[] { 1, 2 }), new FakeRequest(-1), response);
            Assert.That(got, Is.EqualTo(new byte[] { 1, 2 }), "a chunked body within the bound is read whole");
        }
    }
}
