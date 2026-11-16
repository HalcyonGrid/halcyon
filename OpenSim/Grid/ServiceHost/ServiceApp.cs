using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using OpenSim.Framework.Health;

namespace Halcyon.ServiceHost
{
    /// <summary>A service's HTTP side, built by <see cref="ServiceAppBuilder"/>.</summary>
    public sealed class ServiceApp : IAsyncDisposable, IDisposable
    {
        public HealthState Health { get { throw new NotImplementedException(); } }
        public AdminApiServer AdminApiServer { get { throw new NotImplementedException(); } }
        public IReadOnlyCollection<string> Addresses { get { throw new NotImplementedException(); } }

        public void Start()
        {
            throw new NotImplementedException();
        }

        public void Stop()
        {
            throw new NotImplementedException();
        }

        public ValueTask DisposeAsync()
        {
            throw new NotImplementedException();
        }

        public void Dispose()
        {
            throw new NotImplementedException();
        }
    }
}
