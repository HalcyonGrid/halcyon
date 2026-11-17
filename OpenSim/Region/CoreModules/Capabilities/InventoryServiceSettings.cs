using System;
using Halcyon.Configuration;

namespace OpenSim.Region.CoreModules.Capabilities
{
    public sealed class InventoryServiceSettings
    {
        public string PublicUrl { get; private set; }
        public string ControlUrl { get; private set; }
        public string Token { get; private set; }
        public string Problem { get; private set; }

        public static InventoryServiceSettings Read(IConfigSource source)
        {
            throw new NotImplementedException();
        }
    }
}
