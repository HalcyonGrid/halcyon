using System;
using Halcyon.Security;
using NUnit.Framework;

namespace OpenSim.Framework.Tests.Security
{
    [TestFixture]
    public class LoginSecretTests
    {
        // md5("password")
        private const string PasswordMd5 = "5f4dcc3b5aa765d61d8327deb882cf99";

        private static string From(string supplied)
        {
            Assert.That(LoginSecret.TryFrom(supplied, out string secret), Is.True, "expected '" + supplied + "' to be accepted");
            return secret;
        }

        [Test]
        public void PlainTextIsHashedLikeUtilMd5Hash()
        {
            // The same encoding as Util.Md5Hash, which the website and the old login code use: pinned for ASCII and Unicode.
            foreach (string text in new[] { "password", "s3cret!", "päßwörd", "密码", "emoji \U0001F600", "x" })
                Assert.That(From(text), Is.EqualTo(Util.Md5Hash(text)), text);

            Assert.That(From("password"), Is.EqualTo(PasswordMd5));
        }

        [Test]
        public void ViewerFormIsTheHexAfterThePrefix()
        {
            Assert.That(From("$1$" + PasswordMd5), Is.EqualTo(PasswordMd5));
        }

        [Test]
        public void UpperCaseHexIsLowerCased()
        {
            Assert.That(From("$1$" + PasswordMd5.ToUpperInvariant()), Is.EqualTo(PasswordMd5));
            Assert.That(From("$1$5F4dcc3B5aa765D61d8327DEB882cf99"), Is.EqualTo(PasswordMd5));
        }

        [TestCase("$1$")]
        [TestCase("$1$5f4dcc3b5aa765d61d8327deb882cf9")]       // 31 digits
        [TestCase("$1$5f4dcc3b5aa765d61d8327deb882cf990")]     // 33 digits
        [TestCase("$1$5f4dcc3b5aa765d61d8327deb882cf9g")]      // not hex
        [TestCase("$1$5f4dcc3b5aa765d61d8327deb882cf9 ")]      // a space
        [TestCase("$1$ 5f4dcc3b5aa765d61d8327deb882cf99")]
        [TestCase("$1$5f4dcc3b5aa765d61d8327deb882cf9é")] // not ASCII
        [TestCase("$1$$1$5f4dcc3b5aa765d61d8327deb882cf99")]
        public void AMalformedViewerFormIsRefused(string supplied)
        {
            Assert.That(LoginSecret.TryFrom(supplied, out string secret), Is.False);
            Assert.That(secret, Is.Null);
        }

        [Test]
        public void NullIsRefused()
        {
            Assert.That(LoginSecret.TryFrom(null, out _), Is.False);
        }

        [Test]
        public void SpacesAroundAPlainPasswordAreKept()
        {
            // The old code hashed whatever it was given, spaces included: pinned.
            Assert.That(From(" password"), Is.EqualTo(Util.Md5Hash(" password")));
            Assert.That(From("password "), Is.EqualTo(Util.Md5Hash("password ")));
            Assert.That(From(" password"), Is.Not.EqualTo(PasswordMd5));
        }

        [Test]
        public void TheEmptyPasswordIsHashedLikeAnyOther()
        {
            // Existing behaviour: an account whose password is empty can be made, and verifies. md5("") = d41d8cd9...
            Assert.That(From(""), Is.EqualTo("d41d8cd98f00b204e9800998ecf8427e"));
        }

        [Test]
        public void ThePrefixIsCaseSensitive()
        {
            // "$1$" is the viewer's marker; "$1A" is not it, so that is a password in plain text.
            Assert.That(From("$1A" + PasswordMd5), Is.EqualTo(Util.Md5Hash("$1A" + PasswordMd5)));
        }
    }
}
