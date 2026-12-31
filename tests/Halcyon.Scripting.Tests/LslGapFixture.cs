using System.Collections.Generic;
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
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The harness of the LSL gap check functions (docs/lsl-coverage.md): a region, a script engine, a prim to host a script, the real compiler, VM, shim and LSLSystemAPI, the debug channel's
    /// text and the delays the script was made to sleep. A script keeps its results in globals, which the test reads back in declaration order.
    /// </summary>
    public abstract class LslGapFixture
    {
        protected Scene World;
        protected MockScriptEngine Engine;
        protected Chat Say;
        protected readonly List<int> Delays = new List<int>();
        protected readonly UUID Owner = UUID.Random();

        private static readonly Halcyon.Physics.Manager.MaterialDesc SecondLifeHome = new Halcyon.Physics.Manager.MaterialDesc
        {
            GravityMultiplier = 1f, Restitution = 0.5f, StaticFriction = 0.6f, DynamicFriction = 0.6f / 1.75f, Density = 1000f, MaterialPreset = Halcyon.Physics.Manager.MaterialDesc.NO_PRESET,
        };

        /// <summary>
        /// Second Life's check ran on prims with its home values for every material (gravity 1, restitution 0.5, friction 0.6, density 1000, measured). Halcyon's presets have real ones now (ADR
        /// physics/0007 item 2), so a test that replays Second Life's numbers gives the prim Second Life's, as a script's llSetPhysicsMaterial would: the fixtures' masses and values are then the expected ones.
        /// </summary>
        protected static void GiveSecondLifeHomeMaterial(SceneObjectPart part)
        {
            Assert.That(part.PhysActor, Is.Not.Null, "the setup: " + part.Name + " has a physics actor");
            part.PhysActor.SetMaterial(SecondLifeHome, false, Halcyon.Physics.Manager.MaterialChanges.All);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => part.PhysActor.GetMaterial().Density == 1000f, 5000), Is.True, "the setup: " + part.Name + " has Second Life's home material");
            System.Threading.Thread.Sleep(200);   // and the physics thread has weighed it again: the mass follows the density a moment after it
        }

        /// <summary>
        /// Waits until the physics thread has run every command queued before this call. Adding an item to a prim queues a collision-event command that the physics thread runs a moment later and that
        /// marks the prim's group as changed; a test that sets a sentinel on the group, or reads its change state, drains first, or on a loaded machine the command lands after the sentinel.
        /// </summary>
        protected void DrainPhysics()
        {
            using (System.Threading.ManualResetEventSlim done = new System.Threading.ManualResetEventSlim())
            {
                ((Halcyon.Physics.JoltScene)World.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene => done.Set()));
                Assert.That(done.Wait(30000), Is.True, "the setup: the physics thread ran its queue");
            }
        }

        protected sealed class Chat : IWorldComm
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

        private sealed class Errors : ILSLListener
        {
            public readonly List<string> Messages = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Messages.Add(message); }
            public bool HasErrors() { return Messages.Count > 0; }
            public void CompilationFinished() { }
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
        public void SetUpWorld()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            World = SceneHelper.CreateFullScene(FreePort(), 1000, 1000, UUID.Random(), "gap");
            Say = new Chat();
            World.RegisterModuleInterface<IWorldComm>(Say);
            Engine = new MockScriptEngine(World, configSource);
            Delays.Clear();
        }

        [TearDown]
        public void TearDownWorld()
        {
            SceneHelper.TearDownScene(World);
        }

        protected SceneObjectPart Host(UUID? owner = null)
        {
            SceneObjectPart sop = SceneUtil.RandomSOP("Root", 1);
            sop.OwnerID = owner ?? Owner;
            new SceneObjectGroup(sop);
            return sop;
        }

        /// <summary>Compiles the source (it must compile), runs its state_entry in the host and returns the interpreter, whose globals are the results.</summary>
        protected Interpreter Run(SceneObjectPart host, string source, UUID? item = null, int programVersion = 0)
        {
            var errors = new Errors();
            CompiledScript script = new MCompilerFrontend(errors).Compile(source);
            Assert.That(script, Is.Not.Null, string.Join("; ", errors.Messages));
            script.CompilerOutputVersion = programVersion;   // 0 is the current compiler's, as a program the loader did not load; a test of an older program's constants says which

            var api = new LSLSystemAPI(Engine, host, host.LocalId, item ?? UUID.Random());
            var shim = new SyscallShim(call => { });
            shim.SystemAPI = api;
            var interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            api.Script = interpreter;
            Pump(interpreter);
            EventInfo entry = interpreter.Script.FindEvent(interpreter.ScriptState.LSLState, (int)SupportedEventList.Events.STATE_ENTRY);
            interpreter.ScriptState.DoEvent(entry, new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0] }, new object[0]);
            Pump(interpreter);
            return interpreter;
        }

        /// <summary>An API bound to a script that does nothing, for calling a function directly with an argument no script could build.</summary>
        protected LSLSystemAPI ApiFor(SceneObjectPart host, int programVersion = 0, UUID? item = null)
        {
            CompiledScript script = new MCompilerFrontend(new Errors()).Compile("default { state_entry() { } }");
            script.CompilerOutputVersion = programVersion;
            var api = new LSLSystemAPI(Engine, host, host.LocalId, item ?? UUID.Random());
            var shim = new SyscallShim(call => { });
            shim.SystemAPI = api;
            var interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            api.Script = interpreter;
            return api;
        }

        protected Interpreter Run(string source)
        {
            return Run(Host(), source);
        }

        /// <summary>
        /// Compiles the source (it must compile) and runs one event of it in the host, as the scheduler starts a queued event: the handler of the event's type in the script's first state, its arguments as the
        /// locals, the event itself as the running one (what the <c>llDetected*</c> and the game-control mode functions read). The script's state_entry is not run. Returns the interpreter, whose globals are the results.
        /// </summary>
        protected Interpreter RunEvent(SceneObjectPart host, string source, PostedEvent evt, UUID? item = null)
        {
            var errors = new Errors();
            CompiledScript script = new MCompilerFrontend(errors).Compile(source);
            Assert.That(script, Is.Not.Null, string.Join("; ", errors.Messages));
            var api = new LSLSystemAPI(Engine, host, host.LocalId, item ?? UUID.Random());
            var shim = new SyscallShim(call => { });
            shim.SystemAPI = api;
            var interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            api.Script = interpreter;
            Pump(interpreter);
            evt.Normalize();
            EventInfo handler = interpreter.Script.FindEvent(interpreter.ScriptState.LSLState, (int)evt.EventType);
            Assert.That(handler, Is.Not.Null, "the script has a handler for " + evt.EventType);
            interpreter.ScriptState.DoEvent(handler, evt, evt.Args);
            Pump(interpreter);
            return interpreter;
        }

        protected static bool Compiles(string source)
        {
            return new MCompilerFrontend(new Errors()).Compile(source) != null;
        }

        private void Pump(Interpreter interpreter)
        {
            int guard = 0;
            while (true)
            {
                RuntimeState.Status state = interpreter.ScriptState.RunState;
                if (state == RuntimeState.Status.Running)
                    interpreter.Tick();
                else if (state == RuntimeState.Status.Sleeping)
                {
                    Delays.Add((int)(interpreter.ScriptState.NextWakeup - Halcyon.Framework.Util.GetLongTickCount()));
                    interpreter.ScriptState.RunState = RuntimeState.Status.Running;
                }
                else
                    break;
                Assert.That(++guard, Is.LessThan(5000000), "the script did not finish");
            }
        }
    }
}
