using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Halcyon.Simulator.Tests.Metrics;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A capability path, an uploader URL, a session id, a circuit code, a token, a nonce or a pairing code is a bearer secret, and a bearer secret from a pseudo-random generator
    /// (<see cref="Random"/>, <c>Util.RandomClass</c>, anything seeded from the clock) can be predicted from a few outputs. Two rules hold that at the source.
    ///
    /// <b>1. Every use of a pseudo-random source in <c>src/</c> is accounted for.</b> The sources are <c>Util.RandomClass</c>, <c>new Random(...)</c>, <c>Random.Shared</c> and
    /// <c>System.Random</c>. Each occurrence (comments and strings are not code) must match an entry of <see cref="Allowed"/>, which names the file, the line and the <i>reason it is not a
    /// secret</i>; an occurrence with no entry fails, and so does an entry that matches nothing (the list stays honest). A new use is either a secret (use
    /// <c>RandomNumberGenerator</c>, or <c>UUID.Random()</c>, which is <c>Guid.NewGuid()</c>) or gets an entry with its reason, written by someone who decided.
    ///
    /// <b>2. The files that mint secrets hold none at all</b> (<see cref="SecretMinters"/>): no allow-list entry can exempt them.
    /// </summary>
    [TestFixture]
    public class RandomnessGuardTests
    {
        private static readonly Regex s_source = new Regex(@"\bRandomClass\b|\bnew\s+Random\s*\(|\bRandom\s*\.\s*Shared\b|\bSystem\s*\.\s*Random\b", RegexOptions.CultureInvariant);

        /// <summary>(file under src/, a regex that the line's code matches, why this is not a secret).</summary>
        private static readonly (string File, string Line, string Reason)[] Allowed =
        {
            ("Halcyon.Framework/Util.cs", @"public static Random RandomClass", "the definition: the shared pseudo-random source for non-secrets, documented as such"),
            ("Halcyon.Framework/Util.cs", @"get \{ return Random\.Shared; \}", "the definition: Random.Shared, thread-safe, for non-secrets"),
            ("Halcyon.AdminApi/Tokens/RespTokenStore.cs", @"Task\.Delay\(Random\.Shared", "retry back-off jitter"),
            ("Halcyon.Framework/Data/SimpleDB/MySQLSimpleDB.cs", @"_rand = Random\.Shared", "retry back-off jitter"),
            ("Halcyon.Framework/Data/MySQL/Inventory/MysqlStorageImpl.cs", @"Thread\.Sleep\(Random\.Shared", "retry back-off jitter"),
            ("Halcyon.ImBridge/ImBridgeService.cs", @"Task\.Delay\(TimeSpan\.FromSeconds\(Random\.Shared", "sweep start jitter"),
            ("Halcyon.ImBridge/Xmpp/ComponentStream.cs", @"jittered = .*Random\.Shared", "reconnect back-off jitter"),
            ("Halcyon.UserServer/Modules/InviteSweeper.cs", @"TimeSpan\.FromSeconds\(120 \+ Random\.Shared", "sweep start jitter"),
            ("Halcyon.Framework/Data/MySQL/SignUpApplicationStore.cs", @"Thread\.Sleep\(Random\.Shared\.Next\(5, 40\)", "back-off jitter between two tries of a deadlocked statement"),
            ("Halcyon.Framework/Data/MySQL/SignUpInviteStore.cs", @"Thread\.Sleep\(Random\.Shared\.Next\(5, 40\)", "back-off jitter between two tries of a deadlocked statement"),
            ("Halcyon.OfflineMessages/OfflinePurgeService.cs", @"Random\.Shared\.NextDouble", "purge interval jitter"),
            ("Halcyon.OfflineMessages/OfflineStore.cs", @"Task\.Delay\(Random\.Shared", "retry back-off jitter"),
            ("Halcyon.Physics/JoltPrim.cs", @"DepenetrationRandom = Random\.Shared", "the size of a nudge that separates overlapping prims (a test seam: seeded in the physics tests)"),
            ("Halcyon.Region/ClientStack/LindenUDP/LLUDPClient.cs", @"_rand = Random\.Shared", "which outgoing queue is served first, so that none starves"),
            ("Halcyon.Region/CoreModules/Agent/BotManager/WanderingAction.cs", @"Util\.RandomClass\.NextDouble", "where a wandering bot walks to"),
            ("Halcyon.Region/CoreModules/Scripting/DynamicTexture/DynamicTextureModule.cs", "Util\\.RandomClass\\.Next\\(1, 10000\\)", "a display name (the asset's id is UUID.Random())"),
            ("Halcyon.Region/CoreModules/ServiceConnectors/Interregion/RESTInterregionComms.cs", @"Util\.RandomClass\.NextBytes", "the start of the nonce that de-duplicates an object hand-off retry between regions: an idempotency key, never checked as authority"),
            ("Halcyon.Region/CoreModules/World/Cloud/CloudModule.cs", @"m_rndnums = new Random", "weather"),
            ("Halcyon.Region/CoreModules/World/Wind/Plugins/SimpleRandomWind.cs", @"m_rndnums = new Random", "weather"),
            ("Halcyon.Region/Framework/Scenes/BinBVHAnimation.cs", @"Random rnd = new Random\(\)", "the content of a generated animation"),
            ("Halcyon.Region/Framework/Scenes/SurroundingRegionManager.cs", @"Util\.RandomClass\.Next\(NEIGHBOR", "when a region next reconciles with its neighbours (jitter)"),
            ("Halcyon.Region/Framework/Scenes/Scene.cs", @"Random random = new Random\(\)", "where local object ids start: local ids are in every object update the viewer is sent"),
            ("Halcyon.Region/Framework/Scenes/Scene.cs", @"Util\.RandomClass\.Next\(0, telehub", "which spawn point a telehub arrival is given"),
            ("Halcyon.Region/CoreModules/Avatar/Combat/DamageModule.cs", @"Util\.RandomClass\.Next\(0, hub\.SpawnPos", "which spawn point of the telehub an avatar is sent to when it dies (death action 2)"),
            ("Halcyon.Region/OptionalModules/World/TreePopulator/TreePopulatorModule.cs", @"Util\.RandomClass", "where trees grow and die"),
            ("Halcyon.Scripting/LSLSystemAPI.cs", @"s_random = Random\.Shared", "llFrand and llRound-style functions a script calls: a script's own dice, documented as not secure"),
            ("Halcyon.Scripting/LSLSystemAPI.cs", @"Random rand = new Random\(\)", "llListRandomize: a script's shuffle"),
        };

        /// <summary>Files (or folders, ending in /) under src/ that mint a capability, an uploader path, a session, a circuit code, a token, a nonce, a code or a script URL: no pseudo-random source in them at all.</summary>
        private static readonly string[] SecretMinters =
        {
            "Halcyon.Framework/CapsUtil.cs",
            "Halcyon.Framework/Communications/Capabilities/",
            "Halcyon.Framework/Communications/Services/",
            "Halcyon.Framework/Communications/UserProfileManager.cs",
            "Halcyon.Framework/Remoting.cs",
            "Halcyon.Framework/Security/",
            "Halcyon.AdminApi/Tokens/TokenRules.cs",
            "Halcyon.ImBridge/Messaging/PairingService.cs",
            "Halcyon.Scripting/IwAesV2.cs",
            "Halcyon.Region/CoreModules/Capabilities/",
            "Halcyon.Region/CoreModules/World/Environment/",
            "Halcyon.Region/CoreModules/Scripting/LSLHttp/",
            "Halcyon.Region/CoreModules/Agent/BotManager/BotClient.cs",
        };

        private static string SourceRoot()
        {
            return Path.Combine(MetricsCatalog.RepositoryRoot(), "src");
        }

        private static IEnumerable<string> Sources()
        {
            string root = SourceRoot();
            string obj = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
            string bin = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
            return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(obj) && !f.Contains(bin));
        }

        private static IEnumerable<(string File, int Line, string Code)> Occurrences()
        {
            string root = SourceRoot() + Path.DirectorySeparatorChar;
            foreach (string file in Sources())
            {
                string[] lines = LogSecretGuardTests.Code(File.ReadAllText(file)).Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    if (s_source.IsMatch(lines[i]))
                        yield return (file.Substring(root.Length).Replace(Path.DirectorySeparatorChar, '/'), i + 1, lines[i].Trim());
                }
            }
        }

        [Test]
        public void EveryPseudoRandomSourceInTheCodeIsAccountedForAsNotASecret()
        {
            // The allow-list is matched against the literal text of the line, so the strings of a line are read from the file as written.
            List<string> unlisted = new List<string>();
            HashSet<int> used = new HashSet<int>();
            Dictionary<string, string[]> raw = new Dictionary<string, string[]>();
            foreach ((string file, int line, string code) in Occurrences())
            {
                if (!raw.TryGetValue(file, out string[] text))
                    raw[file] = text = File.ReadAllLines(Path.Combine(SourceRoot(), file));
                string written = text[line - 1].Trim();

                int entry = Array.FindIndex(Allowed, a => a.File == file && Regex.IsMatch(written, a.Line));
                if (entry < 0)
                    unlisted.Add(file + ":" + line + "  " + written);
                else
                    used.Add(entry);
            }

            Assert.That(string.Join("\n", unlisted), Is.Empty,
                "a pseudo-random source (Util.RandomClass, new Random, Random.Shared) is predictable: never mint a capability, uploader path, session, circuit code, token, nonce or code from it. "
                + "Use RandomNumberGenerator or UUID.Random(); or, for a value that is no secret (jitter, a spawn point, a display name), add an entry with its reason to RandomnessGuardTests.Allowed");

            List<string> stale = Allowed.Where((a, i) => !used.Contains(i)).Select(a => a.File + " " + a.Line).ToList();
            Assert.That(string.Join("\n", stale), Is.Empty, "allow-list entries that match no line: remove them");
        }

        [Test]
        public void NoSecretMintingFileUsesAPseudoRandomSourceAtAll()
        {
            List<string> found = new List<string>();
            foreach ((string file, int line, string code) in Occurrences())
            {
                if (SecretMinters.Any(m => m.EndsWith("/") ? file.StartsWith(m, StringComparison.Ordinal) : file == m))
                    found.Add(file + ":" + line + "  " + code);
            }

            Assert.That(string.Join("\n", found), Is.Empty, "these files mint secrets: a capability, an uploader path, a session, a circuit code, a token, a nonce or a code comes from RandomNumberGenerator or UUID.Random(), never from a pseudo-random source");
            foreach (string minter in SecretMinters)
                Assert.That(minter.EndsWith("/") ? Directory.Exists(Path.Combine(SourceRoot(), minter)) : File.Exists(Path.Combine(SourceRoot(), minter)), Is.True, minter + " exists (the list names real places)");
        }

        [Test]
        public void UploaderPathsAreOnlyEverMadeByTheOneShotRegistry()
        {
            // The one place a path is minted for an upload is OneShotUploaders; a capability that builds its own uploader path and registers a handler for it is what had the four-digit number.
            List<string> found = new List<string>();
            foreach (string file in Sources())
            {
                if (file.EndsWith("OneShotUploaders.cs", StringComparison.Ordinal))
                    continue;
                string[] lines = LogSecretGuardTests.Code(File.ReadAllText(file)).Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    if (Regex.IsMatch(lines[i], @"\buploaderPath\b|\buploaderURL\b|BinaryStreamHandler\s*\(\s*""POST""\s*,\s*[^,]*[Uu]ploader"))
                        found.Add(file.Substring(SourceRoot().Length + 1) + ":" + (i + 1) + "  " + lines[i].Trim());
                }
            }

            Assert.That(string.Join("\n", found), Is.Empty, "an uploader URL comes from Caps.RegisterUploader (unguessable, one post, expires, removed with the agent), never from a path built by hand");
        }

        [Test]
        public void ARandomStringAndACircuitCodeComeFromTheCryptographicGenerator()
        {
            HashSet<string> strings = new HashSet<string>();
            for (int i = 0; i < 2000; i++)
            {
                string value = Util.RandomString(24);
                Assert.That(value, Has.Length.EqualTo(24));
                Assert.That(strings.Add(value), Is.True);
            }
            Assert.That(Util.RandomString(0), Is.Empty);

            HashSet<uint> codes = new HashSet<uint>();
            for (int i = 0; i < 2000; i++)
            {
                uint code = Util.NewCircuitCode();
                Assert.That(code, Is.GreaterThan(0u).And.LessThan((uint)int.MaxValue));
                codes.Add(code);
            }
            Assert.That(codes.Count, Is.GreaterThan(1990), "2000 draws from 2^31 collide at most rarely");
        }

        [Test]
        public void UtilRandomClassIsSafeToShareBetweenThreads()
        {
            Assert.That(Util.RandomClass, Is.SameAs(Random.Shared), "a Random kept in a static field is not safe to use from several threads; Random.Shared is");
            System.Threading.Tasks.Parallel.For(0, 8, _ =>
            {
                for (int i = 0; i < 20000; i++)
                    Util.RandomClass.Next(100);
            });
        }

        /// <summary>UUID.Random is what mints a capability seed, a session id and a script URL. It must be <c>Guid.NewGuid()</c>, which .NET draws from the operating system's generator.</summary>
        [Test]
        public void UuidRandomIsGuidNewGuid()
        {
            MethodInfo random = typeof(UUID).GetMethod(nameof(UUID.Random), BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
            byte[] il = random.GetMethodBody().GetILAsByteArray();
            bool callsNewGuid = false;
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x28 && il[i] != 0x27)   // call, jmp-less direct calls only
                    continue;
                try
                {
                    MethodBase target = random.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1), null, null);
                    if (target.DeclaringType == typeof(Guid) && target.Name == nameof(Guid.NewGuid))
                        callsNewGuid = true;
                }
                catch (Exception)
                {
                    // a byte that only looks like a call opcode
                }
            }
            Assert.That(callsNewGuid, Is.True, "UUID.Random() no longer calls Guid.NewGuid(): every capability seed and session id would need a new source");

            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < 5000; i++)
            {
                string id = UUID.Random().ToString();
                Assert.That(id[14], Is.EqualTo('4'), "a version 4 (random) id");
                Assert.That(seen.Add(id), Is.True);
            }
        }

        [Test]
        public void TheScannerFindsEveryFormOfAPseudoRandomSource()
        {
            foreach (string bad in new[] { "int n = Util.RandomClass.Next();", "var r = new Random(Environment.TickCount);", "Random r = new  Random ();", "x = Random.Shared.Next();", "System.Random r = null;" })
                Assert.That(s_source.IsMatch(LogSecretGuardTests.Code(bad)), Is.True, bad);
            foreach (string fine in new[] { "var id = UUID.Random();", "// Util.RandomClass.Next()", "m_log.Info(\"new Random(\");", "RandomNumberGenerator.GetBytes(4);", "var x = RandomString(4);" })
                Assert.That(s_source.IsMatch(LogSecretGuardTests.Code(fine)), Is.False, fine);
        }
    }
}
