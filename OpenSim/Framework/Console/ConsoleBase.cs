/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Threading;
using log4net;

namespace Halcyon.Framework.Console
{
    public class ConsoleBase
    {
//        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected string prompt = "# ";

        public object ConsoleScene { get; set; }

        public string DefaultPrompt { get; set; }

        public ConsoleBase(string defaultPrompt)
        {
            DefaultPrompt = defaultPrompt;
        }

        /// <summary>
        /// derive an ansi color from a string, ignoring the darker colors.
        /// This is used to help automatically bin component tags with colors
        /// in various print functions.
        /// </summary>
        /// <param name="input">arbitrary string for input</param>
        /// <returns>an ansii color</returns>
        protected virtual ConsoleColor DeriveColor(string input)
        {
            return ConsoleColor.White;
        }

        /// <summary>
        /// Sends a warning to the current console output
        /// </summary>
        /// <param name="format">The message to send</param>
        /// <param name="args">WriteLine-style message arguments</param>
        public void Warn(string format, params object[] args)
        {
            WriteNewLine(ConsoleColor.Yellow, format, args);
        }

        /// <summary>
        /// Sends a warning to the current console output
        /// </summary>
        /// <param name="sender">The module that sent this message</param>
        /// <param name="format">The message to send</param>
        /// <param name="args">WriteLine-style message arguments</param>
        public void Warn(string sender, string format, params object[] args)
        {
            WriteNewLine(DeriveColor(sender), sender, ConsoleColor.Yellow, format, args);
        }

        /// <summary>
        /// Sends a notice to the current console output
        /// </summary>
        /// <param name="format">The message to send</param>
        /// <param name="args">WriteLine-style message arguments</param>
        public void Notice(string format, params object[] args)
        {
            WriteNewLine(ConsoleColor.White, format, args);
        }

        /// <summary>
        /// Sends a notice to the current console output
        /// </summary>
        /// <param name="sender">The module that sent this message</param>
        /// <param name="format">The message to send</param>
        /// <param name="args">WriteLine-style message arguments</param>
        public void Notice(string sender, string format, params object[] args)
        {
            WriteNewLine(DeriveColor(sender), sender, ConsoleColor.White, format, args);
        }
        /// <summary>
        /// Sends an error to the current console output
        /// </summary>
        /// <param name="format">The message to send</param>
        /// <param name="args">WriteLine-style message arguments</param>
        public void Error(string format, params object[] args)
        {
            WriteNewLine(ConsoleColor.Red, format, args);
        }

        /// <summary>
        /// Sends an error to the current console output
        /// </summary>
        /// <param name="sender">The module that sent this message</param>
        /// <param name="format">The message to send</param>
        /// <param name="args">WriteLine-style message arguments</param>
        public void Error(string sender, string format, params object[] args)
        {
            WriteNewLine(DeriveColor(sender), sender, ConsoleColor.Red, format, args);
        }

        /// <summary>
        /// Sends a status message to the current console output
        /// </summary>
        /// <param name="format">The message to send</param>
        /// <param name="args">WriteLine-style message arguments</param>
        public void Status(string format, params object[] args)
        {
            WriteNewLine(ConsoleColor.Blue, format, args);
        }

        /// <summary>
        /// Sends a status message to the current console output
        /// </summary>
        /// <param name="sender">The module that sent this message</param>
        /// <param name="format">The message to send</param>
        /// <param name="args">WriteLine-style message arguments</param>
        public void Status(string sender, string format, params object[] args)
        {
            WriteNewLine(DeriveColor(sender), sender, ConsoleColor.Blue, format, args);
        }

        public void Debug(string format, params object[] args)
        {
            WriteNewLine(ConsoleColor.Gray, format, args);
        }

        public void Debug(string sender, string format, params object[] args)
        {
            WriteNewLine(DeriveColor(sender), sender, ConsoleColor.Gray, format, args);
        }

