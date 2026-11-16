using System;
using System.Collections.Generic;
using Halcyon.Configuration;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// The settings every service built on the host has, read from <c>[Section]</c>: <c>listen_address</c>, <c>port</c>,
    /// <c>token</c> and <c>shutdown_drain_seconds</c>. A service derives from it, reads its own keys in
    /// <see cref="ReadFrom"/> and adds its own sentences to <see cref="Problems"/>.
    /// </summary>
    public abstract class ServiceSettings
    {
        public const int MinimumTokenLength = 16;

        protected ServiceSettings(string section, int defaultPort)
        {
            throw new NotImplementedException();
        }

        public string Section { get { throw new NotImplementedException(); } }
        public string ListenAddress { get; set; }
        public int Port { get; set; }
        public string Token { get; set; }
        public TimeSpan ShutdownDrain { get; set; }

        public string EnvironmentName(string key)
        {
            throw new NotImplementedException();
        }

        public virtual void ReadFrom(IConfigSource source)
        {
            throw new NotImplementedException();
        }

        public virtual IEnumerable<string> Problems()
        {
            throw new NotImplementedException();
        }
    }
}
