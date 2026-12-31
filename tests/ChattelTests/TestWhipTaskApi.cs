using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Chattel;
using Chattel.Stratus;
using NUnit.Framework;

namespace ChattelTests {
	// A local protocol peer exercises the actual published WHIP client's callback path.
	[TestFixture]
	public class TestWhipTaskApi {
		private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

		private sealed class Peer : IAsyncDisposable {
			private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
			private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(15));
			private readonly Task _session;
			public readonly TaskCompletionSource<bool> Requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
			public readonly TaskCompletionSource<bool> Delivered = new(TaskCreationOptions.RunContinuationsAsynchronously);
			public readonly TaskCompletionSource<bool> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
			public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
			/// <param name="drop">Instead of answering, stop listening and close the connection: the server has gone away.</param>
			public Peer(StratusAsset asset, byte status, bool drop = false) {
				_listener.Start();
				_session = ServeAsync(asset, status, drop);
			}
			private async Task ServeAsync(StratusAsset asset, byte status, bool drop) {
				using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
				using var stream = client.GetStream();
				await stream.WriteAsync(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 }, _stop.Token);
				await stream.ReadExactlyAsync(new byte[41], _stop.Token);
				await stream.WriteAsync(new byte[] { 1, 0 }, _stop.Token);
				await stream.ReadExactlyAsync(new byte[37], _stop.Token); // Constructor's status request.
				await SendAsync(stream, Guid.Empty, 13, Encoding.ASCII.GetBytes("test peer"));
				await stream.ReadExactlyAsync(new byte[37], _stop.Token);
				Requested.SetResult(true);
				await Reply.Task.WaitAsync(_stop.Token);
				if (drop) {
					_listener.Stop(); // So the client's reconnect is refused rather than half-authenticated.
					client.Close();
					Delivered.SetResult(true);
					return;
				}
				await SendAsync(stream, asset.Id, status, status == 10 ? StratusAsset.ToWHIPSerialized(asset) : Array.Empty<byte>());
				Delivered.SetResult(true);
				// Keep connection open until the client has consumed the response and is disposed.
				try { _ = await stream.ReadAsync(new byte[1], _stop.Token); }
				catch (IOException) { } // A client that is disposed may reset the connection instead of closing it.
			}
			private async Task SendAsync(NetworkStream stream, Guid id, byte status, byte[] payload) {
				var header = new byte[37];
				header[0] = status;
				Encoding.ASCII.GetBytes(id.ToString("N")).CopyTo(header, 1);
				BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(33), payload.Length);
				await stream.WriteAsync(header, _stop.Token);
				await stream.WriteAsync(payload, _stop.Token);
			}
			public async ValueTask DisposeAsync() {
				_stop.Cancel();
				_listener.Stop();
				try { await _session; }
				catch (OperationCanceledException) { }
				finally { _stop.Dispose(); }
			}
		}

		[TestCase((byte)10), TestCase((byte)11)]
		public async Task CallbackTransportMapsFoundAndMissing(byte status) {
			var asset = new StratusAsset { Id = Guid.NewGuid(), Name = "test", Description = "", Data = new byte[] { 1, 2, 3 }, CreateTime = DateTime.UtcNow };
			await using var peer = new Peer(asset, status);
			using var server = (IDisposable)new AssetServerWHIP("test", "127.0.0.1", peer.Port, "password");
			var operation = ((IAsyncAssetServer)server).RequestAssetAsync(asset.Id);
			await peer.Requested.Task.WaitAsync(Timeout);
			Assert.That(operation.IsCompleted, Is.False);
			peer.Reply.SetResult(true);
			var result = await operation.WaitAsync(Timeout);
			if (status == 10) {
				Assert.That(result!.Id, Is.EqualTo(asset.Id));
				Assert.That(result.Data, Is.EqualTo(asset.Data));
			}
			else { Assert.That(result, Is.Null); }
		}

		// A server-side error says nothing about whether the asset exists: the read fails, it is not a miss.
		[Test] public async Task CallbackTransportServerErrorFaultsTheRead() {
			var asset = new StratusAsset { Id = Guid.NewGuid(), Name = "test", Description = "", Data = Array.Empty<byte>(), CreateTime = DateTime.UtcNow };
			await using var peer = new Peer(asset, 12);
			using var server = (IDisposable)new AssetServerWHIP("test", "127.0.0.1", peer.Port, "password");
			var operation = ((IAsyncAssetServer)server).RequestAssetAsync(asset.Id);
			await peer.Requested.Task.WaitAsync(Timeout);
			peer.Reply.SetResult(true);
			await Assert.ThrowsAsync<Halcyon.Whip.Client.AssetServerError>(async () => await operation.WaitAsync(Timeout));
		}

		// The connection going away fails the read in flight, and the next one, which cannot be sent; neither is a miss.
		[Test] public async Task LostConnectionFaultsTheReadInFlightAndTheNext() {
			var asset = new StratusAsset { Id = Guid.NewGuid(), Name = "test", Description = "", Data = Array.Empty<byte>(), CreateTime = DateTime.UtcNow };
			await using var peer = new Peer(asset, 10, drop: true);
			using var server = (IDisposable)new AssetServerWHIP("test", "127.0.0.1", peer.Port, "password");
			var operation = ((IAsyncAssetServer)server).RequestAssetAsync(asset.Id);
			await peer.Requested.Task.WaitAsync(Timeout);
			peer.Reply.SetResult(true);
			await Assert.ThrowsAsync<Halcyon.Whip.Client.AssetServerError>(async () => await operation.WaitAsync(Timeout));
			await Assert.ThrowsAsync<Halcyon.Whip.Client.AssetServerError>(async () => await ((IAsyncAssetServer)server).RequestAssetAsync(Guid.NewGuid()).WaitAsync(Timeout));
		}

		[Test] public async Task CancellationAllowsLateTransportResponseAndDisposedServerRejectsNewCalls() {
			var asset = new StratusAsset { Id = Guid.NewGuid(), Name = "test", Description = "", Data = Array.Empty<byte>(), CreateTime = DateTime.UtcNow };
			await using var peer = new Peer(asset, 10);
			var server = new AssetServerWHIP("test", "127.0.0.1", peer.Port, "password");
			try {
				using var cancellation = new CancellationTokenSource();
				var operation = server.RequestAssetAsync(asset.Id, cancellation.Token);
				await peer.Requested.Task.WaitAsync(Timeout);
				cancellation.Cancel();
				await Assert.ThrowsAsync<TaskCanceledException>(async () => await operation.WaitAsync(Timeout));
				peer.Reply.SetResult(true);
				await peer.Delivered.Task.WaitAsync(Timeout);
			}
			finally { ((IDisposable)server).Dispose(); }
			await Assert.ThrowsAsync<ObjectDisposedException>(async () => await server.RequestAssetAsync(asset.Id));
			Assert.Throws<ObjectDisposedException>(() => { server.StoreAssetAsync(asset); });
		}
	}
}
