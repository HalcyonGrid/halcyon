using System;
using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// A script API over a stand-in scene, with a compiled (never ticked) script so that the sleeps
    /// iwStringCodec asks for have somewhere to go, plus the helpers the iwStringCodec tests share:
    /// raw bytes in and out of the codecs through the function itself (its "input codec" parameter reads
    /// bytes, and the "base16" codec shows them).
    /// </summary>
    internal sealed class IwStringCodecHarness : IDisposable
    {
        private readonly Scene world;
        private readonly MockScriptEngine engine;
        private readonly SceneObjectPart host;

        /// <summary>The owner of the object the script is in: the one person who sees warnings.</summary>
        public static readonly UUID Owner = UUID.Parse("11111111-2222-3333-4444-555555555555");

        public LSLSystemAPI Api { get; private set; }

        /// <summary>What the script has said on the debug channel since the last <see cref="ClearMessages"/>, with who it was sent to.</summary>
        public List<(string Text, UUID To)> DebugMessages { get; } = new List<(string, UUID)>();

        public IwStringCodecHarness(ushort port)
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("InWorldz.Phlox");
            world = SceneHelper.CreateScene(port, 1000, 1000);
            world.RegisterModuleInterface<IWorldComm>(new SilentWorldComm());
            world.EventManager.OnChatFromWorld += (sender, chat) =>
            {
                if (chat.Channel == ScriptBaseClass.DEBUG_CHANNEL)
                    DebugMessages.Add((chat.Message, chat.DestinationUUID));
            };
            var group = new SceneObjectGroup(Owner, new Vector3(128, 128, 30), Quaternion.Identity, PrimitiveBaseShape.CreateBox(), false);
            group.RootPart.Name = "Cipher box";
            engine = new MockScriptEngine(world, configSource);
            host = group.RootPart;
            NewApi();
        }

        /// <summary>Another script in the same object: a fresh API (its own limits and clocks) with its own item id.</summary>
        public void NewApi()
        {
            Api = new LSLSystemAPI(engine, host, 1, UUID.Random());
            Api.Script = NewScript();
        }

        public void ClearMessages()
        {
            DebugMessages.Clear();
        }

        public void Dispose()
        {
            SceneHelper.TearDownScene(world);
        }

        private static Interpreter NewScript()
        {
            var listener = new Collector();
            CompiledScript script = new MCompilerFrontend(listener).Compile("default { state_entry() { } }");
            Assert.That(script, Is.Not.Null, string.Join("; ", listener.Errors));
            return new Interpreter(script, null);
        }

        /// <summary>Puts the script back to running, so the next call's sleep is not left over from the last.</summary>
        public void Wake()
        {
            Api.Script.ScriptState.RunState = RuntimeState.Status.Running;
        }

        public static LSLList Params(params string[] pairs)
        {
            return new LSLList(new List<object>(pairs));
        }

        public string Call(string str, string codec, int operation, params string[] pairs)
        {
            Wake();
            return Api.iwStringCodec(str, codec, operation, Params(pairs));
        }

        /// <summary>The bytes as text in a codec (the codec's own encoding of exactly these bytes).</summary>
        public string Encode(byte[] bytes, string codec)
        {
            return Call(Convert.ToHexString(bytes).ToLowerInvariant(), codec, 1, "input codec", "base16");
        }

        /// <summary>The bytes a codec's text stands for.</summary>
        public byte[] Decode(string text, string codec)
        {
            return Convert.FromHexString(Call(text, "base16", 1, "input codec", codec));
        }

        // The chat module's listener side, which a bare test scene does not have; messages are seen through the scene event.
        private sealed class SilentWorldComm : IWorldComm
        {
            public void SetWorkArrivedDelegate(OpenSim.Region.Framework.Interfaces.WorkArrivedDelegate workArrived) { }
            public int Listen(uint LocalID, UUID itemID, UUID hostID, int channel, string name, UUID id, string msg) { return 0; }
            public void DeliverMessage(ChatTypeEnum type, int channel, string name, UUID id, string msg, UUID DestID) { }
            public bool HasMessages() { return false; }
            public IWorldCommListenerInfo GetNextMessage() { return null; }
            public void ListenControl(UUID itemID, int handle, int active) { }
            public void ListenRemove(UUID itemID, int handle) { }
            public void DeleteListener(UUID itemID) { }
            public object[] GetSerializationData(UUID itemID) { return null; }
            public void CreateFromData(uint localID, UUID itemID, UUID hostID, object[] data) { }
            public bool UUIDIsPrim(UUID id) { return false; }
        }

        private sealed class Collector : ILSLListener
        {
            public readonly List<string> Errors = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Errors.Add(message); }
            public bool HasErrors() { return Errors.Count > 0; }
            public void CompilationFinished() { }
        }
    }
}
