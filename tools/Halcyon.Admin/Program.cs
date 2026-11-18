using System;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Admin
{
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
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
