using System;
using System.Collections;
using System.Collections.Generic;
using Halcyon.Configuration;

namespace Halcyon.ServiceHost
{
    /// <summary>The configuration layers of a service: its file, then the environment, then the command line.</summary>
    public static class ServiceConfiguration
    {
        public static ConfigSource Load(string[] args, string section, IEnumerable<string> commandLineKeys, string configFileName, string logTag,
            IDictionary environment)
        {
            throw new NotImplementedException();
        }
    }
}
