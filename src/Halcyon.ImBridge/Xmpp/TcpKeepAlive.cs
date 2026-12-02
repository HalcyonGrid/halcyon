using System;
using System.Net.Sockets;
using log4net;

namespace Halcyon.ImBridge.Xmpp
{
    /// <summary>
    /// Keep-alive on the XMPP stream's socket (brief 41 review fix 1). The application-level ping is off by default (the server routes its answer to one of several copies at random), so
    /// nothing else notices a half-open connection: a silent network cut leaves the server routing about half the phone's stanzas into a connection nobody reads. Probes after
    /// <c>time</c> of silence, every 10 seconds, three times: the kernel gives the connection up after <c>time + 30</c> seconds (60 with the default 30), the read fails, and the stream
    /// reconnects. On Linux the user timeout (<c>TCP_USER_TIMEOUT</c>, option 18, not in <see cref="SocketOptionName"/>) is set to the same figure, which covers data sent and never
    /// acknowledged. Every option is best effort: a platform or a socket that cannot take one is logged once by type and the connection goes on without it. Zero changes nothing.
    /// </summary>
    internal static class TcpKeepAlive
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(TcpKeepAlive));
        private const int ProbeIntervalSeconds = 10;
        private const int ProbeCount = 3;
        private const int IpProtoTcp = 6;
        private const int TcpUserTimeoutOption = 18;

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "setsockopt", SetLastError = true)]
        private static extern int SetSockOpt(int fd, int level, int name, ref int value, uint length);

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
        private static extern int GetSockOpt(int fd, int level, int name, ref int value, ref uint length);

        /// <summary>Reads <c>TCP_USER_TIMEOUT</c> in milliseconds back from a socket (Linux only; -1 when it cannot be read). .NET maps option names to native ones and has none for this, so it is a raw call.</summary>
        internal static int ReadUserTimeout(Socket socket)
        {
            try
            {
                int value = 0;
                uint length = 4;
                return GetSockOpt((int)socket.SafeHandle.DangerousGetHandle(), IpProtoTcp, TcpUserTimeoutOption, ref value, ref length) == 0 ? value : -1;
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is ObjectDisposedException)
            {
                return -1;
            }
        }

        /// <summary>The seconds after which a silent peer is given up for a keep-alive time of <paramref name="time"/>.</summary>
        public static TimeSpan DetectionTime(TimeSpan time)
        {
            return time + TimeSpan.FromSeconds(ProbeIntervalSeconds * ProbeCount);
        }

        public static void Apply(Socket socket, TimeSpan time)
        {
            if (time <= TimeSpan.Zero)
                return;

            int seconds = (int)Math.Max(1, Math.Round(time.TotalSeconds));
            try
            {
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, seconds);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, ProbeIntervalSeconds);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, ProbeCount);
            }
            catch (Exception e) when (e is SocketException || e is ObjectDisposedException || e is PlatformNotSupportedException || e is ArgumentException)
            {
                Log.Warn("[IM BRIDGE] TCP keep-alive could not be set on the XMPP stream (" + e.GetType().Name + "); a half-open connection is then noticed only by the ping, if it is on.");
                return;
            }

            if (!OperatingSystem.IsLinux())
                return;
            try
            {
                int milliseconds = (int)DetectionTime(TimeSpan.FromSeconds(seconds)).TotalMilliseconds;
                if (SetSockOpt((int)socket.SafeHandle.DangerousGetHandle(), IpProtoTcp, TcpUserTimeoutOption, ref milliseconds, 4) != 0)
                    Log.Warn("[IM BRIDGE] TCP_USER_TIMEOUT could not be set on the XMPP stream (error " + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + ").");
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is ObjectDisposedException || e is SocketException)
            {
                Log.Warn("[IM BRIDGE] TCP_USER_TIMEOUT could not be set on the XMPP stream (" + e.GetType().Name + ").");
            }
        }
    }
}
