using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>bans.txt and trustednetworks.txt lines (brief 35 stage 2 review F5): prefix semantics as before, ordinal, no blank or comment lines.</summary>
    [TestFixture]
    public class AddressPrefixListTests
    {
        [Test]
        public void BlankAndCommentLinesAreNotPrefixes_AndEveryOtherLineIsTrimmed()
        {
            var prefixes = AddressPrefixList.Read(new[] { "  203.0.113.50 ", "", "   ", "# a comment", "#10.", "\t10.0.\t" }, "test.txt");

            Assert.That(prefixes, Is.EqualTo(new[] { "203.0.113.50", "10.0." }));
        }

        [Test]
        public void ABlankLineBansNobody()
        {
            var prefixes = AddressPrefixList.Read(new[] { "", "203.0.113.50" }, "test.txt");

            Assert.That(AddressPrefixList.Matches(prefixes, "198.51.100.1"), Is.False);
            Assert.That(AddressPrefixList.Matches(prefixes, "203.0.113.50"), Is.True);
            Assert.That(AddressPrefixList.Matches(AddressPrefixList.Read(new string[0], "empty.txt"), "203.0.113.50"), Is.False, "an empty file matches nothing");
        }

        [Test]
        public void ThePrefixSemanticsAreUnchanged_AndOrdinal()
        {
            var prefixes = new[] { "10.0.", "2001:db8:" };

            Assert.That(AddressPrefixList.Matches(prefixes, "10.0.100.1"), Is.True, "10.0. also matches 10.0.100.1, as documented");
            Assert.That(AddressPrefixList.Matches(prefixes, "2001:db8::1"), Is.True);
            Assert.That(AddressPrefixList.Matches(prefixes, "10.1.0.1"), Is.False);
            Assert.That(AddressPrefixList.Matches(new[] { "10.0.­" }, "10.0.0.1"), Is.False, "a soft hyphen is a character, not ignorable");
        }
    }
}
