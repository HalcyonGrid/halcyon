using System;

namespace Halcyon.ImBridge.Xmpp
{
    /// <summary>
    /// What the component stream needs to connect (docs/in-world-messaging.md section 12.1). The secret is held for the handshake and never logged; every
    /// number has a default that suits a server on the same network and a test shortens them.
    /// </summary>
    internal sealed class ComponentOptions
    {
        /// <summary>The XMPP server's address (<c>xmpp_server_host</c>).</summary>
        public string Host { get; set; } = "localhost";

        /// <summary>The component listener's port (<c>xmpp_component_port</c>, 5275).</summary>
        public int Port { get; set; } = 5275;

        /// <summary>The domain the component answers for (<c>xmpp_component_domain</c>): the <c>to</c> of the stream header.</summary>
        public string Domain { get; set; } = "avatars.localhost";

        /// <summary>The server's own domain (<c>xmpp_domain</c>), where the application-level ping goes.</summary>
        public string ServerDomain { get; set; } = "localhost";

        /// <summary>The shared secret of the component listener's <c>hosts</c> entry. Never logged.</summary>
        public string Secret { get; set; } = String.Empty;

        /// <summary>The first wait after a lost connection; it doubles up to <see cref="ReconnectMaximum"/> (<c>reconnect_min_seconds</c>, 1).</summary>
        public TimeSpan ReconnectMinimum { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>The longest wait between attempts (<c>reconnect_max_seconds</c>, 30).</summary>
        public TimeSpan ReconnectMaximum { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>How long connecting, sending the header and getting the handshake answered may take (10 seconds).</summary>
        public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>How long one write may take before the connection is given up as dead (10 seconds).</summary>
        public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>How long a clean stop waits for the server to answer the closing tag (1 second).</summary>
        public TimeSpan CloseGrace { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>How often the component pings the server's domain (<c>ping_interval_seconds</c>, 15). Zero turns the check off.</summary>
        public TimeSpan PingInterval { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>How long a ping may go unanswered before the connection is dropped and made again (<c>ping_timeout_seconds</c>, 5).</summary>
        public TimeSpan PingTimeout { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>TCP keep-alive time on the stream's socket (<c>tcp_keepalive_seconds</c>, 30; zero turns it off). Interval 10 s and 3 retries are fixed.</summary>
        public TimeSpan TcpKeepAlive { get; set; } = TimeSpan.Zero;

        /// <summary>
        /// The most bytes that may arrive between two stanza boundaries (262144, the largest stanza the server's listener accepts as configured in
        /// docs/in-world-messaging.md): a peer that sends more without finishing a stanza ends the connection, so one hostile stanza costs one connection and
        /// never the process.
        /// </summary>
        public int MaxStanzaBytes { get; set; } = 262144;

        /// <summary>The deepest a stanza may nest (16); deeper ends the connection.</summary>
        public int MaxStanzaDepth { get; set; } = 16;
    }
}
