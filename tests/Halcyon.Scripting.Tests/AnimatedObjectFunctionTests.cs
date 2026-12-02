using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llStartObjectAnimation</c>, <c>llStopObjectAnimation</c> and <c>llGetObjectAnimationNames</c> (handoff brief 15 session 2, item 5), run through the real compiler, VM, shim and
    /// LSLSystemAPI against a region: they compile with the wiki's signatures, an animated object runs and lists what a script starts and stops, and the cases the wiki leaves open
    /// (see <c>docs/animated-mesh.md</c>) do what the page there says.
    /// </summary>
    [TestFixture]
    public class AnimatedObjectFunctionTests
    {
        private Scene world;
        private MockScriptEngine engine;
        private Chat chat;
        private UUID owner = UUID.Random();
        private static readonly UUID Walk = new UUID("11111111-1111-1111-1111-111111111111");
        private static readonly UUID Wave = new UUID("22222222-2222-2222-2222-222222222222");

        private sealed class Chat : IWorldComm
        {
            public readonly List<string> Debug = new List<string>();
            public void SetWorkArrivedDelegate(Halcyon.Region.Framework.Interfaces.WorkArrivedDelegate workArrived) { }
            public int Listen(uint LocalID, UUID itemID, UUID hostID, int channel, string name, UUID id, string msg) { return 0; }
            public void DeliverMessage(ChatTypeEnum type, int channel, string name, UUID id, string msg, UUID DestID)
            {
                if (channel == int.MaxValue)
                    Debug.Add(msg);
            }
            public bool HasMessages() { return false; }
            public IWorldCommListenerInfo GetNextMessage() { return null; }
            public void ListenControl(UUID itemID, int handle, int active) { }
            public void ListenRemove(UUID itemID, int handle) { }
            public void DeleteListener(UUID itemID) { }
            public object[] GetSerializationData(UUID itemID) { return null; }
            public void CreateFromData(uint localID, UUID itemID, UUID hostID, object[] data) { }
            public bool UUIDIsPrim(UUID id) { return false; }
        }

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
            Make(null);
        }

        private void Make(System.Action<IConfigSource> configure)
        {
            if (world != null)
                SceneHelper.TearDownScene(world);
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateFullScene(FreePort(), 1000, 1000, null, null, configure);
            chat = new Chat();
            world.RegisterModuleInterface<IWorldComm>(chat);
            engine = new MockScriptEngine(world, configSource);
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        private sealed class Errors : ILSLListener
        {
            public readonly List<string> Messages = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Messages.Add(message); }
            public bool HasErrors() { return Messages.Count > 0; }
            public void CompilationFinished() { }
        }

        /// <summary>An object of two prims; the root is animated mesh when asked, and both hold two animations and a notecard.</summary>
        private SceneObjectPart Rez(bool animated, out SceneObjectPart child)
        {
            SceneObjectPart root = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "Pet", OwnerID = owner };
            SceneObjectGroup group = new SceneObjectGroup(root);
            child = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(101, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "Tail", OwnerID = owner };
            group.AddPart(child);
            world.AddNewSceneObject(group, false);
            foreach (SceneObjectPart part in new[] { root, child })
            {
                AddItem(part, "walk", AssetType.Animation, Walk);
                AddItem(part, "wave", AssetType.Animation, Wave);
                AddItem(part, "note", AssetType.Notecard, UUID.Random());
            }
            if (animated)
                root.Shape.ExtendedMeshFlags = PrimitiveBaseShape.AnimatedMeshEnabledFlag;
            return root;
        }

        private static void AddItem(SceneObjectPart part, string name, AssetType type, UUID asset)
        {
            part.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = name, Type = (int)type, InvType = (int)(type == AssetType.Animation ? InventoryType.Animation : InventoryType.Notecard), AssetID = asset,
                OwnerID = part.OwnerID, CreatorID = part.OwnerID,
            }, false, false);
        }

        private Interpreter Run(SceneObjectPart host, string source)
        {
            var errors = new Errors();
            CompiledScript script = new MCompilerFrontend(errors).Compile(source);
            Assert.That(script, Is.Not.Null, string.Join("; ", errors.Messages));

            var api = new LSLSystemAPI(engine, host, host.LocalId, UUID.Zero);
            var shim = new SyscallShim(call => { });
            shim.SystemAPI = api;
            var interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            api.Script = interpreter;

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
            return interpreter;
        }

        private static string[] Names(Interpreter interpreter, int global)
        {
            return ((LSLList)interpreter.ScriptState.Globals[global]).Data.Cast<string>().ToArray();
        }

        [Test]
        public void TheFunctionsCompileWithTheWikisSignatures()
        {
            var errors = new Errors();
            Assert.That(new MCompilerFrontend(errors).Compile("default { state_entry() { llStartObjectAnimation(\"a\"); llStopObjectAnimation(\"a\"); list l = llGetObjectAnimationNames(); } }"), Is.Not.Null,
                string.Join("; ", errors.Messages));
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { integer i = llStartObjectAnimation(\"a\"); } }"), Is.Null, "it returns nothing");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { string s = llGetObjectAnimationNames(); } }"), Is.Null, "it returns a list");
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { llStartObjectAnimation(1); } }"), Is.Null, "it takes a string");
        }

        [Test]
        public void AScriptStartsAnAnimationAndTheNamesComeBackAsTheInventoryNames()
        {
            SceneObjectPart root = Rez(true, out _);
            Interpreter interpreter = Run(root, @"
list gOne; list gBoth; list gStopped;
default
{
    state_entry()
    {
        llStartObjectAnimation(""walk"");
        gOne = llGetObjectAnimationNames();
        llStartObjectAnimation(""wave"");
        gBoth = llGetObjectAnimationNames();
        llStopObjectAnimation(""walk"");
        gStopped = llGetObjectAnimationNames();
    }
}");
            Assert.That(Names(interpreter, 0), Is.EqualTo(new[] { "walk" }));
            Assert.That(Names(interpreter, 1), Is.EqualTo(new[] { "walk", "wave" }));
            Assert.That(Names(interpreter, 2), Is.EqualTo(new[] { "wave" }));
            Assert.That(root.GetObjectAnimations().Select(r => r.AnimationId), Is.EqualTo(new[] { Wave }));
        }

        [Test]
        public void StartingTheSameAnimationTwiceRunsItOnce()
        {
            SceneObjectPart root = Rez(true, out _);
            Interpreter interpreter = Run(root, @"
list g;
default { state_entry() { llStartObjectAnimation(""walk""); llStartObjectAnimation(""walk""); g = llGetObjectAnimationNames(); } }");
            Assert.That(Names(interpreter, 0), Is.EqualTo(new[] { "walk" }));
        }

        [Test]
        public void StoppingOneThatIsNotRunningDoesNothingAndSaysNothing()
        {
            SceneObjectPart root = Rez(true, out _);
            Interpreter interpreter = Run(root, @"
list g;
default { state_entry() { llStartObjectAnimation(""walk""); llStopObjectAnimation(""wave""); g = llGetObjectAnimationNames(); } }");
            Assert.That(Names(interpreter, 0), Is.EqualTo(new[] { "walk" }));
            Assert.That(chat.Debug, Is.Empty);
        }

        [Test]
        public void AStopCanNameTheAnimationByItsKey()
        {
            SceneObjectPart root = Rez(true, out _);
            Interpreter interpreter = Run(root, @"
list g;
default { state_entry() { llStartObjectAnimation(""walk""); llStopObjectAnimation(""" + Walk + @"""); g = llGetObjectAnimationNames(); } }");
            Assert.That(Names(interpreter, 0), Is.Empty);
        }

        [Test]
        public void AStartCannotNameTheAnimationByAKey()
        {
            SceneObjectPart root = Rez(true, out _);
            Interpreter interpreter = Run(root, @"
list g;
default { state_entry() { llStartObjectAnimation(""" + Walk + @"""); g = llGetObjectAnimationNames(); } }");
            Assert.That(Names(interpreter, 0), Is.Empty);
            Assert.That(chat.Debug, Has.Count.EqualTo(1), "it is an animation that is not in the inventory");
            Assert.That(chat.Debug[0], Does.Contain("Could not find animation"));
        }

        [Test]
        public void ANameThatIsNotInTheInventoryIsAnErrorOnTheDebugChannel()
        {
            // (A shout makes the script sleep a moment, so each call is its own run.)
            SceneObjectPart root = Rez(true, out _);
            Run(root, "default { state_entry() { llStartObjectAnimation(\"nope\"); } }");
            Run(root, "default { state_entry() { llStartObjectAnimation(\"note\"); } }");

            Assert.That(root.GetObjectAnimations(), Is.Empty, "an item that is not an animation is not one");
            Assert.That(chat.Debug, Has.Count.EqualTo(2));
        }

        [Test]
        public void ABuiltInAnimationRunsByNameAndIsListedByItsKey()
        {
            // The viewer's built-in names come from data/avataranimations.xml, which is not where the tests run: a name is added for the test.
            // Second Life (beta grid, 15-animesh cases start-builtin-walk, -upper and -stand) accepts the name in any case and lists the animation's key, as a string.
            UUID builtIn = UUID.Random();
            AnimationSet.Animations.AnimsUUID["pettest"] = builtIn;
            AnimationSet.Animations.AnimsNames[builtIn] = "pettest";
            try
            {
                SceneObjectPart root = Rez(true, out _);
                Interpreter interpreter = Run(root, "list g; default { state_entry() { llStartObjectAnimation(\"PetTest\"); g = llGetObjectAnimationNames(); } }");
                Assert.That(Names(interpreter, 0), Is.EqualTo(new[] { builtIn.ToString() }), "found by name, whatever the case, and listed by its key");
                Assert.That(root.GetObjectAnimations().Select(r => r.AnimationId), Is.EqualTo(new[] { builtIn }));
            }
            finally
            {
                AnimationSet.Animations.AnimsUUID.Remove("pettest");
                AnimationSet.Animations.AnimsNames.Remove(builtIn);
            }
        }

        [Test]
        public void AnObjectThatIsNotAnimatedMeshRunsNothingAndSaysNothing()
        {
            SceneObjectPart root = Rez(false, out _);
            Interpreter interpreter = Run(root, @"
list g;
default { state_entry() { llStartObjectAnimation(""walk""); g = llGetObjectAnimationNames(); llStopObjectAnimation(""walk""); } }");
            Assert.That(Names(interpreter, 0), Is.Empty);
            Assert.That(chat.Debug, Is.Empty);
            Assert.That(root.GetObjectAnimations(), Is.Empty);
        }

        [Test]
        public void EachPrimOfTheLinksetTracksItsOwnAnimations()
        {
            SceneObjectPart root = Rez(true, out SceneObjectPart child);
            Interpreter inRoot = Run(root, "list g; default { state_entry() { llStartObjectAnimation(\"walk\"); g = llGetObjectAnimationNames(); } }");
            Interpreter inChild = Run(child, "list g; default { state_entry() { llStartObjectAnimation(\"wave\"); g = llGetObjectAnimationNames(); } }");

            Assert.That(Names(inRoot, 0), Is.EqualTo(new[] { "walk" }));
            Assert.That(Names(inChild, 0), Is.EqualTo(new[] { "wave" }));
            Assert.That(root.GetObjectAnimations().Select(r => r.AnimationId), Is.EqualTo(new[] { Walk }));
            Assert.That(child.GetObjectAnimations().Select(r => r.AnimationId), Is.EqualTo(new[] { Wave }));
        }

        [Test]
        public void ARunningAnimationWhoseItemWasRemovedIsListedByItsKey()
        {
            SceneObjectPart root = Rez(true, out _);
            Interpreter first = Run(root, "default { state_entry() { llStartObjectAnimation(\"walk\"); } }");
            TaskInventoryItem item = root.TaskInventory.Values.First(i => i.Name == "walk");
            root.Inventory.RemoveInventoryItem(item.ItemID);

            Interpreter second = Run(root, "list g; default { state_entry() { g = llGetObjectAnimationNames(); } }");
            Assert.That(Names(second, 0), Is.EqualTo(new[] { Walk.ToString() }), "the wiki: the key is returned instead");
        }

        [Test]
        public void ARegionThatDoesNoAnimatedMeshRunsNothing()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("Enabled", "false"); });
            SceneObjectPart root = Rez(true, out _);
            Interpreter interpreter = Run(root, "list g; default { state_entry() { llStartObjectAnimation(\"walk\"); g = llGetObjectAnimationNames(); } }");
            Assert.That(Names(interpreter, 0), Is.Empty);
        }

        [Test]
        public void ARegionLimitIsAnErrorOnTheDebugChannel()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxAnimationsPerPrim", "1"); });
            SceneObjectPart root = Rez(true, out _);
            Run(root, "default { state_entry() { llStartObjectAnimation(\"walk\"); } }");
            Run(root, "default { state_entry() { llStartObjectAnimation(\"wave\"); } }");

            Assert.That(root.GetObjectAnimations().Select(r => r.AnimationId), Is.EqualTo(new[] { Walk }));
            Assert.That(chat.Debug, Has.Count.EqualTo(1));
            Assert.That(chat.Debug[0], Does.Contain("too many animations"));
        }
    }
}
