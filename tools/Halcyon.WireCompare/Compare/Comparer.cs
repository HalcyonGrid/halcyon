using System;
using System.IO;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>The comparison of two closed signatures (ADR 0041, brief 51 stage B): <c>halcyon-wire compare</c>.</summary>
    internal static class Comparer
    {
        public static CompareResult Compare(TextReader a, TextReader b, ComparisonOptions options)
        {
            return new CompareResult { ExitCode = 2, Verdict = Verdict.NotComparable, Refusal = "The comparer is not built yet." };
        }
    }
}
