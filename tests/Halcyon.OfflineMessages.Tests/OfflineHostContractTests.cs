using System.Collections;
using System.Collections.Generic;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;

namespace Halcyon.OfflineMessages.Tests
{
    // A service built on the host inherits the host's contract by deriving from these two classes and saying how it starts (docs/service-host.md,
    // "Testing a service"). Everything below the three lines of each is the host's: the exit codes of a failed start-up, SIGTERM and the drain, a
    // second SIGTERM, the environment and the command line, and that no secret reaches the output.

    /// <summary>The offline message service's executable, as a process: the host's process contract.</summary>
    public class OfflineProcessContractTests : ServiceProcessContractTests
    {
        protected override ServiceProcessSpec Spec { get; } = new ServiceProcessSpec
        {
            Project = "Halcyon.OfflineMessages",
            Section = OfflineSettings.SectionName,
            Token = "offline-process-test-token-0123",
            ServiceRoute = "/offline/v1/status",
            Environment = new Dictionary<string, string>
            {
                { "HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING", "Server=never-opened;Database=none;Password=process-test-db-password;" },
            },
        };
    }

    /// <summary>The offline message service's definition, in process: the host's start-up failure contract.</summary>
    public class OfflineStartupContractTests : ServiceStartupContractTests<OfflineSettings>
    {
        protected override ServiceDefinition<OfflineSettings> Definition { get { return OfflineService.Definition; } }

        protected override string Token { get { return "offline-startup-test-token-0123"; } }

        protected override Hashtable ValidEnvironment()
        {
            return new Hashtable
            {
                { "HALCYON__OFFLINEMESSAGES__TOKEN", Token },
                { "HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING", "Server=never-opened;Database=none;" },
            };
        }
    }
}
