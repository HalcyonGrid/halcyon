using System;
using System.IO;
using System.Text;

namespace Halcyon.Framework
{
    /// <summary>
    /// What a process reads from and writes to its terminal is UTF-8, whatever the terminal's locale says (handoff brief 62, <c>docs/unicode.md</c>). Without this a process takes the
    /// console's code page (Windows) or the charset of <c>LANG</c> (Unix), and a name with an accent or an emoji in a console line, a log line on the console or a command's output
    /// comes out as question marks when that is not UTF-8. Files the processes write (the log, the administration CLI's output files) are UTF-8 on their own.
    /// </summary>
    public static class ConsoleText
    {
        /// <summary>Sets the console's input and output encoding to UTF-8 without a byte order mark. A process with no console (a service, a redirected stream the platform will not change) keeps what it has.</summary>
        public static void UseUtf8()
        {
            UTF8Encoding utf8 = new UTF8Encoding(false);

            try
            {
                System.Console.OutputEncoding = utf8;
            }
            catch (Exception e) when (e is IOException || e is PlatformNotSupportedException || e is UnauthorizedAccessException)
            {
                // No console to change.
            }

            try
            {
                System.Console.InputEncoding = utf8;
            }
            catch (Exception e) when (e is IOException || e is PlatformNotSupportedException || e is UnauthorizedAccessException)
            {
            }
        }
    }
}
