using System;
using System.Collections.Generic;
using System.Linq;

using Halcyon.Phlox.Compiler;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
using NUnit.Framework;

namespace CompilerTests.FullTests
{
    /// <summary>
    /// The names of Second Life's damage system (brief 123 item B6, batch S2-2, ADR scripting/0010 point 1): the 26 constants with Second Life's values, the four new functions at the next table numbers
    /// (<c>llSetDamage</c> keeps 157) and the three events at the next event numbers. A name is appended: no number that a compiled script stores moves.
    /// </summary>
    [TestFixture]
    public class DamageNames
    {
        private sealed class Collect : ILSLListener
        {
            public readonly List<string> Errors = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Errors.Add(message); }
            public bool HasErrors() { return Errors.Count > 0; }
            public void CompilationFinished() { }
        }

        private static bool Compiles(string source)
        {
            return new Halcyon.Phlox.Glue.CompilerFrontend(new Collect()).Compile(source) != null;
        }

        /// <summary>The ADR's Context: Linden Lab's definitions file, read 2026-12-08.</summary>
        private static readonly (string Name, string Value)[] Table =
        {
            ("COMBAT_CHANNEL", "2147483646"),
            ("DAMAGEABLE", "32"),
            ("DAMAGE_TYPE_IMPACT", "-1"), ("DAMAGE_TYPE_GENERIC", "0"), ("DAMAGE_TYPE_ACID", "1"), ("DAMAGE_TYPE_BLUDGEONING", "2"), ("DAMAGE_TYPE_COLD", "3"), ("DAMAGE_TYPE_ELECTRIC", "4"),
            ("DAMAGE_TYPE_FIRE", "5"), ("DAMAGE_TYPE_FORCE", "6"), ("DAMAGE_TYPE_NECROTIC", "7"), ("DAMAGE_TYPE_PIERCING", "8"), ("DAMAGE_TYPE_POISON", "9"), ("DAMAGE_TYPE_PSYCHIC", "10"),
            ("DAMAGE_TYPE_RADIANT", "11"), ("DAMAGE_TYPE_SLASHING", "12"), ("DAMAGE_TYPE_SONIC", "13"), ("DAMAGE_TYPE_EMOTIONAL", "14"),
            ("OBJECT_HEALTH", "50"), ("OBJECT_DAMAGE", "51"), ("OBJECT_DAMAGE_TYPE", "52"),
            ("PRIM_DAMAGE", "51"), ("PRIM_HEALTH", "52"),
            ("REZ_DAMAGE", "8"), ("REZ_DAMAGE_TYPE", "12"),
        };

        private const string CombatLogId = "45e0fcfa-2268-4490-a51c-3e51bdfe80d1";

        [Test]
        public void TheSetIsTwentySixConstants()
        {
            Assert.That(Table.Length + 1, Is.EqualTo(26), "COMBAT_LOG_ID is the 26th, a key");
            Assert.That(Table.Select(c => c.Name), Is.Unique);
        }

        [Test]
        public void EveryConstantIsInTheCompilersTableWithSecondLifesValue()
        {
            foreach ((string name, string value) in Table)
            {
                Assert.That(DefaultConstants.Constants.ContainsKey(name), Is.True, name + " is in the compiler's table");
                Assert.That(DefaultConstants.Constants[name].Type, Is.EqualTo(SymbolTable.INT), name + " is an integer");
                Assert.That(DefaultConstants.Constants[name].ConstValue, Is.EqualTo(value), name);
            }
        }

        [Test]
        public void TheCombatLogIdIsAKeyWithSecondLifesValue()
        {
            Assert.That(DefaultConstants.Constants.ContainsKey("COMBAT_LOG_ID"), Is.True);
            Assert.That(DefaultConstants.Constants["COMBAT_LOG_ID"].Type, Is.EqualTo(SymbolTable.KEY));
            Assert.That(DefaultConstants.Constants["COMBAT_LOG_ID"].ConstValue, Is.EqualTo(CombatLogId));
        }

        [Test]
        public void EveryNameCompilesInAScript()
        {
            string body = string.Join(" ", Table.Select((c, i) => "i = " + c.Name + ";")) + " k = COMBAT_LOG_ID;";

            Assert.That(Compiles("integer i; key k; default { state_entry() { " + body + " } }"), Is.True);
        }

        [Test]
        public void TheNamesAreSecondLifesNoHalOrIwFormExists()
        {
            foreach ((string name, _) in Table.Concat(new[] { ("COMBAT_LOG_ID", "") }))
            {
                Assert.That(DefaultConstants.Constants.ContainsKey("HAL_" + name), Is.False, name);
                Assert.That(DefaultConstants.Constants.ContainsKey("IW_" + name), Is.False, name);
            }
        }

