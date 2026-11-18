using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Admin
{
    /// <summary>The exit codes of halcyon-admin (docs/admin-cli.md).</summary>
    internal static class ExitCodes
    {
        /// <summary>The command did what was asked.</summary>
        public const int Ok = 0;

        /// <summary>Anything that went wrong: the server answered an error, could not be reached, or a change was made but its revocation of tokens failed.</summary>
        public const int Error = 1;

        /// <summary>The command line is wrong: an unknown command or option, a missing or malformed argument; nothing was sent.</summary>
        public const int Usage = 2;

        /// <summary>The server refused the token (401) or the token does not allow the command (403).</summary>
        public const int NotAuthorised = 3;

        /// <summary>Interrupted (Ctrl-C) at a prompt or before anything was sent, as a shell reports a process that SIGINT ended.</summary>
        public const int Interrupted = 130;
    }

    /// <summary>A problem with the command line or its inputs, found before anything is sent: exit code 2.</summary>
    internal sealed class UsageException : Exception
    {
        public UsageException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Everything the client touches outside itself: the terminal, the environment and the network. The real one is <see cref="System"/>; tests give it
    /// buffers, a fixed environment and a handler that talks to an in-process server.
    /// </summary>
    internal sealed class CliEnvironment
    {
        public TextWriter Out { get; init; }

        public TextWriter Error { get; init; }

        public TextReader In { get; init; }

        /// <summary>Whether standard input is a terminal that a person types at (so a prompt makes sense).</summary>
        public bool InputIsTerminal { get; init; }

        /// <summary>Whether standard output is a terminal (so a token printed there stays in a scrollback).</summary>
        public bool OutputIsTerminal { get; init; }

        public Func<string, string> GetVariable { get; init; } = _ => null;

        /// <summary>Asks for a secret at the terminal without echoing it; returns null when there is no terminal to ask at.</summary>
        public Func<string, CancellationToken, string> ReadSecret { get; init; } = (_, _) => null;

        /// <summary>The handler the HTTP client sends through; null for the real network (a handler that never follows a redirect and uses no proxy).</summary>
        public HttpMessageHandler Handler { get; init; }

        /// <summary>Waits between a request and its retry; tests make it instant.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (span, cancel) => Task.Delay(span, cancel);

        /// <summary>Whether the operating system keeps file permissions (so a token file's mode means something).</summary>
        public bool HasUnixPermissions { get; init; } = !OperatingSystem.IsWindows();

        public static CliEnvironment System()
        {
            return new CliEnvironment
            {
                Out = Console.Out,
                Error = Console.Error,
                In = Console.In,
                InputIsTerminal = !Console.IsInputRedirected,
                OutputIsTerminal = !Console.IsOutputRedirected,
                GetVariable = Environment.GetEnvironmentVariable,
                ReadSecret = ReadFromTerminal,
            };
        }

        /// <summary>Reads a line from the terminal without echo. Prompts on standard error so that standard output stays the answer.</summary>
        private static string ReadFromTerminal(string prompt, CancellationToken cancel)
        {
            if (Console.IsInputRedirected)
                return null;

            Console.Error.Write(prompt);
            StringBuilder text = new StringBuilder();
            while (true)
            {
                // Wait for a key in short steps, so that Ctrl-C (which sets the token) ends the prompt; a blocked ReadKey would not notice it.
                while (!Console.KeyAvailable)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        Console.Error.WriteLine();
                        throw new OperationCanceledException(cancel);
                    }
                    Thread.Sleep(20);
                }

                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                    break;
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (text.Length > 0)
                        text.Length--;
                    continue;
                }
                if (key.KeyChar != '\0' && !char.IsControl(key.KeyChar))
                    text.Append(key.KeyChar);
            }
            Console.Error.WriteLine();
            return text.ToString();
        }
    }
}
