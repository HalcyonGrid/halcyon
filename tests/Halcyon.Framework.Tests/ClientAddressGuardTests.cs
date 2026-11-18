using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Simulator.Tests.Metrics;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Brief 35 stage 2 guards, read from the source: the 31 trust-guarded handlers of the user server decide by the address that
    /// <c>OSHttpRequest.RemoteIPEndPoint</c> gives (one function, <c>ForwardedAddress.Resolve</c>), and nothing else parses a forwarded header.
    /// A handler that read the peer, or the header, itself would be a way around the rule and fails here.
    /// </summary>
    [TestFixture]
    public class ClientAddressGuardTests
    {
        private static string Root()
        {
            return MetricsCatalog.RepositoryRoot();
        }

        private static string[] Sources(string relative)
        {
            return Directory.EnumerateFiles(Path.Combine(Root(), relative), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                .ToArray();
        }

        private static readonly Regex s_call = new Regex(@"IsTrustedPeer\(([^)]*(?:\([^)]*\))?[^)]*)\)", RegexOptions.Compiled);

        [Test]
        public void ThereAreThirtyOneTrustGuardedHandlersAndEachReadsTheAddressTheRequestResolved()
        {
            string[] files = Sources(Path.Combine("src", "Halcyon.UserServer"));
            var calls = files.SelectMany(f => s_call.Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Argument: m.Groups[1].Value.Trim()))).ToList();

            Assert.That(calls, Has.Count.EqualTo(31), "the 31 handlers of docs/security.md; a new one is added to the table there and to UserServerForwardedAddressTests");
            Assert.That(calls.Where(c => c.Argument != "remoteClient" && c.Argument != "httpRequest.RemoteIPEndPoint"), Is.Empty,
                "a handler decides by the address the dispatcher handed it, which is the resolved client, never by anything it read itself");
            Assert.That(calls.GroupBy(c => c.File).ToDictionary(g => g.Key, g => g.Count()), Is.EquivalentTo(new System.Collections.Generic.Dictionary<string, int>
            {
                { "UserManager.cs", 11 }, { "UserServerAvatarAppearanceModule.cs", 8 }, { "MessageServersConnector.cs", 7 }, { "UserServerFriendsModule.cs", 5 },
            }));
        }

        [Test]
        public void NoUserServerCodeReadsThePeerOrAForwardedHeaderItself()
        {
            foreach (string file in Sources(Path.Combine("src", "Halcyon.UserServer")))
            {
                string text = File.ReadAllText(file);

                Assert.That(text, Does.Not.Contain("Request.RemoteEndPoint"), file);
                Assert.That(text, Does.Not.Contain("RemoteIpAddress"), file);
                Assert.That(text, Does.Not.Contain("ForwardedAddress.Resolve"), file + ": the resolver is called by OSHttpRequest, once per request");
            }
        }

        [Test]
        public void OnlyTheResolverAndTheOldPassThroughNameTheForwardedHeader()
        {
            // The two raw copies of the header (Params[3] of an XML-RPC request) predate this and no handler reads them; the resolver is the one parser.
            string[] allowed = { "ForwardedAddress.cs", "BaseHttpServer.cs", "XmlRpcStreamHandler.cs", "OSHttpRequest.cs", "Main.cs" };
            string[] roots = { "src" };

            var named = roots.SelectMany(r => Sources(r))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "Tests" + Path.DirectorySeparatorChar))
                .Where(f => File.ReadAllText(f).IndexOf("X-Forwarded-For", System.StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(Path.GetFileName)
                .Distinct()
                .ToList();

            Assert.That(named.Except(allowed), Is.Empty, "another file names X-Forwarded-For: it must go through ForwardedAddress.Resolve instead");
        }

        [Test]
        public void NoHandlerOfTheUserServerReadsTheRawForwardedParameter()
        {
            // The grid-server projects (the ones that were under the old grid folder): an empty list would pass vacuously, so it is asserted not empty.
            string[] gridServers = { "GridPages", "GridServer", "ImBridge", "InventoryServer", "MessagingServer", "OfflineMessages", "ServiceHost", "UserServer" };
            string[] gridFiles = gridServers.SelectMany(p => Sources(Path.Combine("src", "Halcyon." + p))).ToArray();

            Assert.That(gridFiles, Is.Not.Empty, "the grid-server folders under src/ were not found");

            foreach (string file in gridFiles)
            {
                string text = File.ReadAllText(file);

                Assert.That(text, Does.Not.Contain("ParamsGeneric[3]"), file);
                Assert.That(text, Does.Not.Contain("Params[3]"), file);
            }
        }

        [Test]
        public void TheDocsListEveryTrustGuardedHandler()
        {
            string docs = File.ReadAllText(Path.Combine(Root(), "docs", "security.md"));
            string[] handlers =
            {
                "get_user_by_name", "get_user_by_uuid", "get_avatar_picker_avatar", "update_user_current_region", "logout_of_simulator", "get_agent_by_uuid",
                "update_user_profile", "get_user_preferences", "save_user_preferences", "get_avatar_appearance", "get_bot_outfit", "update_avatar_appearance",
                "add_bot_outfit", "remove_bot_outfit", "get_bot_outfits_by_owner", "get_cached_baked_textures", "set_cached_baked_textures", "region_startup",
                "region_shutdown", "agent_location", "agent_leaving", "register_messageserver", "agent_change_region", "deregister_messageserver",
                "add_new_user_friend", "remove_user_friend", "update_user_friend_perms", "get_user_friend_list", "/users/", "/usersessions/", "/get_user_friend_list2/",
            };

            Assert.That(handlers.Length, Is.EqualTo(31));
            Assert.That(handlers.Where(h => !docs.Contains("`" + h + "`")), Is.Empty, "a handler missing from the table in docs/security.md");
        }
    }
}
