using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The mask of the events a prim's scripts handle (<see cref="ScriptEvents"/>, handoff brief 123 item L1, second fix). It is an <c>int</c> flags enum, and <c>1 &lt;&lt; 32</c> and <c>1 &lt;&lt; 33</c> are <c>1</c> and
    /// <c>2</c> in C# (an int shift count is masked to five bits), so <c>bot_update</c> and <c>transaction_result</c> were the same bits as <c>attach</c> and <c>state_exit</c>: a script with a <c>bot_update</c> handler marked
    /// its prim as having an <c>attach</c> handler. The mask is held in memory only (each script's mask in the part, aggregated), so no stored or wire form carries the bit numbers.
    /// </summary>
    [TestFixture]
    public class ScriptEventMaskTests : LslGapFixture
    {
        private sealed class Silent : ILSLListener
        {
            public void Info(string message) { }
            public void Error(string message) { }
            public bool HasErrors() { return false; }
            public void CompilationFinished() { }
        }

        /// <summary>The mask the prim reports after the script (running, in its first state) has set its event flags.</summary>
        private ScriptEvents MaskOf(string source)
        {
            SceneObjectPart host = Host();
            CompiledScript script = new MCompilerFrontend(new Silent()).Compile(source);
            Assert.That(script, Is.Not.Null, "the script compiles");
            LSLSystemAPI api = new LSLSystemAPI(Engine, host, host.LocalId, UUID.Random());
            SyscallShim shim = new SyscallShim(call => { });
            shim.SystemAPI = api;
            Interpreter interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            api.Script = interpreter;
            api.SetScriptEventFlags();
            return host.ScriptEvents;
        }

        [Test]
        public void EveryEventHasABitOfItsOwn()
        {
            ScriptEvents[] all = Enum.GetValues(typeof(ScriptEvents)).Cast<ScriptEvents>().Where(e => e != ScriptEvents.None).ToArray();

            Assert.That(all.Select(e => (int)e).Distinct().Count(), Is.EqualTo(all.Length), "no two events share a value: " + string.Join(", ", all.GroupBy(e => (int)e).Where(g => g.Count() > 1).Select(g => string.Join("=", g))));
            foreach (ScriptEvents e in all)
                Assert.That(((int)e & ((int)e - 1)) == 0 && (int)e != 0, Is.True, e + " is one bit");
        }

        [Test]
        public void ABotUpdateHandlerDoesNotMarkAnAttachHandler()
        {
            ScriptEvents mask = MaskOf("default { bot_update(string bot, integer what, list data) { } }");

            Assert.That((mask & ScriptEvents.bot_update) != 0, Is.True, "the bot_update bit is set");
            Assert.That((mask & ScriptEvents.attach) != 0, Is.False, "and the attach bit is not");
        }

        [Test]
        public void ATransactionResultHandlerDoesNotMarkAStateExitHandler()
        {
            ScriptEvents mask = MaskOf("default { transaction_result(key id, integer success, string data) { } }");

            Assert.That((mask & ScriptEvents.transaction_result) != 0, Is.True, "the transaction_result bit is set");
            Assert.That((mask & ScriptEvents.state_exit) != 0, Is.False, "and the state_exit bit is not");
        }

        [Test]
        public void AnAttachOrStateExitHandlerDoesNotMarkTheTwoNewEvents()
        {
            ScriptEvents mask = MaskOf("default { attach(key id) { } state_exit() { } }");

            Assert.That((mask & ScriptEvents.attach) != 0, Is.True);
            Assert.That((mask & ScriptEvents.state_exit) != 0, Is.True);
            Assert.That((mask & ScriptEvents.bot_update) != 0, Is.False, "an attach handler is not a bot_update handler");
            Assert.That((mask & ScriptEvents.transaction_result) != 0, Is.False, "a state_exit handler is not a transaction_result handler");
        }

        [Test]
        public void TheTwoNewEventsAreInTheFreeBitsBetweenChangedAndRunTimePermissions()
        {
            Assert.That((int)ScriptEvents.bot_update, Is.GreaterThan((int)ScriptEvents.changed));
            Assert.That((int)ScriptEvents.transaction_result, Is.GreaterThan((int)ScriptEvents.changed));
            Assert.That((int)ScriptEvents.bot_update, Is.LessThan((int)ScriptEvents.run_time_permissions));
            Assert.That((int)ScriptEvents.transaction_result, Is.LessThan((int)ScriptEvents.run_time_permissions));
        }
    }
}
