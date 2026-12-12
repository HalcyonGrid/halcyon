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

            Assert.That(all.Select(e => (long)e).Distinct().Count(), Is.EqualTo(all.Length), "no two events share a value: " + string.Join(", ", all.GroupBy(e => (long)e).Where(g => g.Count() > 1).Select(g => string.Join("=", g))));
            foreach (ScriptEvents e in all)
                Assert.That(((long)e & ((long)e - 1)) == 0 && (long)e > 0, Is.True, e + " is one positive bit");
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

        [Test]
        public void AnOnDeathHandlerMarksTheOnDeathBitAndNoOtherEventsBit()
        {
            ScriptEvents mask = MaskOf("default { on_death() { } }");

            Assert.That(mask, Is.EqualTo(ScriptEvents.on_death), "the one free bit, 1 << 27 (handoff brief 123 item B6 stage 2): the prim knows which of its scripts want to hear of a death");
            Assert.That((int)ScriptEvents.on_death, Is.EqualTo(1 << 27));
        }

        [Test]
        public void ADefaultStateWithoutOnDeathDoesNotSetTheBit()
        {
            ScriptEvents mask = MaskOf("default { touch_start(integer n) { } }");

            Assert.That((mask & ScriptEvents.on_death) != 0, Is.False);
        }

        /// <summary>The bit number of each event before the mask was widened to a <c>long</c> (handoff brief 123 item B6 stage 3): each is a number a prim's scripts and the scene have read since the mask was an <c>int</c>.</summary>
        private static readonly (string Name, int Bit)[] TheBitsOfTheIntMask =
        {
            ("attach", 0), ("state_exit", 1), ("timer", 2), ("touch", 3), ("collision", 4), ("collision_end", 5), ("collision_start", 6), ("control", 7),
            ("dataserver", 8), ("email", 9), ("http_response", 10), ("land_collision", 11), ("land_collision_end", 12), ("land_collision_start", 13), ("at_target", 14),
            ("listen", 15), ("money", 16), ("moving_end", 17), ("moving_start", 18), ("not_at_rot_target", 19), ("not_at_target", 20), ("touch_start", 21), ("object_rez", 22),
            ("remote_data", 23), ("changed", 24), ("bot_update", 25), ("transaction_result", 26), ("on_death", 27), ("run_time_permissions", 28), ("touch_end", 29),
            ("state_entry", 30), ("at_rot_target", 31),
        };

        [Test]
        public void TheMaskIsALong()
        {
            Assert.That(Enum.GetUnderlyingType(typeof(ScriptEvents)), Is.EqualTo(typeof(long)), "the int mask had no bit left for on_damage and final_damage");
        }

        [Test]
        public void EveryBitOfTheIntMaskKeepsItsValue()
        {
            foreach ((string name, int bit) in TheBitsOfTheIntMask)
            {
                ScriptEvents e = (ScriptEvents)Enum.Parse(typeof(ScriptEvents), name);
                Assert.That((long)e, Is.EqualTo(1L << bit), name + " is bit " + bit + ", as it was; at_rot_target is bit 31 and must not be sign-extended");
            }
        }

        [Test]
        public void AnAtRotTargetHandlerStillMarksOnlyTheBitItAlwaysMarked()
        {
            Assert.That((long)MaskOf("default { at_rot_target(integer h, rotation t, rotation o) { } }"), Is.EqualTo(1L << 31), "a high bit of a long mask is not sign-extended");
        }

        [Test]
        public void TheTwoDamageEventsAreInTheBitsTheWideningGave()
        {
            Assert.That((long)ScriptEvents.on_damage, Is.EqualTo(1L << 32));
            Assert.That((long)ScriptEvents.final_damage, Is.EqualTo(1L << 33));
        }

        [Test]
        public void AnOnDamageHandlerMarksTheOnDamageBitOnlyAndAFinalDamageHandlerTheFinalDamageBitOnly()
        {
            Assert.That(MaskOf("default { on_damage(integer n) { } }"), Is.EqualTo(ScriptEvents.on_damage));
            Assert.That(MaskOf("default { final_damage(integer n) { } }"), Is.EqualTo(ScriptEvents.final_damage));
            Assert.That(MaskOf("default { on_damage(integer n) { } final_damage(integer n) { } on_death() { } }"), Is.EqualTo(ScriptEvents.on_damage | ScriptEvents.final_damage | ScriptEvents.on_death));
        }
    }
}
