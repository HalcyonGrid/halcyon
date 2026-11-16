using System;
using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.Framework.Scenes;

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

        public LSLSystemAPI Api { get; }

        public IwStringCodecHarness(ushort port)
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("InWorldz.Phlox");
            world = SceneHelper.CreateScene(port, 1000, 1000);
            Api = new LSLSystemAPI(new MockScriptEngine(world, configSource), null, 0, UUID.Zero);
            Api.Script = NewScript();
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
