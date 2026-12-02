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
using System.Linq;
using log4net.Appender;
using log4net.Core;
using log4net.Filter;

namespace Halcyon.Framework.Console
{
    /// <summary>A rendered log line, as the console appender writes it: when it was logged (UTC), its level's name and its text (the layout's rendering, with the exception, and the layout's line ending).</summary>
    public delegate void LogLineDelegate(DateTime utc, string level, string text);

    /// <summary>
    /// Writes log information out onto the console
    /// </summary>
    public class AnsiConsoleAppender : AnsiColorTerminalAppender
    {
        private ConsoleBase m_console = null;

        public ConsoleBase Console
        {
            get { return m_console; }
            set { m_console = value; }
        }

        /// <summary>
        /// Raised with every line this appender accepts (its <c>Threshold</c> and filters have been applied), before the line is written: the log lines of the process and
        /// nothing a command wrote to the console, which does not pass through an appender. The admin API's log stream is its subscriber (<c>GET /v1/diagnostics/log</c>). It runs inside the
        /// logging call on whatever thread logged: a subscriber must not block, log or throw (a subscriber that throws is skipped for that line).
        /// </summary>
        public event LogLineDelegate LogLine;

        private volatile string[] m_alwaysShown = Array.Empty<string>();

        /// <summary>
        /// Names of loggers whose events this appender accepts <b>whatever its <c>Threshold</c></b> (its filters still apply): the admin API's audit logger, so that the level of the
        /// console, which an operator or <c>PUT /v1/diagnostics/log-level</c> may raise, can never hide the record of who did what. A container's only log is this appender's output.
        /// </summary>
        public void AlwaysShow(string loggerName)
        {
            if (String.IsNullOrEmpty(loggerName))
                throw new ArgumentException("A logger name is required.", nameof(loggerName));

            lock (this)
            {
                string[] names = m_alwaysShown;
                if (Array.IndexOf(names, loggerName) < 0)
                    m_alwaysShown = names.Append(loggerName).ToArray();
            }
        }

        /// <summary>The threshold is not applied to an event of an <see cref="AlwaysShow"/> logger; the filter chain is.</summary>
        protected override bool FilterEvent(LoggingEvent loggingEvent)
        {
            if (loggingEvent != null && Array.IndexOf(m_alwaysShown, loggingEvent.LoggerName) >= 0)
            {
                for (IFilter filter = FilterHead; filter != null; filter = filter.Next)
                {
                    switch (filter.Decide(loggingEvent))
                    {
                        case FilterDecision.Deny:
                            return false;
                        case FilterDecision.Accept:
                            return true;
                    }
                }
                return true;
            }

            return base.FilterEvent(loggingEvent);
        }

        override protected void Append(LoggingEvent le)
        {
            if (m_console != null)
                m_console.LockOutput();

            string loggingMessage = RenderLoggingEvent(le);

            LogLineDelegate subscribers = LogLine;
            if (subscribers != null)
            {
                foreach (LogLineDelegate subscriber in subscribers.GetInvocationList())
                {
                    try
                    {
                        subscriber(le.TimeStampUtc, le.Level?.Name, loggingMessage);
                    }
                    catch (Exception)
                    {
                        // A tap on the log is never worth losing a line of it for, and a log that fails to log has nowhere to say so.
                    }
                }
            }

            try
            {
                if (m_console != null)
                {
                    string level = "normal";

                    if (le.Level == Level.Error)
                        level = "error";
                    else if (le.Level == Level.Warn)
                        level = "warn";

                    m_console.Output(loggingMessage, level);
                }
                else
                {
                    if (!loggingMessage.EndsWith("\n", StringComparison.Ordinal))
                        System.Console.WriteLine(loggingMessage);
                    else
                        System.Console.Write(loggingMessage);
                }
            }
            catch (Exception e)
            {
                System.Console.WriteLine("Couldn't write out log message: {0}", e.ToString());
            }
            finally
            {
                if (m_console != null)
                    m_console.UnlockOutput();
            }
        }
    }
}
