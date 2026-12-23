using System;
using Halcyon.Framework.Communications;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The address a soft-deleted account is given (<c>deleted+&lt;id&gt;@deleted.invalid</c>) is the grid's own marker, so no change of an account's email may write one: the form is refused whatever id it holds and however it is
    /// written, and no ordinary address is taken for it.
    /// </summary>
    [TestFixture]
    public class AccountEmailRulesTests
    {
        [Test]
        public void TheFormTheDeleteWritesIsTheFormAnEmailChangeRefuses()
        {
            Guid id = Guid.NewGuid();

            Assert.That(AccountRules.IsDeletedEmailForm(AccountRules.DeletedEmail(id)), Is.True);
            Assert.That(AccountRules.IsDeletedEmail(id, AccountRules.DeletedEmail(id)), Is.True, "the exact form of an account's own address is still its marker");
        }

        [TestCase("deleted+0123456789abcdef0123456789abcdef@deleted.invalid")]
        [TestCase("Deleted+0123456789ABCDEF0123456789ABCDEF@Deleted.Invalid")]
        [TestCase("deleted+anything@deleted.invalid")]
        [TestCase("deleted+@deleted.invalid")]
        public void AnyAddressOfThatFormIsTheForm(string email)
        {
            Assert.That(AccountRules.IsDeletedEmailForm(email), Is.True);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("jane@example.org")]
        [TestCase("deleted@deleted.invalid")]
        [TestCase("deleted+x@example.org")]
        [TestCase("xdeleted+x@deleted.invalid")]
        [TestCase("jane@deleted.invalid")]
        [TestCase("deleted+x@deleted.invalid.example.org")]
        public void OtherAddressesAreNot(string email)
        {
            Assert.That(AccountRules.IsDeletedEmailForm(email), Is.False);
        }
    }
}
