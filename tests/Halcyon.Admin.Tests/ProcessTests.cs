using System.Diagnostics;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>The built executable, as a process: its exit codes and what it writes where (standard output is the answer; warnings and errors are standard error).</summary>
    [TestFixture]
    public sealed class ProcessTests
    {
        private static async Task<(int Exit, string Out, string Error)> Run(string url, params string[] args)
        {
            ProcessStartInfo start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            start.ArgumentList.Add(typeof(AdminCli).Assembly.Location);
            foreach (string arg in args)
                start.ArgumentList.Add(arg);
            start.Environment["HALCYON_ADMIN_URL"] = url;
            start.Environment.Remove("HALCYON_ADMIN_TOKEN");
            start.Environment.Remove("HALCYON_ADMIN_TOKEN_FILE");

            using Process process = Process.Start(start);
            process.StandardInput.Close();
            Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (process.ExitCode, await output, await error);
        }

        [Test]
        public async Task TheExecutableAnswersWithItsContractedExitCodes()
        {
            using ServerFixture server = new ServerFixture();

            (int exit, string text, string error) = await Run(server.Url, "health", "--json");
            Assert.That(exit, Is.EqualTo(0), error);
            Assert.That(text, Does.Contain("\"status\": \"up\""));

            Assert.That((await Run(server.Url, "--version")).Out, Does.StartWith("halcyon-admin "));
            Assert.That((await Run(server.Url, "frobnicate")).Exit, Is.EqualTo(2));
            Assert.That((await Run(server.Url, "token", "whoami", "--token", new string('x', 64))).Exit, Is.EqualTo(3), "a token the server does not know");
            Assert.That((await Run(server.Url, "token", "whoami")).Exit, Is.EqualTo(2), "no token and no terminal to ask at");
            Assert.That((await Run("http://127.0.0.1:1", "health")).Exit, Is.EqualTo(1));
        }
    }
}
