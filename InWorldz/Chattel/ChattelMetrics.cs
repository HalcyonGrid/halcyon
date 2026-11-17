using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Chattel {
	/// <summary>
	/// Chattel's metrics: how long reading and writing an asset takes, by where the asset was read from or written to. Recorded with
	/// <c>System.Diagnostics.Metrics</c>, so a consumer sees them by listening to the meter named <see cref="MeterName"/> (an application
	/// that exports its metrics adds that name to its list); a consumer that does not, pays almost nothing.
	/// <para>
	/// One sample is recorded for each source consulted: a read that misses local storage and is answered by an upstream server is two
	/// samples, one per source. Nothing per asset is an attribute: no asset ID, no server host or title.
	/// </para>
	/// </summary>
	public static class ChattelMetrics {
		/// <summary>The meter's name.</summary>
		public const string MeterName = "Chattel";

		private static readonly Meter Meter = new Meter(MeterName, typeof(ChattelMetrics).Assembly.GetName().Version?.ToString());

		/// <summary>Seconds, from 1 ms to 10 s: local storage answers in about a millisecond, an upstream server in tens of them.</summary>
		public static readonly Histogram<double> AssetDuration = Meter.CreateHistogram<double>(
			"chattel.asset.duration", "s", "How long reading or writing an asset took, by operation, outcome and source", null,
			new InstrumentAdvice<double> { HistogramBucketBoundaries = new double[] { 0.001, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10 } });

		// chattel.operation
		internal const string Read = "read";
		internal const string Write = "write";

		// chattel.outcome: a read is found, not found or an error; a write is stored, already there (an asset is immutable, so a
		// duplicate is confirmed delivery) or an error.
		internal const string Found = "found";
		internal const string NotFound = "not_found";
		internal const string Stored = "stored";
		internal const string Exists = "exists";
		internal const string Error = "error";

		// chattel.source: local storage, a WHIP server, or any other upstream asset server a consumer implemented.
		internal const string Local = "local";
		internal const string Whip = "whip";
		internal const string Upstream = "upstream";

		internal static string SourceOf(IAssetServer server) => server is AssetServerWHIP ? Whip : Upstream;

		private static int _complained;

		/// <remarks>Never throws: it is called in the middle of a read or a write, often from a catch block, and a metrics fault must not replace
		/// the asset or mask the original error. Logged once, at debug level.</remarks>
		internal static void Record(string operation, string outcome, string source, long startTimestamp) {
			try {
				var tags = new TagList {
					{ "chattel.operation", operation },
					{ "chattel.outcome", outcome },
					{ "chattel.source", source },
				};
				AssetDuration.Record(Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds, tags);
			}
			catch (Exception error) {
				if (System.Threading.Interlocked.Exchange(ref _complained, 1) == 0) {
					Logging.LogProvider.For<ChattelReader>().Log(Logging.LogLevel.Debug, () => $"Recording chattel.asset.duration failed ({error.GetType().Name}).");
				}
			}
		}
	}
}
