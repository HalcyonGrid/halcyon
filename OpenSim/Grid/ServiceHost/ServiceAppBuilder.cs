using System;
using System.Collections.Generic;
using Halcyon.AdminApi;
using Halcyon.Configuration;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OpenSim.Framework.Health;

namespace Halcyon.ServiceHost
{
    /// <summary>Collects what a service adds to the host, then builds it.</summary>
    public sealed class ServiceAppBuilder
    {
        public ServiceAppBuilder(ServiceSettings settings, string logTag)
        {
            throw new NotImplementedException();
        }

        public ServiceSettings Settings { get { throw new NotImplementedException(); } }
        public HealthState Health { get { throw new NotImplementedException(); } }
        public long MaxRequestBodyBytes { get; set; }

        public HealthFlag AddStartupCheck(string name)
        {
            throw new NotImplementedException();
        }

        public ServiceAppBuilder ConfigureServices(Action<IServiceCollection> configure)
        {
            throw new NotImplementedException();
        }

        public ServiceAppBuilder MapRoutes(Action<IEndpointRouteBuilder> map)
        {
            throw new NotImplementedException();
        }

        public ServiceAppBuilder AdminApi(IEnumerable<AdminApiRouteGroup> groups, IConfigSource environment = null)
        {
            throw new NotImplementedException();
        }

        public ServiceApp Build()
        {
            throw new NotImplementedException();
        }
    }
}
