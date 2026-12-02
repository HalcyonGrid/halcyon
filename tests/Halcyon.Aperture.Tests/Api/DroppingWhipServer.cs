using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>
	/// Speaks enough WHIP to let Chattel's WHIP client connect, then goes away (stops listening and closes the connection)
	/// as soon as the first asset is asked for: an asset server outage, seen through the real client.
	/// </summary>
	internal sealed class DroppingWhipServer : IAsyncDisposable {
		private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
		private readonly CancellationTokenSource _stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		private readonly Task _session;

		public DroppingWhipServer() {
			_listener.Start();
			_session = ServeAsync();
		}

		public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

		private async Task ServeAsync() {
			using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
			using var stream = client.GetStream();
			await stream.WriteAsync(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 }, _stop.Token); // Auth challenge.
			await stream.ReadExactlyAsync(new byte[41], _stop.Token); // Auth response.
			await stream.WriteAsync(new byte[] { 1, 0 }, _stop.Token); // Auth success.
			await stream.ReadExactlyAsync(new byte[37], _stop.Token); // The client's status request, as it starts.

			var payload = Encoding.ASCII.GetBytes("dropping test server");
			var header = new byte[37];
			header[0] = 13; // Status reply.
			Encoding.ASCII.GetBytes(Guid.Empty.ToString("N")).CopyTo(header, 1);
			BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(33), payload.Length);
			await stream.WriteAsync(header, _stop.Token);
			await stream.WriteAsync(payload, _stop.Token);

			await stream.ReadExactlyAsync(new byte[37], _stop.Token); // The first GET.
			_listener.Stop(); // So the client's reconnect is refused rather than half-authenticated.
		}

		public async ValueTask DisposeAsync() {
			_stop.Cancel();
			_listener.Stop();
			try {
				await _session;
			}
			catch (OperationCanceledException) {
			}
			finally {
				_stop.Dispose();
			}
		}
	}
}
