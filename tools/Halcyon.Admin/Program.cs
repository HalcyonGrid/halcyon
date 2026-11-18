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
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cancel.Cancel();
            };

            return await AdminCli.RunAsync(args, CliEnvironment.System(), cancel.Token);
        }
    }
}
