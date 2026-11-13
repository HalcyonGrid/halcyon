using System;
using System.Threading;
using System.Threading.Tasks;
using InWorldz.Data.Assets.Stratus;

namespace Chattel {
	/// <summary>Optional asynchronous transport capability for an asset server.</summary>
	public interface IAsyncAssetServer : IAssetServer {
		Task<StratusAsset?> RequestAssetAsync(Guid assetId, CancellationToken cancellationToken = default);
		Task StoreAssetAsync(StratusAsset asset, CancellationToken cancellationToken = default);
	}

	internal static class AssetServerTasks {
		// A canceled caller may leave the shared task without any remaining awaiters.
		internal static void ObserveFailure(Task task) => _ = task.ContinueWith(failed => {
			Logging.LogProvider.For<ChattelWriter>().Log(Logging.LogLevel.Error,
				() => "Background asset operation failed.", failed.Exception);
		}, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

		internal static Task<StratusAsset?> RequestAsync(IAssetServer server, Guid id) =>
			server is IAsyncAssetServer asynchronous
				? asynchronous.RequestAssetAsync(id)
				: Task.Run<StratusAsset?>(() => server.RequestAssetSync(id));

		internal static Task StoreAsync(IAssetServer server, StratusAsset asset) =>
			server is IAsyncAssetServer asynchronous
				? asynchronous.StoreAssetAsync(asset)
				: Task.Run(() => server.StoreAssetSync(asset));
	}
}
