using System;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Admin
{
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            // What the tool prints and reads is UTF-8 whatever the terminal's locale says (brief 62): a name with an accent or an emoji in a table of users is not question marks.
            // (This tool references no server assembly, so it does not use Halcyon.Framework.ConsoleText.)
            try
            {
                Console.OutputEncoding = new System.Text.UTF8Encoding(false);
                Console.InputEncoding = new System.Text.UTF8Encoding(false);
            }
            catch (Exception e) when (e is System.IO.IOException || e is PlatformNotSupportedException || e is UnauthorizedAccessException)
            {
                // No console to change.
            }

            using CancellationTokenSource cancel = new CancellationTokenSource();
            int presses = 0;
            Console.CancelKeyPress += (_, e) =>
            {
                // The first Ctrl-C asks the tool to stop (a prompt ends, a request in flight is aborted); the second, for a read that does not notice, ends the process.
                if (Interlocked.Increment(ref presses) > 1)
                    return;
                e.Cancel = true;
                cancel.Cancel();
            };

            return await AdminCli.RunAsync(args, CliEnvironment.System(), cancel.Token);
        }
    }
}
