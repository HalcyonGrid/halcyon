using System;

namespace Halcyon.Framework.Console
{
    /// <summary>
    /// Chooses the console of a grid server: <see cref="LocalConsole"/>, which moves the cursor and so needs a terminal
    /// that answers cursor queries, or the plain line-by-line <see cref="CommandConsole"/> when <c>TERM=dumb</c>.
    /// A container with <c>tty: true</c> that nobody is attached to, or that is attached through a plain pipe, has no such
    /// terminal; the Compose grids set TERM=dumb on the user server so that <c>docker attach</c> gives a working prompt.
    /// </summary>
    public static class ConsoleFactory
    {
        public static CommandConsole Create(string defaultPrompt)
        {
            if (String.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase))
                return new CommandConsole(defaultPrompt);

            return new LocalConsole(defaultPrompt);
        }
    }
}
