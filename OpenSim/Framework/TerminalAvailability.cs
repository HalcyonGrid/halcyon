using System;

namespace Halcyon.Framework
{
    /// <summary>
    /// Whether anyone can answer a question on the console. Under a container manager or a service
    /// manager there is no terminal, and a start-up prompt waits for ever or fails obscurely; a process
    /// with no terminal reports what is missing and exits instead (ADR 0028).
    /// </summary>
    public static class TerminalAvailability
    {
        /// <summary>Set by each executable's Main from its <c>-background</c> switch.</summary>
        public static bool Background { get; set; }

        /// <summary>True when the console can be asked: not in background mode, and standard input is a terminal.</summary>
        public static bool HasTerminal
        {
            get { return !Background && !System.Console.IsInputRedirected; }
        }
    }
}
