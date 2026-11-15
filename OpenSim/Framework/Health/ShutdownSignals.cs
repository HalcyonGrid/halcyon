using System;
using System.Runtime.InteropServices;

namespace OpenSim.Framework.Health
{
    /// <summary>
    /// Runs one callback when the process is asked to stop: SIGTERM (what <c>docker stop</c>, Kubernetes
    /// and a service manager send) or SIGINT (Ctrl-C). On Windows only Ctrl-C applies.
    /// </summary>
    public sealed class ShutdownSignals : IDisposable
    {
        private PosixSignalRegistration m_sigterm;
        private PosixSignalRegistration m_sigint;
        private ConsoleCancelEventHandler m_cancelKeyPress;

        /// <param name="onSignal">Called once per signal on a thread-pool thread; the signal is
        /// consumed, so the process stays up until the callback ends it.</param>
        public ShutdownSignals(Action<string> onSignal)
        {
            try
            {
                m_sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
                {
                    context.Cancel = true;
                    onSignal("SIGTERM");
                });

                m_sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
                {
                    context.Cancel = true;
                    onSignal("SIGINT");
                });
            }
            catch (PlatformNotSupportedException)
            {
            }

            if (m_sigint == null)
            {
                m_cancelKeyPress = (sender, args) =>
                {
                    args.Cancel = true;
                    onSignal("Ctrl-C");
                };
                System.Console.CancelKeyPress += m_cancelKeyPress;
            }
        }

        public void Dispose()
        {
            if (m_sigterm != null)
                m_sigterm.Dispose();
            if (m_sigint != null)
                m_sigint.Dispose();
            if (m_cancelKeyPress != null)
                System.Console.CancelKeyPress -= m_cancelKeyPress;
        }
    }
}
