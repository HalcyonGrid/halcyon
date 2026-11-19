using System;
using System.Linq;
using Halcyon.AdminApi.Tokens;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// A stored document is read, never trusted (review 4 of brief 43 stage 5): one with <c>"scopes": null</c> used to throw an <see cref="ArgumentNullException"/> from the removed-scope check,
    /// which the store's <c>catch (JsonException)</c> does not catch, so a request that met it failed with a 500 instead of a refusal.
    /// </summary>
    [TestFixture]
    public sealed class TokenDocumentReadTests
    {
        private const string UserId = "11111111-1111-1111-1111-111111111111";

        private static string Json(string scopes)
        {
            return "{\"tokenId\":\"" + new string('a', TokenRules.TokenIdLength) + "\",\"userId\":\"" + UserId + "\",\"userName\":\"Test\",\"scopes\":" + scopes + ",\"issuedAt\":\"2026-11-18T00:00:00+00:00\"}";
        }

        [Test]
        public void ADocumentWhoseScopesAreNullIsReadAsHoldingNothingAndDoesNotThrow()
        {
            PrincipalDocument document = null;

            Assert.DoesNotThrow(() => document = TokenRules.DeserializeDocument(Json("null")));

            Assert.That(document, Is.Not.Null, "the rest of the document is well formed: it is read, and holds nothing");
            Assert.That(document.Scopes, Is.Empty);
        }

        [Test]
        public void ADocumentWithScopesAndOneWithNoneAreStillReadAsBefore()
        {
            Assert.That(TokenRules.DeserializeDocument(Json("[\"announce:write\"]")).Scopes, Is.EqualTo(new[] { "announce:write" }));
            Assert.That(TokenRules.DeserializeDocument(Json("[]")).Scopes, Is.Empty);
            Assert.That(TokenRules.DeserializeDocument(Json("[\"console:execute\",\"announce:write\"]")).Scopes, Is.EqualTo(new[] { "announce:write" }), "a removed scope is still dropped");
        }

        [TestCase("not json")]
        [TestCase("{\"scopes\": 5}")]
        [TestCase("{\"scopes\": [1, 2]}")]
        public void AMalformedDocumentIsStillNullNotAnException(string json)
        {
            Assert.That(TokenRules.DeserializeDocument(json), Is.Null);
        }
    }
}
