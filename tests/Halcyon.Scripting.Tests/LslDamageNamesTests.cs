using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Phlox.Compiler;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Stage 1 of damage and health (handoff brief 123 item B6, batch S2-2, ADR scripting/0010 points 1 and 4): the 26 constants in the compiler and in the runtime, <c>llSetDamage</c> that sets the amount
    /// a prim delivers (and no longer shouts), <c>PRIM_DAMAGE</c> and <c>PRIM_HEALTH</c> as prim parameters, the reads of health (<c>llGetHealth</c>, <c>OBJECT_HEALTH</c>, <c>OBJECT_DAMAGE</c> and
    /// <c>OBJECT_DAMAGE_TYPE</c>), <c>REZ_DAMAGE</c> and <c>REZ_DAMAGE_TYPE</c>, and the three functions that exist and do nothing yet (<c>llDamage</c>, <c>llDetectedDamage</c>, <c>llAdjustDamage</c>).
    /// Nothing is damaged by this stage. Through the real compiler and VM on the three-prim kit (the script runs in the root, link 1; the children are links 2 and 3).
    /// </summary>
    [TestFixture]
    public class LslDamageNamesTests : LslLinksetFixture
    {
        private SceneObjectPart[] kit;
        private SceneObjectPart root => kit[0];

        [SetUp]
        public void SetUpKit()
        {
            SceneObjectPart[] made = Kit(false);
            kit = new[] { made[0], made[0].ParentGroup.GetLinkNumPart(2), made[0].ParentGroup.GetLinkNumPart(3) };   // in link order: the kit is not made in it
        }

        private void Say_(string body)
        {
            Run(root, "default { state_entry() { " + body + " } }");
        }

        private object[] Globals(string declarations, string body)
        {
            return Run(root, declarations + " default { state_entry() { " + body + " } }").ScriptState.Globals;
        }

        // ---------------------------------------------------------------- the names

        private static readonly (string Name, int Value)[] Table =
        {
            ("COMBAT_CHANNEL", 2147483646), ("DAMAGEABLE", 0x20),
            ("DAMAGE_TYPE_IMPACT", -1), ("DAMAGE_TYPE_GENERIC", 0), ("DAMAGE_TYPE_ACID", 1), ("DAMAGE_TYPE_BLUDGEONING", 2), ("DAMAGE_TYPE_COLD", 3), ("DAMAGE_TYPE_ELECTRIC", 4),
            ("DAMAGE_TYPE_FIRE", 5), ("DAMAGE_TYPE_FORCE", 6), ("DAMAGE_TYPE_NECROTIC", 7), ("DAMAGE_TYPE_PIERCING", 8), ("DAMAGE_TYPE_POISON", 9), ("DAMAGE_TYPE_PSYCHIC", 10),
            ("DAMAGE_TYPE_RADIANT", 11), ("DAMAGE_TYPE_SLASHING", 12), ("DAMAGE_TYPE_SONIC", 13), ("DAMAGE_TYPE_EMOTIONAL", 14),
            ("OBJECT_HEALTH", 50), ("OBJECT_DAMAGE", 51), ("OBJECT_DAMAGE_TYPE", 52), ("PRIM_DAMAGE", 51), ("PRIM_HEALTH", 52), ("REZ_DAMAGE", 8), ("REZ_DAMAGE_TYPE", 12),
        };

        [Test]
        public void EveryConstantIsInTheRuntimeWithSecondLifesValue()
        {
            foreach ((string name, int value) in Table)
            {
                System.Reflection.FieldInfo field = typeof(ScriptBaseClass).GetField(name);
                Assert.That(field, Is.Not.Null, name + " is in the runtime's constants");
                Assert.That((int)field.GetRawConstantValue(), Is.EqualTo(value), name + " in the runtime");
                Assert.That(Convert.ToInt32(DefaultConstants.Constants[name].ConstValue), Is.EqualTo(value), name + " in the compiler");
            }
            Assert.That(typeof(ScriptBaseClass).GetField("COMBAT_LOG_ID").GetRawConstantValue(), Is.EqualTo("45e0fcfa-2268-4490-a51c-3e51bdfe80d1"), "the key, as a string constant as every key constant is");
        }

        [Test]
        public void AScriptReadsTheValuesOfTheNames()
        {
            string globals = string.Join(" ", Table.Select((c, i) => "integer g" + i + ";")) + " key id;";
            string body = string.Join(" ", Table.Select((c, i) => "g" + i + " = " + c.Name + ";")) + " id = COMBAT_LOG_ID;";

            object[] run = Globals(globals, body);

            for (int i = 0; i < Table.Length; i++)
                Assert.That((int)run[i], Is.EqualTo(Table[i].Value), Table[i].Name);
            Assert.That(run[Table.Length].ToString(), Is.EqualTo("45e0fcfa-2268-4490-a51c-3e51bdfe80d1"));
        }

        [Test]
        public void TheCallsAndEventsCompile()
        {
            Assert.That(Compiles("default { state_entry() { float h = llGetHealth(llGetOwner()); list d = llDetectedDamage(0); llAdjustDamage(0, 1.0); llDamage(llGetOwner(), 1.0, DAMAGE_TYPE_ACID); } on_death() { } on_damage(integer n) { } final_damage(integer n) { } }"), Is.True);
        }

        // ---------------------------------------------------------------- llSetDamage

        [Test]
        public void llSetDamageSetsTheAmountOfTheScriptsPrimAndNothingElse()
        {
            Say_("llSetDamage(25.0);");

            Assert.That(root.Damage, Is.EqualTo(25f));
            Assert.That(kit[1].Damage, Is.EqualTo(0f), "only the prim the script is in");
            Assert.That(kit[2].Damage, Is.EqualTo(0f));
            Assert.That(Say.Debug, Is.Empty, "it no longer shouts that it is not implemented");
            Assert.That(Delays, Is.Empty, "no delay");
        }

        [Test]
        public void llSetDamageKeepsTheTypeAndAScriptInAChildSetsTheChild()
        {
            Say_("llSetPrimitiveParams([PRIM_DAMAGE, 10.0, DAMAGE_TYPE_FIRE]);");
            Say_("llSetDamage(40.0);");

            Assert.That(root.Damage, Is.EqualTo(40f));
            Assert.That(root.DamageType, Is.EqualTo(5), "llSetDamage leaves the type");

            Run(kit[2], "default { state_entry() { llSetDamage(-30.0); } }");

            Assert.That(kit[2].Damage, Is.EqualTo(-30f), "a negative amount heals, and a child's script sets its own prim");
            Assert.That(root.Damage, Is.EqualTo(40f));
        }

        [TestCase(250.0f, 100f)]
        [TestCase(-250.0f, -100f)]
        [TestCase(100.0f, 100f)]
        [TestCase(-100.0f, -100f)]
        public void llSetDamageIsClampedToSecondLifesLimit(float asked, float expected)
        {
            Say_("llSetDamage(" + asked.ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture) + ");");

            Assert.That(root.Damage, Is.EqualTo(expected));
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void llSetDamageTakesANumberThatIsNotFiniteAsZero(float bad)
        {
            Say_("llSetDamage(30.0);");

            ApiFor(root).llSetDamage(bad);

            Assert.That(root.Damage, Is.EqualTo(0f), "a number that is not finite is 0 (the prim has no damage; it is not left at 30, and not clamped to 100)");
        }

        // ---------------------------------------------------------------- PRIM_DAMAGE and PRIM_HEALTH

        [Test]
        public void ANewPrimReadsAZeroAmountAndTypeAndAZeroHealth()
        {
            object[] g = Globals("list a; list b;", "a = llGetPrimitiveParams([PRIM_DAMAGE]); b = llGetPrimitiveParams([PRIM_HEALTH]);");

            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 0f, 0 }));
            Assert.That(((LSLList)g[1]).Data, Is.EqualTo(new object[] { 0f }));
        }

        [Test]
        public void PrimDamageAndPrimHealthAreSetAndReadOnOnePrim()
        {
            Say_("llSetPrimitiveParams([PRIM_DAMAGE, 25.0, DAMAGE_TYPE_FIRE, PRIM_HEALTH, 300.5]);");

            Assert.That((root.Damage, root.DamageType, root.Health), Is.EqualTo((25f, 5, 300.5f)));
            object[] g = Globals("list a; list b; list c;", "a = llGetPrimitiveParams([PRIM_DAMAGE]); b = llGetPrimitiveParams([PRIM_HEALTH]); c = llGetPrimitiveParams([PRIM_HEALTH, PRIM_DAMAGE, PRIM_SIZE]);");
            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 25f, 5 }));
            Assert.That(((LSLList)g[1]).Data, Is.EqualTo(new object[] { 300.5f }));
            Assert.That(((LSLList)g[2]).Data.Take(3).ToArray(), Is.EqualTo(new object[] { 300.5f, 25f, 5 }), "in the order asked");
        }

        [Test]
        public void TheRulesSetEveryPrimOfALinkSetAndReadThemInLinkOrder()
        {
            Say_("llSetLinkPrimitiveParamsFast(LINK_SET, [PRIM_DAMAGE, -40.0, DAMAGE_TYPE_ACID, PRIM_HEALTH, 12.0]);");

            foreach (SceneObjectPart part in kit)
                Assert.That((part.Damage, part.DamageType, part.Health), Is.EqualTo((-40f, 1, 12f)));

            Say_("llSetLinkPrimitiveParamsFast(3, [PRIM_HEALTH, 99.0]);");
            object[] g = Globals("list a; list b;", "a = llGetLinkPrimitiveParams(LINK_SET, [PRIM_HEALTH]); b = llGetLinkPrimitiveParams(2, [PRIM_DAMAGE]);");
            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 12f, 12f, 99f }));
            Assert.That(((LSLList)g[1]).Data, Is.EqualTo(new object[] { -40f, 1 }));
        }

        [Test]
        public void ALinkTargetSendsTheNextRulesToThatPrim()
        {
            Say_("llSetPrimitiveParams([PRIM_LINK_TARGET, 2, PRIM_DAMAGE, 5.0, 3, PRIM_LINK_TARGET, 3, PRIM_HEALTH, 7.0]);");

            Assert.That((kit[1].Damage, kit[1].DamageType), Is.EqualTo((5f, 3)));
            Assert.That(kit[2].Health, Is.EqualTo(7f));
            Assert.That((root.Damage, root.Health), Is.EqualTo((0f, 0f)));
        }

        [Test]
        public void AnIncompleteRuleSetsNothing()
        {
            Say_("llSetPrimitiveParams([PRIM_DAMAGE, 5.0]);");
            Assert.That((root.Damage, root.DamageType), Is.EqualTo((0f, 0)), "PRIM_DAMAGE takes an amount and a type");

            Say_("llSetPrimitiveParams([PRIM_HEALTH]);");
            Assert.That(root.Health, Is.EqualTo(0f));
        }

        [Test]
        public void ARuleThatWasSetBeforeAnIncompleteOneStays()
        {
            Say_("llSetPrimitiveParams([PRIM_HEALTH, 8.0, PRIM_DAMAGE, 5.0]);");

            Assert.That(root.Health, Is.EqualTo(8f), "the complete rule before it was applied");
            Assert.That(root.Damage, Is.EqualTo(0f), "the incomplete one was not");
        }

        [Test]
        public void ThePrimRulesClampTheAmountAndTakeAnyIntegerForTheType()
        {
            Say_("llSetPrimitiveParams([PRIM_DAMAGE, 500.0, 2, PRIM_HEALTH, 1000000.0]);");
            Assert.That((root.Damage, root.DamageType, root.Health), Is.EqualTo((100f, 2, 1000000f)), "the amount is limited to 100; a health is any float");

            Say_("llSetPrimitiveParams([PRIM_DAMAGE, -500.0, -1]);");
            Assert.That((root.Damage, root.DamageType), Is.EqualTo((-100f, -1)), "and to -100; the type is any integer");
        }

        [Test]
        public void ThePrimRulesTakeANumberThatIsNotFiniteAsZero()
        {
            LSLSystemAPI api = ApiFor(root);
            Say_("llSetPrimitiveParams([PRIM_DAMAGE, 20.0, 3, PRIM_HEALTH, 40.0]);");

            api.llSetPrimitiveParams(new LSLList(new object[] { ScriptBaseClass.PRIM_DAMAGE, float.NaN, 7, ScriptBaseClass.PRIM_HEALTH, float.PositiveInfinity }));

            Assert.That((root.Damage, root.DamageType, root.Health), Is.EqualTo((0f, 7, 0f)), "a number that is not finite is 0, the type is still set");
        }

        [Test]
        public void AnAmountAndATypeOfZeroClearBoth()
        {
            Say_("llSetPrimitiveParams([PRIM_DAMAGE, 20.0, 3]);");
            Say_("llSetPrimitiveParams([PRIM_DAMAGE, 0.0, 0]);");

            Assert.That((root.Damage, root.DamageType), Is.EqualTo((0f, 0)));
        }

        // ---------------------------------------------------------------- llGetHealth and the object details of a prim

        [Test]
        public void llGetHealthAnswersTheHealthOfAPrimByKeyAndZeroForAKeyThatIsNotThere()
        {
            Say_("llSetLinkPrimitiveParamsFast(2, [PRIM_HEALTH, 77.5]);");
            object[] g = Globals("float a; float b; float c; float d;", "a = llGetHealth(llGetLinkKey(2)); b = llGetHealth(llGetKey()); c = llGetHealth(\"" + UUID.Random() + "\"); d = llGetHealth(\"not a key\");");

            Assert.That((float)g[0], Is.EqualTo(77.5f));
            Assert.That((float)g[1], Is.EqualTo(0f), "a prim that has none set");
            Assert.That((float)g[2], Is.EqualTo(0f), "a key that is not in the region");
            Assert.That((float)g[3], Is.EqualTo(0f), "and a string that is no key");
            Assert.That(Say.Debug, Is.Empty);
            Assert.That(Delays, Is.Empty, "no delay");
        }

        [Test]
        public void TheObjectDetailsOfAPrimAreItsHealthDamageAndType()
        {
            Say_("llSetLinkPrimitiveParamsFast(3, [PRIM_HEALTH, 12.5, PRIM_DAMAGE, 33.0, DAMAGE_TYPE_SONIC]);");
            object[] g = Globals("list a; list b;", "key k = llGetLinkKey(3); a = llGetObjectDetails(k, [OBJECT_HEALTH, OBJECT_DAMAGE, OBJECT_DAMAGE_TYPE]); b = llGetObjectDetails(llGetLinkKey(1), [OBJECT_HEALTH, OBJECT_DAMAGE, OBJECT_DAMAGE_TYPE]);");

            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 12.5f, 33f, 13 }));
            Assert.That(((LSLList)g[1]).Data, Is.EqualTo(new object[] { 0f, 0f, 0 }), "a prim that has none: 0.0, 0.0 and 0");
        }

        [Test]
        public void TheObjectDetailsOfAKeyThatIsNotThereAreAnEmptyList()
        {
            object[] g = Globals("list a;", "a = llGetObjectDetails(\"" + UUID.Random() + "\", [OBJECT_HEALTH, OBJECT_DAMAGE, OBJECT_DAMAGE_TYPE]);");

            Assert.That(((LSLList)g[0]).Data, Is.Empty);
        }

        // ---------------------------------------------------------------- the three outside the damage events

        [Test]
        public void llDamageLlDetectedDamageAndllAdjustDamageOutsideTheEventsDoNothingAndOnlyTheAdjustSays()
        {
            object[] g = Globals("list d; float h;", "llDamage(llGetOwner(), 10.0, DAMAGE_TYPE_FIRE); llAdjustDamage(0, 1.0); d = llDetectedDamage(0); h = llGetHealth(llGetKey());");

            Assert.That(((LSLList)g[0]).Data, Is.Empty, "outside the damage events there is nothing to describe");
            Assert.That((float)g[1], Is.EqualTo(0f));
            Assert.That(Say.Debug, Has.Count.EqualTo(1), "llAdjustDamage outside on_damage says so once (stage 3); no damage module here, so llDamage does nothing and says nothing");
            Assert.That(Say.Debug[0], Does.Contain("llAdjustDamage"));
            Assert.That(Delays.Where(d => d > 20), Is.Empty, "no delay of its own: only the shout's few milliseconds");
        }
    }
}
