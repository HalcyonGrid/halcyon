using System;
using System.IO;

namespace Halcyon.WireCompare
{
    /// <summary>halcyon-wire: see docs/wire-comparison.md.</summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            return Run(args, Console.Out, Console.Error);
        }

        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            throw new NotImplementedException();
        }
    }
}