        [Test]
        public void TheFourFunctionsHaveTheNextFreeTableNumbersAndSecondLifesSignatures()
        {
            (string Name, int Index, VarType Return, VarType[] Params, string[] Names)[] expected =
            {
                ("llGetHealth", 641, VarType.Float, new[] { VarType.Key }, new[] { "id" }),
                ("llDetectedDamage", 642, VarType.List, new[] { VarType.Integer }, new[] { "number" }),
                ("llAdjustDamage", 643, VarType.Void, new[] { VarType.Integer, VarType.Float }, new[] { "number", "new_damage" }),
                ("llDamage", 644, VarType.Void, new[] { VarType.Key, VarType.Float, VarType.Integer }, new[] { "target", "damage", "damage_type" }),
            };

            foreach (var f in expected)
            {
                Assert.That(Defaults.SystemMethods.ContainsKey(f.Name), Is.True, f.Name);
                FunctionSig sig = Defaults.SystemMethods[f.Name];
                Assert.That(sig.TableIndex, Is.EqualTo(f.Index), f.Name);
                Assert.That(sig.ReturnType, Is.EqualTo(f.Return), f.Name);
                Assert.That(sig.ParamTypes, Is.EqualTo(f.Params), f.Name);
                Assert.That(sig.ParamNames, Is.EqualTo(f.Names), f.Name);
            }

            Assert.That(Defaults.SystemMethods["llSetDamage"].TableIndex, Is.EqualTo(157), "llSetDamage keeps its number");
            Assert.That(Defaults.SystemMethods.Values.Select(f => f.TableIndex), Is.Unique, "no table number is used twice");
        }

        [Test]
        public void TheFunctionsCompileAndAWrongCallDoesNot()
        {
            Assert.That(Compiles("default { state_entry() { float h = llGetHealth(llGetOwner()); list d = llDetectedDamage(0); llAdjustDamage(0, 1.5); llDamage(llGetOwner(), 10.0, DAMAGE_TYPE_FIRE); llSetDamage(5.0); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { integer h = llGetHealth(llGetOwner()); } }"), Is.False, "a float");
            Assert.That(Compiles("default { state_entry() { float h = llGetHealth(); } }"), Is.False, "one argument");
            Assert.That(Compiles("default { state_entry() { integer d = llDetectedDamage(0); } }"), Is.False, "a list");
            Assert.That(Compiles("default { state_entry() { llAdjustDamage(0); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { llDamage(llGetOwner(), 10.0); } }"), Is.False, "three arguments");
            Assert.That(Compiles("default { state_entry() { float x = llDamage(llGetOwner(), 10.0, 0); } }"), Is.False, "returns nothing");
        }

        [Test]
        public void TheThreeEventsAreTheNextEventNumbersWithSecondLifesArguments()
        {
            SupportedEventList list = new SupportedEventList();

            // by name, so that this file compiles before the enum has the members: the enum is the numbers a compiled script stores
            Assert.That((int)Enum.Parse(typeof(SupportedEventList.Events), "ON_DEATH"), Is.EqualTo(39));
            Assert.That((int)Enum.Parse(typeof(SupportedEventList.Events), "ON_DAMAGE"), Is.EqualTo(40));
            Assert.That((int)Enum.Parse(typeof(SupportedEventList.Events), "FINAL_DAMAGE"), Is.EqualTo(41));
            Assert.That(39, Is.EqualTo((int)SupportedEventList.Events.GAME_CONTROL + 1), "appended: no event number moves");

            Assert.That(list.HasEventByName("on_death"), Is.True);
            Assert.That(list.GetEventByName("on_death").ParamTypes, Is.Empty);
            Assert.That(list.GetEventByName("on_death").TableIndex, Is.EqualTo(39));
            Assert.That(list.HasEventByName("on_damage"), Is.True);
            Assert.That(list.GetEventByName("on_damage").ParamTypes, Is.EqualTo(new[] { VarType.Integer }));
            Assert.That(list.GetEventByName("on_damage").TableIndex, Is.EqualTo(40));
            Assert.That(list.HasEventByName("final_damage"), Is.True);
            Assert.That(list.GetEventByName("final_damage").ParamTypes, Is.EqualTo(new[] { VarType.Integer }));
            Assert.That(list.GetEventByName("final_damage").TableIndex, Is.EqualTo(41));
        }

        [Test]
        public void TheEventsCompileWithTheirArgumentsAndNoOtherForm()
        {
            Assert.That(Compiles("default { on_death() { } }"), Is.True);
            Assert.That(Compiles("default { on_damage(integer num_detected) { } }"), Is.True);
            Assert.That(Compiles("default { final_damage(integer num_detected) { } }"), Is.True);
            Assert.That(Compiles("default { on_death(integer n) { } }"), Is.False, "none");
            Assert.That(Compiles("default { on_damage() { } }"), Is.False, "one");
            Assert.That(Compiles("default { final_damage(string s) { } }"), Is.False, "an integer");
        }
    }
}
