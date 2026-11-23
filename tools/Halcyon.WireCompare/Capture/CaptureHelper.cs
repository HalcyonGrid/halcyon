using System;
using System.IO;

namespace Halcyon.WireCompare.Capture
{
    internal sealed class CaptureRequest
    {
        public string Scenario { get; init; }

        public string Grid { get; init; }

        public int Run { get; init; }

        public string Directory { get; init; }

        public int Port { get; init; } = 13000;

        public string Interface { get; init; } = "any";
    }

    /// <summary>What the helper will run and where it writes.</summary>
    internal sealed class CapturePlan
    {
        public string Program { get; init; }

        public string[] Arguments { get; init; }

        public string FilePath { get; init; }

        public bool IsDumpcap { get; init; }
    }

    /// <summary>The helper refused: the message says why and what to do.</summary>
    internal sealed class CaptureRefusedException : Exception
    {
        public CaptureRefusedException(string message)
            : base(message)
        {
        }
    }

    internal static class CaptureHelper
    {
        public static CapturePlan Prepare(CaptureRequest request, string pathVariable, bool isPrivileged, DateTime utcNow)
        {
            throw new NotImplementedException();
        }

        public static int Run(CaptureRequest request, TextWriter output, TextWriter error)
        {
            throw new NotImplementedException();
        }
    }
}
