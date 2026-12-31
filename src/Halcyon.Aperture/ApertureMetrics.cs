using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Halcyon.Aperture {
	/// <summary>
	/// Aperture's metrics (ADR 0038, docs/metrics.md, the <c>Halcyon.Aperture</c> meter): the asset requests viewers make, by kind and
	/// outcome, and the bytes sent them. Aperture does not reference Halcyon.Framework, so this is its own class; the catalog is checked
	/// against it by <c>ApertureMetricsTests</c> in Aperture's tests (the other guard, in <c>Halcyon.Simulator.Tests</c>, checks the rest).
	/// Neither a capability ID nor an asset ID is an attribute, and a request is counted once, not per piece sent: when it is answered, and for an asset
	/// that is sent, when its body has been written in full (<see cref="Success"/>) or the viewer went away part way (<see cref="Aborted"/>).
	/// </summary>
	internal static class ApertureMetrics {
		public const string MeterName = "Halcyon.Aperture";

		private static readonly Meter Meter = new Meter(MeterName, typeof(ApertureMetrics).Assembly.GetName().Version?.ToString());

		// halcyon.aperture.kind
		public const string Texture = "texture";
		public const string Mesh = "mesh";
		/// <summary>Anything else a viewer asks for through ViewerAsset (sounds, animations, gestures, ...), or a request that names nothing.</summary>
		public const string Other = "other";

		// halcyon.outcome
		public const string Success = "success";
		/// <summary>The asset, the capability or the type is not known (answered 404).</summary>
		public const string NotFound = "not_found";
		/// <summary>The request is malformed: no or several asset parameters, an ID that is not a UUID, a bad range (400 or 416).</summary>
		public const string BadRequest = "bad_request";
		/// <summary>The capability is paused and its queue is full (503).</summary>
		public const string Unavailable = "unavailable";
		/// <summary>The asset server could not be read, or Aperture is misconfigured (500).</summary>
		public const string Error = "error";
		/// <summary>The viewer went away before it was answered, or before the whole body was written.</summary>
		public const string Aborted = "aborted";

		public static readonly Counter<long> Requests = Meter.CreateCounter<long>(
			"halcyon.aperture.requests", "{request}", "Asset requests from viewers, by kind and outcome");

		public static readonly Counter<long> Sent = Meter.CreateCounter<long>(
			"halcyon.aperture.sent", "By", "Bytes of assets sent to viewers, by kind");

		private static readonly log4net.ILog LOG = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);
		private static int _complainedRequests;
		private static int _complainedSent;

		/// <remarks>Never throws: a metrics fault must not replace a viewer's answer. Logged once, at debug level.</remarks>
		public static void Request(string kind, string outcome) {
			try {
				var tags = new TagList {
					{ "halcyon.aperture.kind", kind },
					{ "halcyon.outcome", outcome },
				};
				Requests.Add(1, tags);
			}
			catch (Exception e) {
				if (System.Threading.Interlocked.Exchange(ref _complainedRequests, 1) == 0) {
					LOG.Debug($"Recording halcyon.aperture.requests failed ({e.GetType().Name}).");
				}
			}
		}

		/// <summary>Adds the bytes of one reply that was written in full: once per reply, never per piece of it.</summary>
		public static void BytesSent(string kind, long bytes) {
			try {
				var tags = new TagList { { "halcyon.aperture.kind", kind } };
				Sent.Add(bytes, tags);
			}
			catch (Exception e) {
				if (System.Threading.Interlocked.Exchange(ref _complainedSent, 1) == 0) {
					LOG.Debug($"Recording halcyon.aperture.sent failed ({e.GetType().Name}).");
				}
			}
		}
	}
}
