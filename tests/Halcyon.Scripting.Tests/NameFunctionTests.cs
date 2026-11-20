using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.Tests;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGetDisplayName</c>, <c>llRequestDisplayName</c>, <c>llGetUsername</c> and <c>llRequestUsername</c> (owner decision 2026-11-20, <c>docs/display-names.md</c>): the display name as Second Life
    /// answers it, from the same lookup the <c>GetDisplayNames</c> capability describes, and the user name in its lower case dotted form. Every function is safe against a key that is not one.
    /// </summary>
    [TestFixture]
    public class NameFunctionTests
    {
        private Scene world;
        private MockScriptEngine engine;
        private TestCommunicationsManager comms;
        private LSLSystemAPI api;
        private int loads;
        private readonly Dictionary<UUID, AgentNames> accounts = new Dictionary<UUID, AgentNames>();
        private int nextLocalId = 9000;

        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        [SetUp]
        public void Setup()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            comms = (TestCommunicationsManager)world.CommsManager;
            engine = new MockScriptEngine(world, configSource);
            api = new LSLSystemAPI(engine, null, 0, UUID.Zero);
            loads = 0;
            accounts.Clear();
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        /// <summary>The region's name lookup, over accounts held in memory (the database the module reads is not needed to test what a script sees).</summary>
        private DisplayNameDirectory WithDirectory()
        {
            DisplayNameDirectory directory = new DisplayNameDirectory(id => { loads++; return accounts.TryGetValue(id, out AgentNames names) ? names : null; });
            world.RegisterModuleInterface(directory);
            return directory;
        }

        private UUID Account(string first, string last, string stored = "")
        {
            UUID id = UUID.Random();
            accounts[id] = new AgentNames { Id = id, First = first, Last = last, StoredDisplayName = stored, Now = 1_700_000_000 };
            comms.Profiles.Set(new UserProfileData { ID = id, FirstName = first, SurName = last });
            return id;
        }

        /// <summary>The account is in the region.</summary>
        private void Present(UUID id, string first, string last)
        {
            ScenePresence presence = new ScenePresence(world, 256f, new MockClientAPI { AgentId = id, Scene = world })
            {
                UUID = id,
                LocalId = (uint)nextLocalId++,
                IsChildAgent = false,
                Firstname = first,
                Lastname = last,
                Name = first + " " + last,
            };
            world.SceneContents.AddScenePresence(presence);
        }

        private string[] LastAnswer(out string handle, out int delay)
        {
            Assert.That(engine.SysReturns, Has.Count.EqualTo(1), "the script is let go exactly once");
            handle = (string)engine.SysReturns[0].Value;
            delay = engine.SysReturns[0].Delay;
            Assert.That(engine.PostedObjectEvents, Has.Count.EqualTo(1), "and answered exactly once");
            EventParams posted = engine.PostedObjectEvents[0].Event;
            Assert.That(posted.EventName, Is.EqualTo("dataserver"));
            Assert.That(posted.Params[0], Is.EqualTo(handle), "the answer carries the handle the script was given");
            return new[] { (string)posted.Params[0], (string)posted.Params[1] };
        }

        private string Answer()
        {
            return LastAnswer(out _, out _)[1];
        }

        #region llGetDisplayName

        [Test]
        public void AnAvatarInTheRegionWithNoDisplayNameGetsItsLegacyName()
        {
            WithDirectory();
            UUID id = Account("Ada", "Lovelace");
            Present(id, "Ada", "Lovelace");

            Assert.That(api.llGetDisplayName(id.ToString()), Is.EqualTo("Ada Lovelace"));
        }

        [Test]
        public void TheLastNameResidentIsHiddenAsTheCapabilityHidesIt()
        {
            WithDirectory();
            UUID id = Account("Joe", "Resident");
            Present(id, "Joe", "Resident");

            Assert.That(api.llGetDisplayName(id.ToString()), Is.EqualTo("Joe"));
        }

        [Test]
        public void AnAvatarInTheRegionGetsItsDisplayName()
        {
            WithDirectory();
            UUID id = Account("Ada", "Lovelace", "Captain Nemo");
            Present(id, "Ada", "Lovelace");

            Assert.That(api.llGetDisplayName(id.ToString()), Is.EqualTo("Captain Nemo"));
        }

        [Test]
        public void TheScriptAndTheCapabilityAgreeOnEveryName()
        {
            WithDirectory();
            foreach ((string first, string last, string stored) in new[] { ("Ada", "Lovelace", ""), ("Joe", "Resident", ""), ("Zoe", "Resident", "Zed"), ("Ada", "Lovelace", "Ada 2") })
            {
                UUID id = Account(first, last, stored);
                Present(id, first, last);
                string capability = DisplayNamesModule.DisplayNameCaps.Describe(accounts[id], DisplayNameSettings.FromConfig(null))["display_name"].AsString();

                Assert.That(api.llGetDisplayName(id.ToString()), Is.EqualTo(capability), first + " " + last);
            }
        }

        [Test]
        public void AnAvatarNotInTheRegionGetsAnEmptyString()
        {
            WithDirectory();
            UUID id = Account("Ada", "Lovelace", "Captain Nemo");

            Assert.That(api.llGetDisplayName(id.ToString()), Is.EqualTo(string.Empty));
        }

        [TestCase("")]
        [TestCase("not a key")]
        [TestCase("00000000-0000-0000-0000-000000000000")]
        [TestCase("12345678-1234-1234-1234-12345678901")]
        [TestCase("'; DROP TABLE users; --")]
        public void ABadKeyOrTheNullKeyGetsAnEmptyStringAndNeverThrows(string key)
        {
            WithDirectory();

            Assert.That(api.llGetDisplayName(key), Is.EqualTo(string.Empty));
            Assert.That(api.llGetDisplayName(null), Is.EqualTo(string.Empty));
        }

        [Test]
        public void AKeyThatIsNotAnAvatarGetsAnEmptyString()
        {
            WithDirectory();
            SceneObjectPart part = SceneUtil.RandomSOP("Box", 77);
            new SceneObjectGroup(part);

            Assert.That(api.llGetDisplayName(part.UUID.ToString()), Is.EqualTo(string.Empty));
        }

        [Test]
        public void AScriptThatAsksOftenDoesNotReadTheDatabaseEachTime()
        {
            WithDirectory();
            UUID id = Account("Ada", "Lovelace", "Captain Nemo");
            Present(id, "Ada", "Lovelace");

            for (int i = 0; i < 200; i++)
                Assert.That(api.llGetDisplayName(id.ToString()), Is.EqualTo("Captain Nemo"));

            Assert.That(loads, Is.EqualTo(1));
        }

        [Test]
        public void WithNoDisplayNamesInTheRegionTheLegacyNameIsTheAnswer()
        {
            UUID id = Account("Ada", "Lovelace", "Captain Nemo");
            Present(id, "Ada", "Lovelace");

            Assert.That(world.RequestModuleInterface<DisplayNameDirectory>(), Is.Null);
            Assert.That(api.llGetDisplayName(id.ToString()), Is.EqualTo("Ada Lovelace"), "the region does not offer display names, so the viewer shows the legacy name too");
        }

        [Test]
        public void ADatabaseThatCannotBeReadGivesTheLegacyNameNotAnErrorInTheScript()
        {
            DisplayNameDirectory directory = new DisplayNameDirectory(id => throw new InvalidOperationException("down"));
            world.RegisterModuleInterface(directory);
            UUID id = Account("Ada", "Lovelace");
            Present(id, "Ada", "Lovelace");

            Assert.That(api.llGetDisplayName(id.ToString()), Is.EqualTo("Ada Lovelace"));
        }

        #endregion

        #region llRequestDisplayName

        [Test]
        public void ARequestAnswersTheDisplayNameOfAnAvatarNotInTheRegion()
        {
            WithDirectory();
            UUID id = Account("Ada", "Lovelace", "Captain Nemo");

            api.llRequestDisplayName(id.ToString());

            Assert.That(LastAnswer(out string handle, out _)[1], Is.EqualTo("Captain Nemo"));
            Assert.That(UUID.TryParse(handle, out UUID parsed) && parsed != UUID.Zero, Is.True, "the handle is a key");
        }

        [Test]
        public void ARequestForAnAvatarWithNoDisplayNameAnswersTheLegacyNameWithoutTheResidentLastName()
        {
            WithDirectory();
            UUID plain = Account("Ada", "Lovelace");
            api.llRequestDisplayName(plain.ToString());
            Assert.That(Answer(), Is.EqualTo("Ada Lovelace"));

            engine.SysReturns.Clear();
            engine.PostedObjectEvents.Clear();
            UUID resident = Account("Joe", "Resident");
            api.llRequestDisplayName(resident.ToString());
            Assert.That(Answer(), Is.EqualTo("Joe"));
        }

        [Test]
        public void ARequestForAnAvatarInTheRegionAnswersTheSameAsTheGet()
        {
            WithDirectory();
            UUID id = Account("Ada", "Lovelace", "Captain Nemo");
            Present(id, "Ada", "Lovelace");

            api.llRequestDisplayName(id.ToString());

            Assert.That(Answer(), Is.EqualTo(api.llGetDisplayName(id.ToString())));
        }

        [Test]
        public void ARequestWithNoDisplayNamesInTheRegionAnswersTheLegacyNameFromTheUserService()
        {
            UUID id = Account("Ada", "Lovelace", "Captain Nemo");

            api.llRequestDisplayName(id.ToString());

            Assert.That(Answer(), Is.EqualTo("Ada Lovelace"));
        }

        [Test]
        public void ARequestForAnIdThatIsNotAnAvatarAnswersAnEmptyString()
        {
            WithDirectory();

            api.llRequestDisplayName(UUID.Random().ToString());

            Assert.That(Answer(), Is.EqualTo(string.Empty));
        }

        [TestCase("")]
        [TestCase("not a key")]
        [TestCase("00000000-0000-0000-0000-000000000000")]
        [TestCase("'; DROP TABLE users; --")]
        [TestCase(null)]
        public void ARequestWithABadKeyOrTheNullKeyAnswersAnEmptyStringAndNeverThrows(string key)
        {
            WithDirectory();

            Assert.DoesNotThrow(() => api.llRequestDisplayName(key));

            Assert.That(Answer(), Is.EqualTo(string.Empty), "the script gets its handle and an empty answer, never a stuck call");
        }

        [Test]
        public void ARequestKeepsHalcyonsHundredMillisecondDelay()
        {
            WithDirectory();

            api.llRequestDisplayName(UUID.Random().ToString());

            LastAnswer(out _, out int delay);
            Assert.That(delay, Is.EqualTo(100), "Halcyon's choice: the wiki says 0.0 s, but a loop over random ids is one database read each, so the old 0.1 s stays");
        }

        [Test]
        public void ARequestWhoseLookupFailsStillLetsTheScriptGoAndAnswersEmpty()
        {
            world.RegisterModuleInterface(new DisplayNameDirectory(id => throw new InvalidOperationException("down")));
            UUID id = Account("Ada", "Lovelace");

            Assert.DoesNotThrow(() => api.llRequestDisplayName(id.ToString()));

            Assert.That(Answer(), Is.EqualTo(string.Empty));
        }

        #endregion

        #region llGetUsername and llRequestUsername

        [TestCase("Ada", "Lovelace", "ada.lovelace")]
        [TestCase("aDa", "LOVELACE", "ada.lovelace")]
        [TestCase("Joe", "Resident", "joe")]
        [TestCase("Ada2", "Lovelace7", "ada2.lovelace7")]
        public void AnAvatarInTheRegionHasTheSecondLifeUserName(string first, string last, string user)
        {
            UUID id = Account(first, last, "Captain Nemo");
            Present(id, first, last);

            Assert.That(api.llGetUsername(id.ToString()), Is.EqualTo(user));
        }

        [Test]
        public void AnAvatarNotInTheRegionGetsNoUserNameFromTheGet()
        {
            UUID id = Account("Ada", "Lovelace");

            Assert.That(api.llGetUsername(id.ToString()), Is.EqualTo(string.Empty));
        }

        [TestCase("")]
        [TestCase("not a key")]
        [TestCase("00000000-0000-0000-0000-000000000000")]
        [TestCase(null)]
        public void ABadKeyOrTheNullKeyGetsNoUserNameAndNeverThrows(string key)
        {
            Assert.That(api.llGetUsername(key), Is.EqualTo(string.Empty));
        }

        [TestCase("Ada", "Lovelace", "ada.lovelace")]
        [TestCase("Joe", "Resident", "joe")]
        [TestCase("Ada2", "Lovelace7", "ada2.lovelace7")]
        public void ARequestAnswersTheUserNameOfAnyAvatarOnTheGrid(string first, string last, string user)
        {
            UUID id = Account(first, last, "Captain Nemo");

            api.llRequestUsername(id.ToString());

            Assert.That(Answer(), Is.EqualTo(user));
        }

        [Test]
        public void ARequestAnswersTheUserNameFromTheRegionsLookupWhenItHasOne()
        {
            WithDirectory();
            UUID id = Account("Ada", "Lovelace");

            api.llRequestUsername(id.ToString());

            Assert.That(Answer(), Is.EqualTo("ada.lovelace"));
        }

        [TestCase("")]
        [TestCase("not a key")]
        [TestCase("00000000-0000-0000-0000-000000000000")]
        [TestCase(null)]
        public void ARequestWithABadKeyOrTheNullKeyAnswersAnEmptyStringAndNeverThrowsIntoTheEngine(string key)
        {
            Assert.DoesNotThrow(() => api.llRequestUsername(key));

            Assert.That(Answer(), Is.EqualTo(string.Empty));
        }

        [Test]
        public void AUserNameRequestForAnIdThatIsNotAnAvatarAnswersAnEmptyString()
        {
            api.llRequestUsername(UUID.Random().ToString());

            Assert.That(Answer(), Is.EqualTo(string.Empty));
        }

        [Test]
        public void TheUserNameRequestKeepsHalcyonsHundredMillisecondDelay()
        {
            api.llRequestUsername(UUID.Random().ToString());

            LastAnswer(out _, out int delay);
            Assert.That(delay, Is.EqualTo(100), "Halcyon's choice: the wiki says 0.0 s, but a loop over random ids is one database read each, so the old 0.1 s stays");
        }

        #endregion

        #region From a script

        private sealed class Errors : ILSLListener
        {
            public readonly List<string> Messages = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Messages.Add(message); }
            public bool HasErrors() { return Messages.Count > 0; }
            public void CompilationFinished() { }
        }

        [Test]
        public void AScriptGetsTheNamesAsStringsThroughTheCompilerAndTheVm()
        {
            WithDirectory();
            UUID id = Account("Ada", "Lovelace", "Captain Nemo");
            Present(id, "Ada", "Lovelace");

            var errors = new Errors();
            CompiledScript script = new MCompilerFrontend(errors).Compile(
                "string gDisplay; string gUser; string gGone;\n" +
                "default { state_entry() { gDisplay = llGetDisplayName(\"" + id + "\"); gUser = llGetUsername(\"" + id + "\"); gGone = llGetDisplayName(\"nonsense\"); } }");
            Assert.That(script, Is.Not.Null, string.Join("; ", errors.Messages));

            var sop = SceneUtil.RandomSOP("Root", 1);
            new SceneObjectGroup(sop);
            var scriptApi = new LSLSystemAPI(engine, sop, 0, UUID.Zero);
            var shim = new SyscallShim(call => { });
            shim.SystemAPI = scriptApi;
            var interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            scriptApi.Script = interpreter;
            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running)
                interpreter.Tick();
            EventInfo entry = interpreter.Script.FindEvent(interpreter.ScriptState.LSLState, (int)SupportedEventList.Events.STATE_ENTRY);
            interpreter.ScriptState.DoEvent(entry, new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0] }, new object[0]);
            int guard = 0;
            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running)
            {
                interpreter.Tick();
                Assert.That(++guard, Is.LessThan(100000), "the script did not finish");
            }

            object[] globals = interpreter.ScriptState.Globals;
            Assert.That(globals[0].ToString(), Is.EqualTo("Captain Nemo"));
            Assert.That(globals[1].ToString(), Is.EqualTo("ada.lovelace"));
            Assert.That(globals[2].ToString(), Is.EqualTo(string.Empty));
        }

        #endregion
    }
}
