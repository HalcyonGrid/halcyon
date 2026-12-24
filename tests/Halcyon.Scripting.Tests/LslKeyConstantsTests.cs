using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>NULL_KEY</c> and the texture constants are <c>key</c> constants in Halcyon (Second Life types them <c>string</c>). These tests measure, through the real compiler and VM, the two places a script
    /// sees the difference and that a list comparison is not one of them (docs/lsl-coverage.md, "Second Life's string constants that Halcyon types as a key").
    /// </summary>
    [TestFixture]
    public class LslKeyConstantsTests : LslGapFixture
    {
        private const string NullKeyText = "00000000-0000-0000-0000-000000000000";

        [TestCase("NULL_KEY")]
        [TestCase("TEXTURE_BLANK")]
        [TestCase("TEXTURE_DEFAULT")]
        [TestCase("TEXTURE_PLYWOOD")]
        [TestCase("TEXTURE_TRANSPARENT")]
        [TestCase("TEXTURE_MEDIA")]
        [TestCase("COMBAT_LOG_ID")]
        public void AListEntryMadeFromTheConstantIsAKey(string name)
        {
            object[] g = Run("integer t; default { state_entry() { t = llGetListEntryType([" + name + "], 0); } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { 4 }), "TYPE_KEY");
        }

        [Test]
        public void ANullKeyIsFalseInAnIfAndATextureConstantIsTrue()
        {
            object[] g = Run("integer nullKey; integer blank; default { state_entry() { " +
                "if (NULL_KEY) nullKey = 1; else nullKey = 2; " +
                "if (TEXTURE_BLANK) blank = 1; else blank = 2; } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { 2, 1 }), "NULL_KEY is false, a texture constant is true");
        }

        [Test]
        public void TheVmReadsTheNullKeysTextAsFalseWhateverTheScriptCalledIt()
        {
            // The VM holds a key and a string alike and its truth test has one rule for both, so a string that holds the null key's text is false too (in Second Life a non-empty string is true).
            object[] g = Run("integer literal; integer variable; default { state_entry() { string s = \"" + NullKeyText + "\"; " +
                "if (\"" + NullKeyText + "\") literal = 1; else literal = 2; " +
                "if (s) variable = 1; else variable = 2; } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { 2, 2 }));
        }

        [Test]
        public void AKeyAndAStringOfTheSameTextAreTheSameValueInAList()
        {
            string source = "integer a; integer b; integer c; integer d; default { state_entry() { " +
                "a = llListFindList([NULL_KEY], [\"" + NullKeyText + "\"]); " +
                "b = llListFindList([\"x\", \"" + NullKeyText + "\"], [NULL_KEY]); " +
                "c = (NULL_KEY == \"" + NullKeyText + "\"); " +
                "d = llListFindList([TEXTURE_BLANK], [(string)TEXTURE_BLANK]); } }";

            object[] g = Run(source).ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { 0, 1, 1, 0 }));
        }
    }
}
