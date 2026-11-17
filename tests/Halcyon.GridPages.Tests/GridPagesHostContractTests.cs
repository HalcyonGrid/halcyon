using System.Collections;
using System.Collections.Generic;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;

namespace Halcyon.GridPages.Tests
{
    // A service built on the host inherits the host's contract by deriving from these classes and saying how it starts (docs/service-host.md,
    // "Testing a service"): the exit codes of a failed start-up, SIGTERM and the drain, a second SIGTERM, the environment and the command line,
    // and that no secret reaches the output.

    /// <summary>The grid pages executable, as a process: the host's process contract.</summary>
    public class GridPagesProcessContractTests : ServiceProcessContractTests
    {
        protected override ServiceProcessSpec Spec { get; } = new ServiceProcessSpec
        {
            Project = "Halcyon.GridPages",
            Section = GridPagesSettings.SectionName,
            Token = "grid-pages-process-test-token-01",
            ServiceRoute = "/gridpages/v1/service",
            Environment = new Dictionary<string, string>(),
        };
    }

    /// <summary>The grid pages definition, in process: the host's start-up failure contract.</summary>
    public class GridPagesStartupContractTests : ServiceStartupContractTests<GridPagesSettings>
    {
        protected override ServiceDefinition<GridPagesSettings> Definition { get { return GridPagesService.Definition; } }

        protected override string Token { get { return "grid-pages-startup-test-token-01"; } }

        protected override Hashtable ValidEnvironment()
        {
            return new Hashtable
            {
                { "HALCYON__GRIDPAGES__TOKEN", Token },
            };
        }
    }
}
