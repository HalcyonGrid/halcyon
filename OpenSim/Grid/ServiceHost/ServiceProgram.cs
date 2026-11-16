using System;
using System.Collections;

namespace Halcyon.ServiceHost
{
    /// <summary>The <c>Main</c> of a service: <c>return ServiceProgram.Run(args, definition);</c></summary>
    public static class ServiceProgram
    {
        public static int Run<TSettings>(string[] args, ServiceDefinition<TSettings> definition) where TSettings : ServiceSettings
        {
            throw new NotImplementedException();
        }

        internal static int Run<TSettings>(string[] args, ServiceDefinition<TSettings> definition, ServiceRunContext context) where TSettings : ServiceSettings
        {
            throw new NotImplementedException();
        }

        public static ServiceApp CreateApp<TSettings>(ServiceDefinition<TSettings> definition, TSettings settings) where TSettings : ServiceSettings
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>What a test replaces when it runs <see cref="ServiceProgram.Run"/> in its own process.</summary>
    internal sealed class ServiceRunContext
    {
        public IDictionary Environment { get; init; }
        public bool ConfigureLogging { get; init; } = true;
    }
}