        protected virtual void WriteNewLine(ConsoleColor senderColor, string sender, ConsoleColor color, string format, params object[] args)
        {
            WritePrefixLine(senderColor, sender);
            string text = Render(format, args);
            WriteConsoleLine(color, "{0}", ConsoleRedaction.ForTerminal(text));
            LineWritten("[" + (sender ?? String.Empty).ToUpper() + "] " + text);
        }

        protected virtual void WriteNewLine(ConsoleColor color, string format, params object[] args)
        {
            string text = Render(format, args);
            WriteConsoleLine(color, "{0}", ConsoleRedaction.ForTerminal(text));
            LineWritten(text);
        }

        /// <summary>
        /// A line written by <see cref="Notice(string, object[])"/>, <see cref="Warn(string, object[])"/> and the like, which bypass
        /// <see cref="Output(string)"/>: a console that reports its output (<see cref="CommandConsole"/>'s output event) reports these too.
        /// </summary>
        protected virtual void LineWritten(string text)
        {
        }

        private static string Render(string format, object[] args)
        {
            if (format == null)
                return String.Empty;
            if (args == null)
                return format;
            try
            {
                return String.Format(format, args);
            }
            catch (FormatException)
            {
                return format;
            }
        }

        private static readonly AsyncLocal<bool> s_inputUnavailable = new AsyncLocal<bool>();

        /// <summary>
        /// While the returned scope is open, on this thread and the work it starts, a command that prompts for input
        /// (<see cref="CmdPrompt(string)"/>, <see cref="PasswdPrompt"/>) gets <see cref="ConsoleInputUnavailableException"/> instead of
        /// reading the terminal: a command run on behalf of someone who is not at the terminal (the admin API) must not wait for, or
        /// take, what the operator types.
        /// </summary>
        public static IDisposable WithoutInput()
        {
            bool previous = s_inputUnavailable.Value;
            s_inputUnavailable.Value = true;
            return new InputScope(previous);
        }

        /// <summary>Whether input is unavailable here (<see cref="WithoutInput"/>).</summary>
        public static bool InputUnavailable
        {
            get { return s_inputUnavailable.Value; }
        }

        private sealed class InputScope : IDisposable
        {
            private readonly bool m_previous;

            public InputScope(bool previous)
            {
                m_previous = previous;
            }

            public void Dispose()
            {
                s_inputUnavailable.Value = m_previous;
            }
        }

        private static readonly AsyncLocal<bool> s_apiCaller = new AsyncLocal<bool>();

        /// <summary>
        /// While the returned scope is open, on this thread and the work it starts, a command line is run on behalf of a caller of
        /// the admin API: a command marked <see cref="ICommands.RestrictToTerminal"/> is refused
        /// (<see cref="CommandForbiddenException"/>) before it runs.
        /// </summary>
        public static IDisposable AsApiCaller()
        {
            bool previous = s_apiCaller.Value;
            s_apiCaller.Value = true;
            return new ApiCallerScope(previous);
        }

        /// <summary>Whether the command being run is for a caller of the admin API (<see cref="AsApiCaller"/>).</summary>
        public static bool IsApiCaller
        {
            get { return s_apiCaller.Value; }
        }

        private sealed class ApiCallerScope : IDisposable
        {
            private readonly bool m_previous;

            public ApiCallerScope(bool previous)
            {
                m_previous = previous;
            }

            public void Dispose()
            {
                s_apiCaller.Value = m_previous;
            }
        }

        private static void ThrowIfInputUnavailable(string prompt)
        {
            if (s_inputUnavailable.Value)
                throw new ConsoleInputUnavailableException(prompt);
        }

