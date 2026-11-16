using System;
using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.ServiceHost;

namespace Halcyon.OfflineMessages
{
    public sealed class OfflineSettings : ServiceSettings
    {
        public const string SectionName = "OfflineMessages";
        public const int DefaultPort = 8008;

        public OfflineSettings() : base(SectionName, DefaultPort)
        {
            throw new NotImplementedException();
        }

        public string CoreConnectionString { get; set; }

        public static OfflineSettings FromConfig(IConfigSource source)
        {
            throw new NotImplementedException();
        }
    }
}
