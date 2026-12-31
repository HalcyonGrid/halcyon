using System;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;
using System.Net.Http;
using System.Runtime.CompilerServices;

namespace Halcyon.Framework.Metrics
{
    /// <summary>
    /// Turns off the metrics the .NET runtime records about the requests a process <b>sends</b> (the <c>System.Net.Http</c> meter), which Halcyon does not export. On .NET 11 each
    /// <see cref="SocketsHttpHandler"/> that sends a request adds two instruments to that meter, and the runtime keeps them, about 3.6 kB, until the process ends, although the handler is disposed
    /// (https://github.com/dotnet/runtime/issues/136418). An <see cref="System.Net.HttpWebRequest"/> has a handler of its own unless its settings are those of the runtime's one cached client, so a region
    /// would keep that much for every <c>llHTTPRequest</c>; and each new handler is slower to make than the last, because the runtime searches the list of all of them under one lock.
    /// <para>
    /// The runtime has one public switch, which is for every meter of the process, Halcyon's own included. Each part of the runtime reads it once, when it is first used: here the meters read it while it is
    /// on, and the HTTP client reads it while it is off. When a runtime names that part otherwise nothing is turned off, and <c>HttpClientMetricsTests</c> fails.
    /// </para>
    /// </summary>
    public static class HttpClientMetrics
    {
        private const string MetersSwitch = "System.Diagnostics.Metrics.Meter.IsSupported";

        /// <summary>To be called when a process starts, before it sends a request: the HTTP client reads the switch at the first one, and a later call does nothing. An operator's own setting of the switch is kept.</summary>
        /// <returns>False when this runtime's HTTP client has no such part.</returns>
        public static bool TurnOff()
        {
            Type settings = typeof(HttpClient).Assembly.GetType("System.Net.Http.GlobalHttpSettings+MetricsHandler");
            if (settings == null)
                return false;

            RuntimeHelpers.RunClassConstructor(typeof(Meter).TypeHandle);
            RuntimeHelpers.RunClassConstructor(typeof(EventSource).TypeHandle);

            bool before = !AppContext.TryGetSwitch(MetersSwitch, out bool set) || set;
            AppContext.SetSwitch(MetersSwitch, false);
            try
            {
                RuntimeHelpers.RunClassConstructor(settings.TypeHandle);
            }
            finally
            {
                AppContext.SetSwitch(MetersSwitch, before);
            }
            return true;
        }
    }
}
