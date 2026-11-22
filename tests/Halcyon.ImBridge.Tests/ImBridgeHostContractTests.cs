using System.Collections;
using System.Collections.Generic;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;

namespace Halcyon.ImBridge.Tests
{
    // A service built on the host inherits the host's contract by deriving from these classes and saying how it starts (docs/service-host.md,
    // "Testing a service"): the exit codes of a failed start-up, SIGTERM and the drain, a second SIGTERM, the environment and the command line,
    // and that no secret reaches the output. The XMPP server named below does not exist (a name under .invalid never resolves, and no value here may also appear in the host's own output, which the contract checks): the bridge's stream keeps trying and the process never depends on it.

    /// <summary>The bridge's executable, as a process: the host's process contract.</summary>
    public class ImBridgeProcessContractTests : ServiceProcessContractTests
    {
        protected override ServiceProcessSpec Spec { get; } = new ServiceProcessSpec
        {
            Project = "Halcyon.ImBridge",
            Section = ImBridgeSettings.SectionName,
            Token = "im-bridge-process-test-token-0123",
            ServiceRoute = "/im/v1/status",
            Environment = RequiredEnvironment(),
        };

        internal static Dictionary<string, string> RequiredEnvironment()
        {
            return new Dictionary<string, string>
            {
                { "HALCYON__IMBRIDGE__CORE_CONNECTION_STRING", "Server=never-opened;Database=none;Password=process-test-db-password;" },
                { "HALCYON__IMBRIDGE__OFFLINE_SECRET", "process-test-offline-secret-0123456789-abcdef" },
                { "HALCYON__IMBRIDGE__GRID_KEY", "process-test-grid-key-0123456789" },
                { "HALCYON__IMBRIDGE__SERVICE_AVATAR_ID", "11111111-2222-3333-4444-555555555555" },
                { "HALCYON__IMBRIDGE__XMPP_DOMAIN", "example.test" },
                { "HALCYON__IMBRIDGE__XMPP_SERVER_HOST", "xmpp-server.invalid" },
                { "HALCYON__IMBRIDGE__XMPP_COMPONENT_SECRET", "process-test-component-secret-0123" },
                { "HALCYON__IMBRIDGE__USER_SERVER_URL", "http://user-server.invalid:8002" },
                { "HALCYON__IMBRIDGE__GRID_SERVER_URL", "http://grid-server.invalid:8003" },
            };
        }
    }

    /// <summary>The bridge's definition, in process: the host's start-up failure contract.</summary>
    public class ImBridgeStartupContractTests : ServiceStartupContractTests<ImBridgeSettings>
    {
        protected override ServiceDefinition<ImBridgeSettings> Definition { get { return ImBridgeService.Definition; } }

        protected override string Token { get { return "im-bridge-startup-test-token-0123"; } }

        protected override Hashtable ValidEnvironment()
        {
            Hashtable environment = new Hashtable { { "HALCYON__IMBRIDGE__TOKEN", Token } };
            foreach (KeyValuePair<string, string> pair in ImBridgeProcessContractTests.RequiredEnvironment())
                environment[pair.Key] = pair.Value;
            return environment;
        }
    }
}