        protected virtual void WriteConsoleLine(ConsoleColor color, string format, params object[] args)
        {
            try
            {
                System.Console.WriteLine(format, args);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        protected virtual void WritePrefixLine(ConsoleColor color, string sender)
        {
            try
            {
                sender = sender.ToUpper();

                System.Console.WriteLine("[" + sender + "] ");

                System.Console.Write("[");

                System.Console.Write(sender);

                System.Console.Write("] \t");
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public virtual void LockOutput()
        {
        }

        public virtual void UnlockOutput()
        {
        }

        public virtual void Output(string text, string level)
        {
            Output(text);
        }

        public virtual void Output(string text)
        {
            System.Console.WriteLine(ConsoleRedaction.ForTerminal(text));
        }
        
        public virtual void OutputFormat(string format, params object[] components)
        {
            Output(string.Format(format, components));
        }

        public string CmdPrompt(string p)
        {
            ThrowIfInputUnavailable(p);
            return ReadLine(String.Format("{0}: ", p), false, true);
        }

        public string CmdPrompt(string p, string def)
        {
            ThrowIfInputUnavailable(p);
            string ret = ReadLine(String.Format("{0} [{1}]: ", p, def), false, true);
            if (String.IsNullOrEmpty(ret))
                ret = def;

            return ret;
        }
                
        public string CmdPrompt(string p, List<char> excludedCharacters)
        {
            bool itisdone = false;
            string ret = String.Empty;
            while (!itisdone)
            {
                itisdone = true;
                ret = CmdPrompt(p);
                
                foreach (char c in excludedCharacters)
                {
                    if (ret.Contains(c.ToString()))
                    {
                        System.Console.WriteLine("The character \"" + c.ToString() + "\" is not permitted.");
                        itisdone = false;
                    }
                }
            }

            return ret;
        }

        public string CmdPrompt(string p, string def, List<char> excludedCharacters)
        {
            bool itisdone = false;
            string ret = String.Empty;
            while (!itisdone)
            {
                itisdone = true;
                ret = CmdPrompt(p, def);
                
                if (String.IsNullOrEmpty(ret))
                {
                    ret = def;
                }
                else
                {
                    foreach (char c in excludedCharacters)
                    {
                        if (ret.Contains(c.ToString()))
                        {
                            System.Console.WriteLine("The character \"" + c.ToString() + "\" is not permitted.");
                            itisdone = false;
                        }
                    }
                }
            }

            return ret;
        }

        // Displays a command prompt and returns a default value, user may only enter 1 of 2 options
        public string CmdPrompt(string prompt, string defaultresponse, List<string> options)
        {
            bool itisdone = false;
            string optstr = String.Empty;
            foreach (string s in options)
                optstr += " " + s;

            string temp = CmdPrompt(prompt, defaultresponse);
            while (itisdone == false)
            {
                if (options.Contains(temp))
                {
                    itisdone = true;
                }
                else
                {
                    System.Console.WriteLine("Valid options are" + optstr);
                    temp = CmdPrompt(prompt, defaultresponse);
                }
            }
            return temp;
        }

        // Displays a prompt and waits for the user to enter a string, then returns that string
        // (Done with no echo and suitable for passwords)
        public string PasswdPrompt(string p)
        {
            ThrowIfInputUnavailable(p);
            return ReadLine(String.Format("{0}: ", p), false, false);
        }

        public virtual string ReadLine(string p, bool isCommand, bool e)
        {
            System.Console.Write("{0}", p);
            string cmdinput = System.Console.ReadLine();

            return cmdinput;
        }
    }

    /// <summary>
    /// A command asked for input where none can be given (<see cref="ConsoleBase.WithoutInput"/>): it must be given every
    /// argument on its command line.
    /// </summary>
    public sealed class ConsoleInputUnavailableException : InvalidOperationException
    {
        public ConsoleInputUnavailableException(string prompt)
            : base("The command asked for input (\"" + prompt + "\"), which cannot be given here; give every argument on the command line.")
        {
            Prompt = prompt;
        }

        /// <summary>What the command asked for (the prompt's text, written by the command's code).</summary>
        public string Prompt { get; }
    }

    /// <summary>
    /// A command that an API caller may not run (<see cref="ICommands.RestrictToTerminal"/>) was asked for through the API.
    /// Nothing ran.
    /// </summary>
    public sealed class CommandForbiddenException : InvalidOperationException
    {
        public CommandForbiddenException(string command)
            : base("The command \"" + command + "\" can only be run at the console, not through the admin API.")
        {
            Command = command;
        }

        /// <summary>The command as it was registered ("config set").</summary>
        public string Command { get; }
    }
}
