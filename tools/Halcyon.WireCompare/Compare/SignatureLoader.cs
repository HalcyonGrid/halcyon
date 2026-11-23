using System;
using System.Collections.Generic;
using System.IO;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>What the comparer keeps of one signature, built a record at a time.</summary>
    internal sealed class RunData
    {
        public SignatureHeader Header { get; set; }

        public List<OwnSample> Own { get; } = new List<OwnSample>();
    }

    internal sealed class LoadedRun
    {
        public RunData Run { get; init; }

        /// <summary>Set when the signature cannot be compared at all: a fixed sentence, never text from the file.</summary>
        public string Refusal { get; init; }
    }

    internal static class SignatureLoader
    {
        public static LoadedRun Load(TextReader reader, Vocabulary vocabulary)
        {
            return new LoadedRun { Refusal = "The loader is not built yet." };
        }
    }
}
