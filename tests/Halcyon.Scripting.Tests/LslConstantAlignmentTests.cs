using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.Phlox.Types;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Handoff brief 105 batch S1-2, the controller's decisions on constants: the <c>ESTATE_ACCESS_*_ADD/REMOVE</c> values and <c>TOUCH_INVALID_FACE</c> are Second Life's, a program compiled before
    /// (compiler-output version 1) keeps meaning what it meant, <c>LAND_BRUSH_*</c> exist and <c>llModifyLand</c> maps the brush number to a radius, and
    /// <c>llXorBase64StringsCorrect</c> xors bytes. Through the real compiler and VM.
    /// </summary>
    [TestFixture]
    public class LslConstantAlignmentTests : LslGapFixture
    {
        private IEstateModule estate;
        private ITerrainModule terrain;

        [SetUp]
        public void SetUpEstateAndTerrain()
        {
            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(World, startup);
            ((TestCommunicationsManager)World.CommsManager).Profiles.Set(Owner, 0);
            World.RegionInfo.EstateSettings.AddEstateManager(Owner);
            Assert.That(World.Permissions.CanIssueEstateCommand(Owner, false), Is.True, "the setup: the script's owner is an estate manager");

            estate = Substitute.For<IEstateModule>();
            estate.EstateBanUser(Arg.Any<UUID>(), Arg.Any<bool>()).Returns(EstateResult.Success);
            estate.EstateAllowUser(Arg.Any<UUID>(), Arg.Any<bool>()).Returns(EstateResult.Success);
            estate.EstateAllowGroup(Arg.Any<UUID>(), Arg.Any<bool>()).Returns(EstateResult.Success);
            World.RegisterModuleInterface<IEstateModule>(estate);

            terrain = Substitute.For<ITerrainModule>();
            World.RegisterModuleInterface<ITerrainModule>(terrain);
        }

        /// <summary>A script's prim in the region: the estate and land functions look the region up through the prim's group.</summary>
        private SceneObjectPart Placed()
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", 1);
            host.OwnerID = Owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            return host;
        }

        [Test]
        public void TheEstateAccessAndTouchConstantsHaveSecondLifesValues()
        {
            object[] g = Run("integer a; integer b; integer c; integer d; integer e; integer f; integer g; default { state_entry() { " +
                "a = ESTATE_ACCESS_ALLOWED_AGENT_ADD; b = ESTATE_ACCESS_ALLOWED_AGENT_REMOVE; c = ESTATE_ACCESS_ALLOWED_GROUP_ADD; d = ESTATE_ACCESS_ALLOWED_GROUP_REMOVE; " +
                "e = ESTATE_ACCESS_BANNED_AGENT_ADD; f = ESTATE_ACCESS_BANNED_AGENT_REMOVE; g = TOUCH_INVALID_FACE; } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { 4, 8, 16, 32, 64, 128, -1 }));
        }

        [Test]
        public void TheLandBrushConstantsAreSecondLifes()
        {
            object[] g = Run("integer a; integer b; integer c; integer d; integer e; integer f; default { state_entry() { " +
                "a = LAND_BRUSH_SMALL; b = LAND_BRUSH_MEDIUM; c = LAND_BRUSH_LARGE; d = LAND_SMALL_BRUSH; e = LAND_MEDIUM_BRUSH; f = LAND_LARGE_BRUSH; } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { 0, 1, 2, 1, 2, 3 }), "the deprecated three keep their (incorrect) values, which the guard pins");
        }

        [Test]
        public void ATouchFaceThatCannotBeKnownIsTheConstantAScriptComparesWith()
        {
            // llDetectedTouchFace answers -1 when no face is known (ScriptEngine/Shared/Helpers.cs); the constant must be the same number for the script's own test to match.
            Assert.That(Run("integer r; default { state_entry() { r = (-1 == TOUCH_INVALID_FACE); } }").ScriptState.Globals[0], Is.EqualTo(1));
        }

        // ---- llManageEstateAccess (called on the API: the function is a long-running call that the test shim does not run)

        private int ValueOf(string constant)
        {
            return (int)Run("integer r; default { state_entry() { r = " + constant + "; } }").ScriptState.Globals[0];
        }

        [TestCase("ESTATE_ACCESS_ALLOWED_AGENT_ADD", "allow", true)]
        [TestCase("ESTATE_ACCESS_ALLOWED_AGENT_REMOVE", "allow", false)]
        [TestCase("ESTATE_ACCESS_BANNED_AGENT_ADD", "ban", true)]
        [TestCase("ESTATE_ACCESS_BANNED_AGENT_REMOVE", "ban", false)]
        public void TheNamedConstantsDriveTheEstateModuleOnAProgramOfTheCurrentCompiler(string constant, string list, bool add)
        {
            UUID target = UUID.Random();
            ApiFor(Placed()).llManageEstateAccess(ValueOf(constant), target.ToString());

            if (list == "ban")
                estate.Received(1).EstateBanUser(target, add);
            else
                estate.Received(1).EstateAllowUser(target, add);
        }

        [Test]
        public void TheGroupConstantsDriveTheEstateModuleToo()
        {
            UUID group = UUID.Random();
            estate.EstateAllowGroup(Arg.Any<UUID>(), Arg.Any<bool>()).Returns(EstateResult.InvalidReq);   // a refusal: the test scene has no groups to name in the owner's message
            LSLSystemAPI api = ApiFor(Placed());
            api.llManageEstateAccess(ValueOf("ESTATE_ACCESS_ALLOWED_GROUP_ADD"), group.ToString());
            api.llManageEstateAccess(ValueOf("ESTATE_ACCESS_ALLOWED_GROUP_REMOVE"), group.ToString());

            Received.InOrder(() =>
            {
                estate.EstateAllowGroup(group, true);
                estate.EstateAllowGroup(group, false);
            });
        }

        [TestCase(0, "allow", true)]
        [TestCase(1, "allow", false)]
        [TestCase(4, "ban", true)]
        [TestCase(5, "ban", false)]
        public void AProgramCompiledBeforeTheChangeKeepsTheMeaningOfTheNumbersItHolds(int legacyNumber, string list, bool add)
        {
            // Version 2 and older inlined 0 to 5; a saved script goes on running on that program (ADR 0047), and 4 and 5 are now ALLOWED_AGENT_ADD and ..._REMOVE for a new one.
            UUID target = UUID.Random();
            ApiFor(Placed(), programVersion: 1).llManageEstateAccess(legacyNumber, target.ToString());

            if (list == "ban")
                estate.Received(1).EstateBanUser(target, add);
            else
                estate.Received(1).EstateAllowUser(target, add);
        }

        [Test]
        public void ANumberOfSecondLifesValuesOnAProgramOfTheCurrentCompilerIsNotReadAsALegacyOne()
        {
            UUID target = UUID.Random();
            ApiFor(Placed()).llManageEstateAccess(4, target.ToString());   // 4 is ALLOWED_AGENT_ADD now

            estate.Received(1).EstateAllowUser(target, true);
            estate.DidNotReceive().EstateBanUser(Arg.Any<UUID>(), Arg.Any<bool>());
        }

        [Test]
        public void TheQueryConstantsAreNotMoved()
        {
            Assert.That(Run("integer a; default { state_entry() { a = ESTATE_ACCESS_QUERY_CAN_MANAGE; } }").ScriptState.Globals[0], Is.EqualTo(11000));
        }

        [Test]
        public void TheCompilerOutputVersionIsPastTheOneARelease09ScriptHolds()
        {
            Assert.That(PhloxConstants.CompilerOutputVersion, Is.GreaterThanOrEqualTo(2), "a constant is inlined into the program: a 0.9.x script (version 1) holds the old numbers and a script of this build the new ones");
        }

        // ---- llModifyLand: the brush number is a size class, not a radius

        private float RadiusOf(string brush)
        {
            terrain.ClearReceivedCalls();
            Run(Placed(), "default { state_entry() { llModifyLand(LAND_RAISE, " + brush + "); } }");
            var call = terrain.ReceivedCalls().GetEnumerator();
            Assert.That(call.MoveNext(), Is.True, "llModifyLand reached the terrain module");
            object[] args = call.Current.GetArguments();
            return (float)args[5];
        }

        [TestCase("LAND_BRUSH_SMALL", 1f)]
        [TestCase("LAND_BRUSH_MEDIUM", 2f)]
        [TestCase("LAND_BRUSH_LARGE", 4f)]
        [TestCase("0", 1f)]
        [TestCase("1", 2f)]
        [TestCase("2", 4f)]
        public void TheBrushConstantsAndTheirNumbersGiveSecondLifesFootprintsAsARadius(string brush, float radius)
        {
            Assert.That(RadiusOf(brush), Is.EqualTo(radius), "a 2, 4 and 8 m footprint is a radius of 1, 2 and 4 m");
        }

        [TestCase("LAND_SMALL_BRUSH", 2f)]      // 1: what Second Life's wiki lists as a 4 m footprint
        [TestCase("LAND_MEDIUM_BRUSH", 4f)]     // 2: 8 m
        [TestCase("LAND_LARGE_BRUSH", 4f)]      // 3: 8 m
        public void TheDeprecatedConstantsGiveWhatSecondLifeDocumentsForTheirIncorrectValues(string brush, float radius)
        {
            Assert.That(RadiusOf(brush), Is.EqualTo(radius));
        }

        [TestCase("-1", 1f)]
        [TestCase("99", 4f)]
        public void ANumberOutsideTheClassesIsTheNearestClass(string brush, float radius)
        {
            Assert.That(RadiusOf(brush), Is.EqualTo(radius));
        }

        [Test]
        public void TheActionAndTheOwnerAreHandedOnWithTheScriptsPosition()
        {
            SceneObjectPart host = Placed();
            Run(host, "default { state_entry() { llModifyLand(LAND_LOWER, LAND_BRUSH_MEDIUM); } }");

            terrain.Received(1).ModifyTerrain(host.OwnerID, host.AbsolutePosition, (byte)1, (byte)2, host.OwnerID, 2f);
        }

        // ---- llXorBase64StringsCorrect

        private string Xor(byte[] a, byte[] b)
        {
            object[] g = Run("string r; default { state_entry() { r = llXorBase64StringsCorrect(\"" + System.Convert.ToBase64String(a) + "\", \"" + System.Convert.ToBase64String(b) + "\"); } }").ScriptState.Globals;
            return (string)g[0];
        }

        [Test]
        public void TheDecodedBytesAreXoredNotTheirTextReading()
        {
            // 0x80 and 0xFF are not text: the old code read them as UTF-8, and a byte above 0x7F came out as U+FFFD.
            Assert.That(Xor(new byte[] { 0x80, 0xFF, 0x01 }, new byte[] { 0x0F }), Is.EqualTo(System.Convert.ToBase64String(new byte[] { 0x8F, 0xF0, 0x0E })));
        }

        [Test]
        public void TheSecondStringRepeatsWhenShorterAndItsTailIsUnusedWhenLonger()
        {
            Assert.That(Xor(new byte[] { 1, 2, 3, 4, 5 }, new byte[] { 0xF0, 0x0F }), Is.EqualTo(System.Convert.ToBase64String(new byte[] { 0xF1, 0x0D, 0xF3, 0x0B, 0xF5 })));
            Assert.That(Xor(new byte[] { 1, 2 }, new byte[] { 0xF0, 0x0F, 0xAA, 0xBB }), Is.EqualTo(System.Convert.ToBase64String(new byte[] { 0xF1, 0x0D })));
        }

        [Test]
        public void ARunOfZeroBytesComesBackAsItWas()
        {
            byte[] data = { 0x00, 0xC3, 0xA9, 0xFF, 0x7F };
            Assert.That(Xor(data, new byte[] { 0 }), Is.EqualTo(System.Convert.ToBase64String(data)));
        }

        [Test]
        public void AnEmptyArgumentReturnsTheFirstStringAsItWas()
        {
            object[] g = Run("string a; string b; default { state_entry() { a = llXorBase64StringsCorrect(\"\", \"AAAA\"); b = llXorBase64StringsCorrect(\"QUJD\", \"\"); } }").ScriptState.Globals;
            Assert.That(g, Is.EqualTo(new object[] { "", "QUJD" }));
        }

        [Test]
        public void TheDeprecatedFirstFormStaysAsItIs()
        {
            object[] g = Run("string a; default { state_entry() { a = llXorBase64Strings(\"QUJD\", \"QUJD\"); } }").ScriptState.Globals;
            Assert.That(g[0], Is.EqualTo(""));
            Assert.That(Say.Debug, Has.Some.Contains("llXorBase64Strings"), "it still shouts that it is deprecated");
        }
    }
}
