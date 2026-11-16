using System;
using System.Collections.Generic;
using Halcyon.Configuration;

namespace Halcyon.ServiceHost
{
    /// <summary>What a service tells <see cref="ServiceProgram"/> about itself.</summary>
    public sealed class ServiceDefinition<TSettings> where TSettings : ServiceSettings
    {
        public ServiceDefinition(string section, string logTag, string configFileName, Func<IConfigSource, TSettings> readSettings,
            Action<ServiceAppBuilder, TSettings> configure)
        {
            throw new NotImplementedException();
        }

        public string Section { get { throw new NotImplementedException(); } }
        public string LogTag { get { throw new NotImplementedException(); } }
        public string ConfigFileName { get { throw new NotImplementedException(); } }
        public Func<IConfigSource, TSettings> ReadSettings { get { throw new NotImplementedException(); } }
        public Action<ServiceAppBuilder, TSettings> Configure { get { throw new NotImplementedException(); } }
        public IReadOnlyList<string> CommandLineKeys { get; init; }
    }
}
