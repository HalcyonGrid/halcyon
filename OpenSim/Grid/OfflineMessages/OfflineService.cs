using System;
using Halcyon.ServiceHost;

namespace Halcyon.OfflineMessages
{
    public static class OfflineService
    {
        public const int Contract = 1;

        public static ServiceDefinition<OfflineSettings> Definition
        {
            get { throw new NotImplementedException(); }
        }
    }
}
