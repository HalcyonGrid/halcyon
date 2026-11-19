using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The contract every <see cref="ITokenStore"/> keeps (ADR 0019, handoff brief 10 stage 2), run against each
    /// implementation: <see cref="MemoryTokenStoreTests"/>, and <see cref="RespTokenStoreTests"/> on Valkey and on Garnet.
    /// Times are real and short (a second or two), because a RESP server's expiry runs on its own clock.
    /// </summary>
    public abstract class TokenStoreContract
    {
        private readonly List<IDisposable> m_opened = new List<IDisposable>();

        /// <summary>A store for one test; every test uses fresh user ids, so tests may share a server.</summary>
        protected abstract ITokenStore OpenStore();

        /// <summary>A store of its own, and the way to make it unreachable: a server that stops, or a store that is disposed.</summary>
        protected abstract Task<(ITokenStore Store, Func<Task> TakeDown)> OpenStoreToTakeDown();

        protected ITokenStore Store { get; private set; }

        [SetUp]
        public void OpenTheStore()
        {
            Store = OpenStore();
            m_opened.Add(Store);
        }

        [TearDown]
        public void CloseTheStores()
        {
            foreach (IDisposable opened in m_opened)
                opened.Dispose();
            m_opened.Clear();
        }

        protected static NewPrincipal Login(Guid userId, TimeSpan? idle = null, TimeSpan? lifetime = null, DateTimeOffset? hydratedAt = null)
        {
            return new NewPrincipal
            {
                Kind = PrincipalKind.User,
                UserId = userId,
                UserName = "Test Admin",
                Scopes = new[] { "tokens:admin", "announce:write", "regions:read" },
                EstateRoles = new[] { new EstateRole(101, "owner") },
                Label = "login",
                Origin = "login",
                IdleTimeout = idle ?? TimeSpan.FromMinutes(60),
                Lifetime = lifetime ?? TimeSpan.FromHours(12),
                HydratedAt = hydratedAt,
            };
        }

        protected static NewPrincipal Service(Guid userId, TimeSpan? lifetime = null)
        {
            return new NewPrincipal
            {
                Lifetime = lifetime,
                Kind = PrincipalKind.Service,
                UserId = userId,
                UserName = "grid manager",
                Scopes = new[] { "announce:write" },
                Label = "grid manager",
                Origin = "created by an administrator",
            };
        }

        protected static string HashOf(string token)
        {
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
        }

        // ---- create ----

        [Test]
        public async Task Create_ReturnsA64CharacterBase64UrlTokenAndTheHydratedDocument()
        {
            Guid user = Guid.NewGuid();
            IssuedToken issued = await Store.CreateAsync(Login(user));

            Assert.That(issued.Token, Has.Length.EqualTo(TokenRules.TokenLength));
            Assert.That(issued.Token, Does.Match("^[A-Za-z0-9_-]{64}$"));
            PrincipalDocument document = issued.Principal;
            Assert.That(TokenRules.IsTokenId(document.TokenId), Is.True);
            Assert.That(document.UserId, Is.EqualTo(user));
            Assert.That(document.Kind, Is.EqualTo(PrincipalKind.User));
            Assert.That(document.UserName, Is.EqualTo("Test Admin"));
            Assert.That(document.Scopes, Is.EqualTo(new[] { "announce:write", "regions:read", "tokens:admin" }), "sorted");
            Assert.That(document.EstateRoles, Is.EqualTo(new[] { new EstateRole(101, "owner") }));
            Assert.That(document.IdleTimeout, Is.EqualTo(TimeSpan.FromMinutes(60)));
            Assert.That(document.ExpiresAt, Is.EqualTo(document.IssuedAt + TimeSpan.FromHours(12)));
            Assert.That(document.IssuedAt, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromSeconds(30)));
            Assert.That(document.IssuedAt.Millisecond * TimeSpan.TicksPerMillisecond, Is.EqualTo(document.IssuedAt.Ticks % TimeSpan.TicksPerSecond), "whole milliseconds");
        }

        [Test]
        public async Task Create_EveryTokenIsDifferentAndNeitherTheTokenNorItsHashIsInTheDocument()
        {
            Guid user = Guid.NewGuid();
            HashSet<string> tokens = new HashSet<string>();
            for (int i = 0; i < 20; i++)
            {
                IssuedToken issued = await Store.CreateAsync(Login(user));
                Assert.That(tokens.Add(issued.Token), Is.True);
                string json = TokenRules.Serialize(issued.Principal);
                Assert.That(json, Does.Not.Contain(issued.Token));
                Assert.That(json, Does.Not.Contain(HashOf(issued.Token)));
                Assert.That(issued.Principal.TokenId, Is.Not.EqualTo(HashOf(issued.Token).Substring(0, 32)), "the identifier is not the hash");
                Assert.That(issued.ToString(), Does.Not.Contain(issued.Token));
            }

            // The random part (after the 22 characters that carry the user id) differs everywhere.
            Assert.That(tokens.Select(t => t.Substring(22)).Distinct().Count(), Is.EqualTo(20));
        }

        [Test]
        public async Task Create_RefusesPrincipalsThatCannotHaveAToken()
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(Login(Guid.Empty)));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid(), IdleTimeout = TimeSpan.FromMinutes(1) }),
                "an idle timeout needs a cap");
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid(), Lifetime = TimeSpan.Zero }));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid(), Scopes = new[] { "has space" } }));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid(), Label = new string('x', 201) }));
        }

        [Test]
        public async Task Create_RefusesPrincipalsTooLargeOrTooLongLived()
        {
            // Review L2: one principal must not write a document every validation reads in megabytes, or a lifetime that overflows.
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid(), UserName = new string('n', NewPrincipal.MaxUserNameLength + 1) }));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal
            {
                UserId = Guid.NewGuid(),
                EstateRoles = Enumerable.Range(0, NewPrincipal.MaxEstateRoles + 1).Select(i => new EstateRole((uint)i, "manager")).ToArray(),
            }));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid(), EstateRoles = new[] { new EstateRole(1, new string('r', 33)) } }));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid(), EstateRoles = new[] { new EstateRole(1, "") } }));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid(), Lifetime = TimeSpan.MaxValue }));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid(), Lifetime = NewPrincipal.MaxLifetime + TimeSpan.FromDays(1) }));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(new NewPrincipal
            {
                UserId = Guid.NewGuid(),
                IdleTimeout = TimeSpan.MaxValue,
                Lifetime = TimeSpan.FromHours(1),
            }));

            // The largest allowed is fine.
            IssuedToken longest = await Store.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid(), Kind = PrincipalKind.Service, Lifetime = NewPrincipal.MaxLifetime });
            Assert.That((await Store.ValidateAsync(longest.Token)).IsValid, Is.True);
        }

        // ---- validate ----

        [Test]
        public async Task Validate_ReturnsTheDocumentAsStored()
        {
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid()));

            TokenCheck check = await Store.ValidateAsync(issued.Token);

            Assert.That(check.IsValid, Is.True, check.ToString());
            Assert.That(check.Refusal, Is.EqualTo(TokenRefusal.None));
            Assert.That(TokenRules.Serialize(check.Principal), Is.EqualTo(TokenRules.Serialize(issued.Principal)));
            Assert.That(check.ToString(), Does.Not.Contain(issued.Token));
        }

        [Test]
        public async Task Validate_AServiceTokenWithNoExpiryStaysValid()
        {
            IssuedToken issued = await Store.CreateAsync(Service(Guid.NewGuid()));

            Assert.That(issued.Principal.ExpiresAt, Is.Null);
            Assert.That(issued.Principal.IdleTimeout, Is.Null);
            Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True);
            await Task.Delay(1200);
            Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True);
        }

        [Test]
        public async Task Validate_UseSlidesTheIdleTimeout()
        {
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid(), idle: TimeSpan.FromMilliseconds(1500), lifetime: TimeSpan.FromSeconds(60)));

            // Used every 400 ms for 4 seconds, well past one idle timeout.
            Stopwatch watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(4))
            {
                TokenCheck check = await Store.ValidateAsync(issued.Token);
                Assert.That(check.IsValid, Is.True, "after " + watch.ElapsedMilliseconds + " ms: " + check);
                await Task.Delay(400);
            }
        }

        [Test]
        public async Task Peek_JudgesAsValidateDoesButNeverSlidesTheIdleTimeout()
        {
            // The same token, used every 300 ms for 4 seconds: Validate keeps it alive past its 1.5 s idle timeout (the test above),
            // Peek does not, so a stream that only re-checks its token cannot keep a login from idling out (review F4).
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid(), idle: TimeSpan.FromMilliseconds(1500), lifetime: TimeSpan.FromSeconds(60)));
            Assert.That((await Store.PeekAsync(issued.Token)).IsValid, Is.True);
            Assert.That((await Store.PeekAsync(issued.Token)).Principal.TokenId, Is.EqualTo(issued.Principal.TokenId));

            TokenCheck check = null;
            Stopwatch watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(4))
            {
                check = await Store.PeekAsync(issued.Token);
                if (!check.IsValid)
                    break;
                await Task.Delay(300);
            }

            Assert.That(check.IsValid, Is.False, "peeking every 300 ms did not keep a 1.5 s idle token alive");
            Assert.That(check.Refusal, Is.EqualTo(TokenRefusal.Unknown));
            Assert.That(watch.Elapsed, Is.GreaterThan(TimeSpan.FromMilliseconds(900)).And.LessThan(TimeSpan.FromSeconds(3.5)), "it lapsed when idle, not at once");
        }

        [Test]
        public async Task Peek_AValidateInBetweenStillSlidesAsItAlwaysDid()
        {
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid(), idle: TimeSpan.FromMilliseconds(1500), lifetime: TimeSpan.FromSeconds(60)));

            Stopwatch watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(3.5))
            {
                Assert.That((await Store.PeekAsync(issued.Token)).IsValid, Is.True, "after " + watch.ElapsedMilliseconds + " ms");
                Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True);
                await Task.Delay(400);
            }
        }

        [Test]
        public async Task Peek_KeepsEveryRevocationGuarantee()
        {
            Guid user = Guid.NewGuid();
            IssuedToken one = await Store.CreateAsync(Login(user));
            IssuedToken all = await Store.CreateAsync(Login(user));
            IssuedToken service = await Store.CreateAsync(Service(user));
            Assert.That((await Store.PeekAsync(service.Token)).IsValid, Is.True, "a token with no idle timeout");

            Assert.That(await Store.RevokeAsync(one.Principal.TokenId), Is.True);
            Assert.That((await Store.PeekAsync(one.Token)).Refusal, Is.EqualTo(TokenRefusal.Unknown), "revoked one by one");

            await Store.RevokeAllAsync(user);
            Assert.That((await Store.PeekAsync(all.Token)).Refusal, Is.EqualTo(TokenRefusal.Revoked), "revoked by the marker");
            Assert.That((await Store.PeekAsync(service.Token)).Refusal, Is.EqualTo(TokenRefusal.Revoked));

            Assert.That((await Store.PeekAsync("not a token")).Refusal, Is.EqualTo(TokenRefusal.Malformed));
            Assert.That((await Store.PeekAsync(new string('A', 64))).IsValid, Is.False);
        }

        [Test]
        public async Task Peek_AnAbsoluteCapEndsAWellPeekedToken()
        {
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid(), idle: TimeSpan.FromSeconds(30), lifetime: TimeSpan.FromMilliseconds(1500)));
            Assert.That((await Store.PeekAsync(issued.Token)).IsValid, Is.True);

            await Task.Delay(2200);

            Assert.That((await Store.PeekAsync(issued.Token)).IsValid, Is.False);
        }

        [Test]
        public async Task Validate_AnIdleTokenLapses()
        {
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid(), idle: TimeSpan.FromMilliseconds(800), lifetime: TimeSpan.FromSeconds(60)));
            Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True);

            await Task.Delay(1500);

            TokenCheck check = await Store.ValidateAsync(issued.Token);
            Assert.That(check.IsValid, Is.False);
            Assert.That(check.Refusal, Is.EqualTo(TokenRefusal.Unknown));
            Assert.That(await Store.FindAsync(issued.Principal.TokenId), Is.Null);
        }

        [Test]
        public async Task Validate_TheAbsoluteCapEndsAWellUsedToken()
        {
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid(), idle: TimeSpan.FromMilliseconds(1000), lifetime: TimeSpan.FromMilliseconds(2000)));
            DateTimeOffset cap = issued.Principal.ExpiresAt.Value;

            bool refused = false;
            Stopwatch watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(3.5))
            {
                TokenCheck check = await Store.ValidateAsync(issued.Token);
                if (!check.IsValid)
                {
                    refused = true;
                    Assert.That(check.Refusal, Is.EqualTo(TokenRefusal.Unknown).Or.EqualTo(TokenRefusal.Expired));
                }
                else
                {
                    Assert.That(refused, Is.False, "valid again after it was refused");
                    Assert.That(DateTimeOffset.UtcNow, Is.LessThan(cap + TimeSpan.FromMilliseconds(250)), "valid past its cap");
                }
                await Task.Delay(200);
            }

            Assert.That(refused, Is.True);
        }

        [Test]
        public async Task Validate_RefusesMalformedAndOversizedTokensWithoutReadingTheStore()
        {
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid()));
            string valid = issued.Token;

            string[] malformed =
            {
                null,
                "",
                "abc",
                valid.Substring(1),
                valid + "A",
                valid.Substring(0, 63) + "=",
                valid.Substring(0, 63) + "+",
                valid.Substring(0, 63) + "/",
                valid.Substring(0, 63) + " ",
                " " + valid.Substring(1),
                "Bearer " + valid,
                new string('A', 64),
                new string('A', 1024 * 1024),
                valid.Substring(0, 32) + "é" + valid.Substring(33),
                valid.Substring(0, 32) + "\0" + valid.Substring(33),
            };

            Stopwatch watch = Stopwatch.StartNew();
            foreach (string token in malformed)
            {
                TokenCheck check = await Store.ValidateAsync(token);
                Assert.That(check.IsValid, Is.False, token == null ? "null" : token.Length > 80 ? token.Length + " characters" : token);
                Assert.That(check.Refusal, Is.EqualTo(TokenRefusal.Malformed), token == null ? "null" : token.Length > 80 ? token.Length + " characters" : token);
            }
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));

            Assert.That((await Store.ValidateAsync(valid)).IsValid, Is.True, "the real one still works");
        }

        [Test]
        public async Task Validate_AnyChangeToATokenFindsNothing()
        {
            Guid user = Guid.NewGuid();
            IssuedToken issued = await Store.CreateAsync(Login(user));
            string token = issued.Token;
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

            for (int i = 0; i < token.Length; i++)
            {
                char replacement = alphabet[(alphabet.IndexOf(token[i]) + 1) % alphabet.Length];
                string changed = token.Substring(0, i) + replacement + token.Substring(i + 1);
                TokenCheck check = await Store.ValidateAsync(changed);
                Assert.That(check.IsValid, Is.False, "character " + i);
            }

            // Another user's id in front of this token's secret.
            IssuedToken other = await Store.CreateAsync(Login(Guid.NewGuid()));
            string spliced = other.Token.Substring(0, 22) + token.Substring(22);
            Assert.That((await Store.ValidateAsync(spliced)).IsValid, Is.False);
        }

        [Test]
        public async Task Validate_WhatATokenHoldsComesFromTheStoreNeverFromTheToken()
        {
            // Two tokens of one user with different scopes each come back with their own; a token in the right format for
            // that user that the store never issued holds nothing; the user id in a token grants nothing by itself.
            Guid user = Guid.NewGuid();
            IssuedToken narrow = await Store.CreateAsync(Service(user));
            IssuedToken wide = await Store.CreateAsync(Login(user));

            Assert.That((await Store.ValidateAsync(narrow.Token)).Principal.Scopes, Is.EqualTo(new[] { "announce:write" }));
            Assert.That((await Store.ValidateAsync(wide.Token)).Principal.Scopes, Is.EqualTo(new[] { "announce:write", "regions:read", "tokens:admin" }));

            string invented = TokenRules.NewToken(user);
            TokenCheck check = await Store.ValidateAsync(invented);
            Assert.That(check.IsValid, Is.False);
            Assert.That(check.Refusal, Is.EqualTo(TokenRefusal.Unknown));
            Assert.That(check.Principal, Is.Null);
        }

        // ---- revoke ----

        [Test]
        public async Task Revoke_OneTokenByItsIdentifier()
        {
            Guid user = Guid.NewGuid();
            IssuedToken first = await Store.CreateAsync(Login(user));
            IssuedToken second = await Store.CreateAsync(Login(user));

            Assert.That(await Store.RevokeAsync(first.Principal.TokenId), Is.True);

            TokenCheck check = await Store.ValidateAsync(first.Token);
            Assert.That(check.IsValid, Is.False);
            Assert.That(check.Refusal, Is.EqualTo(TokenRefusal.Unknown));
            Assert.That((await Store.ValidateAsync(second.Token)).IsValid, Is.True);
            Assert.That(await Store.RevokeAsync(first.Principal.TokenId), Is.False, "already gone");
            Assert.That(await Store.FindAsync(first.Principal.TokenId), Is.Null);
        }

        [Test]
        public async Task Revoke_UnknownAndMalformedIdentifiersRevokeNothing()
        {
            Assert.That(await Store.RevokeAsync(null), Is.False);
            Assert.That(await Store.RevokeAsync(""), Is.False);
            Assert.That(await Store.RevokeAsync("not an id"), Is.False);
            Assert.That(await Store.RevokeAsync(new string('0', 32)), Is.False);
            Assert.That(await Store.RevokeAsync(new string('A', 32)), Is.False, "upper case is not an identifier");
            Assert.That(await Store.RevokeAsync(new string('a', 4096)), Is.False);
        }

        [Test]
        public async Task Revoke_TheTokenIsNotItsOwnIdentifier()
        {
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid()));

            Assert.That(await Store.RevokeAsync(issued.Token), Is.False);
            Assert.That(await Store.RevokeAsync(HashOf(issued.Token)), Is.False);
            Assert.That(await Store.RevokeAsync(HashOf(issued.Token).Substring(0, 32)), Is.False);
            Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True);
        }

        [Test]
        public async Task RevokeAll_RefusesEveryEarlierTokenOfTheUserAndOnlyThatUser()
        {
            Guid user = Guid.NewGuid();
            Guid bystander = Guid.NewGuid();
            IssuedToken login = await Store.CreateAsync(Login(user));
            IssuedToken service = await Store.CreateAsync(Service(user));
            IssuedToken other = await Store.CreateAsync(Login(bystander));

            DateTimeOffset marker = await Store.RevokeAllAsync(user);

            Assert.That(marker, Is.GreaterThan(login.Principal.IssuedAt));
            Assert.That(marker, Is.GreaterThan(service.Principal.IssuedAt));
            foreach (IssuedToken revoked in new[] { login, service })
            {
                TokenCheck check = await Store.ValidateAsync(revoked.Token);
                Assert.That(check.IsValid, Is.False);
                Assert.That(check.Refusal, Is.EqualTo(TokenRefusal.Revoked));
                Assert.That(await Store.FindAsync(revoked.Principal.TokenId), Is.Null);
            }
            Assert.That((await Store.ValidateAsync(other.Token)).IsValid, Is.True);
            Assert.That(await Store.ListAsync(user), Is.Empty);
        }

        [Test]
        public async Task RevokeAll_TokensIssuedAfterTheMarkerRemainValid()
        {
            Guid user = Guid.NewGuid();
            IssuedToken before = await Store.CreateAsync(Login(user));
            DateTimeOffset marker = await Store.RevokeAllAsync(user);
            await Task.Delay(5);

            IssuedToken after = await Store.CreateAsync(Login(user));

            Assert.That(after.Principal.IssuedAt, Is.GreaterThanOrEqualTo(marker));
            Assert.That((await Store.ValidateAsync(after.Token)).IsValid, Is.True);
            Assert.That((await Store.ValidateAsync(before.Token)).IsValid, Is.False);
            Assert.That((await Store.ListAsync(user)).Select(s => s.Principal.TokenId), Is.EqualTo(new[] { after.Principal.TokenId }));

            // A second revocation catches the new one too.
            await Store.RevokeAllAsync(user);
            Assert.That((await Store.ValidateAsync(after.Token)).IsValid, Is.False);
        }

        [TestCase(24)]
        [TestCase(64)]
        [TestCase(200)]
        public async Task RevokeAll_ManyConcurrentCallsAllSucceedAndTheMarkerNeverGoesBack(int callers)
        {
            // Review F6: contention between callers must not make a call give up and report the store as down (it used to, past
            // about 30 callers). That the marker never goes back is held by the deterministic RESP test
            // (RevokeAll_AMarkerWrittenBetweenTheReadAndTheWriteIsNotLowered): a race of this kind is too rarely lost to be a test.
            Guid user = Guid.NewGuid();
            for (int round = 0; round < 3; round++)
            {
                DateTimeOffset[] markers = await Task.WhenAll(Enumerable.Range(0, callers).Select(i => Task.Run(() => Store.RevokeAllAsync(user))));
                DateTimeOffset highest = markers.Max();

                // A token issued just before the highest marker any call returned must be refused: the marker in force is at least that.
                DateTimeOffset now = await Store.NowAsync();
                DateTimeOffset justBefore = highest - TimeSpan.FromMilliseconds(1);
                if (justBefore > now)
                    justBefore = now;
                IssuedToken token = await Store.CreateAsync(Login(user, hydratedAt: justBefore));
                Assert.That((await Store.ValidateAsync(token.Token)).Refusal, Is.EqualTo(TokenRefusal.Revoked), "round " + round);
                Assert.That(await Store.RevokeAllAsync(user), Is.GreaterThanOrEqualTo(highest), "round " + round);
            }
        }

        // ---- revoking up to a recorded time (review F4) ----

        [Test]
        public async Task RevokeAllAt_RefusesWhatWasIssuedBeforeThatTimeAndKeepsALoginMadeAfterIt()
        {
            // A change was made at `at`, the store was away, a login was made after it, and only now is the revocation applied.
            Guid user = Guid.NewGuid();
            IssuedToken before = await Store.CreateAsync(Login(user));
            await Task.Delay(30);
            DateTimeOffset at = await Store.NowAsync();
            await Task.Delay(30);
            IssuedToken after = await Store.CreateAsync(Login(user));

            DateTimeOffset marker = await Store.RevokeAllAtAsync(user, at);

            Assert.That(marker, Is.EqualTo(at + TimeSpan.FromMilliseconds(1)));
            Assert.That((await Store.ValidateAsync(before.Token)).Refusal, Is.EqualTo(TokenRefusal.Revoked));
            Assert.That((await Store.ValidateAsync(after.Token)).IsValid, Is.True, "issued after the change: not revoked by the late write");
        }

        [Test]
        public async Task RevokeAllAt_NeverLowersAMarkerAlreadyAhead()
        {
            Guid user = Guid.NewGuid();
            DateTimeOffset ahead = await Store.RevokeAllAsync(user);

            DateTimeOffset marker = await Store.RevokeAllAtAsync(user, ahead - TimeSpan.FromHours(1));

            Assert.That(marker, Is.EqualTo(ahead), "the marker in force is returned");
            Assert.That(await Store.RevokeAllAsync(user), Is.GreaterThanOrEqualTo(ahead));
            IssuedToken token = await Store.CreateAsync(Login(user, hydratedAt: ahead - TimeSpan.FromMilliseconds(5)));
            Assert.That((await Store.ValidateAsync(token.Token)).Refusal, Is.EqualTo(TokenRefusal.Revoked), "the later marker still refuses");
        }

        [Test]
        public async Task RevokeAllAt_RefusesATimeFurtherAheadThanTheClocksCanDifferAndWritesNothing()
        {
            // A process whose clock is far ahead would write a marker that refuses tokens not yet issued.
            Guid user = Guid.NewGuid();
            DateTimeOffset now = await Store.NowAsync();

            await Assert.ThrowsAsync<ArgumentException>(() => Store.RevokeAllAtAsync(user, now + TimeSpan.FromHours(1)));

            IssuedToken token = await Store.CreateAsync(Login(user));
            Assert.That((await Store.ValidateAsync(token.Token)).IsValid, Is.True, "no marker was written");
        }

        [Test]
        public async Task RevokeAllAt_WithTheStoreDownFailsClosed()
        {
            (ITokenStore store, Func<Task> takeDown) = await OpenStoreToTakeDown();
            using (store)
            {
                DateTimeOffset at = await store.NowAsync();
                await takeDown();

                await Assert.ThrowsAsync<TokenStoreUnavailableException>(() => store.RevokeAllAtAsync(Guid.NewGuid(), at));
            }
        }

        // ---- the issue floor (review M2) ----

        [Test]
        public async Task Now_IsTheStoresClockInWholeMilliseconds()
        {
            DateTimeOffset now = await Store.NowAsync();

            Assert.That(now, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromSeconds(30)));
            Assert.That(now.Ticks % TimeSpan.TicksPerMillisecond, Is.EqualTo(0));
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid()));
            Assert.That(issued.Principal.IssuedAt, Is.GreaterThanOrEqualTo(now));
        }

        [Test]
        public async Task Create_ATokenHydratedBeforeARevokeAllIsBornRevoked()
        {
            // A login takes the floor, reads the account; an administrator changes it and the hook revokes everything; the
            // login then issues its token. That token carries what was read before the change, so it must not be valid.
            Guid user = Guid.NewGuid();
            DateTimeOffset floor = await Store.NowAsync();
            await Store.RevokeAllAsync(user);

            IssuedToken raced = await Store.CreateAsync(Login(user, hydratedAt: floor));

            Assert.That(raced.Principal.IssuedAt, Is.EqualTo(floor), "the issue time is the hydration's");
            Assert.That(raced.Principal.ExpiresAt, Is.EqualTo(floor + TimeSpan.FromHours(12)), "the cap counts from it too");
            Assert.That((await Store.ValidateAsync(raced.Token)).Refusal, Is.EqualTo(TokenRefusal.Revoked));

            // A login that read the account after the revocation is valid.
            await Task.Delay(5);
            IssuedToken fresh = await Store.CreateAsync(Login(user, hydratedAt: await Store.NowAsync()));
            Assert.That((await Store.ValidateAsync(fresh.Token)).IsValid, Is.True);
        }

        [Test]
        public async Task Create_RefusesAHydrationTimeInTheFutureOrLongPast()
        {
            DateTimeOffset now = await Store.NowAsync();

            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(Login(Guid.NewGuid(), hydratedAt: now + TimeSpan.FromMinutes(5))));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateAsync(Login(Guid.NewGuid(), hydratedAt: now - TokenRules.MaxHydrationAge - TimeSpan.FromMinutes(1))));
        }

        [Test]
        public async Task Revoke_ConcurrentValidationsNeverSucceedAfterTheRevocationReturns()
        {
            Guid user = Guid.NewGuid();
            IssuedToken one = await Store.CreateAsync(Login(user, idle: TimeSpan.FromSeconds(30), lifetime: TimeSpan.FromMinutes(5)));
            IssuedToken all = await Store.CreateAsync(Login(user, idle: TimeSpan.FromSeconds(30), lifetime: TimeSpan.FromMinutes(5)));

            long revokedOne = 0;
            long revokedAll = 0;
            ConcurrentBag<string> failures = new ConcurrentBag<string>();
            using CancellationTokenSource stop = new CancellationTokenSource();

            async Task Hammer(IssuedToken issued)
            {
                while (!stop.IsCancellationRequested)
                {
                    bool revokedBefore = Interlocked.Read(ref revokedOne) == 1 && issued == one || Interlocked.Read(ref revokedAll) == 1 && issued == all;
                    TokenCheck check = await Store.ValidateAsync(issued.Token);
                    if (revokedBefore && check.IsValid)
                        failures.Add("valid after its revocation returned: " + (issued == one ? "one" : "all"));
                }
            }

            Task[] hammers = Enumerable.Range(0, 8).Select(i => Task.Run(() => Hammer(i % 2 == 0 ? one : all))).ToArray();
            await Task.Delay(300);
            Assert.That(await Store.RevokeAsync(one.Principal.TokenId), Is.True);
            Interlocked.Exchange(ref revokedOne, 1);
            await Store.RevokeAllAsync(user);
            Interlocked.Exchange(ref revokedAll, 1);
            await Task.Delay(300);
            stop.Cancel();
            await Task.WhenAll(hammers);

            Assert.That(failures, Is.Empty);
            Assert.That((await Store.ValidateAsync(one.Token)).IsValid, Is.False);
            Assert.That((await Store.ValidateAsync(all.Token)).IsValid, Is.False);
        }

        // ---- list and find ----

        [Test]
        public async Task List_ShowsAUsersLiveTokensOldestFirstAndNeverTheToken()
        {
            Guid user = Guid.NewGuid();
            IssuedToken a = await Store.CreateAsync(Login(user));
            await Task.Delay(3);
            IssuedToken b = await Store.CreateAsync(Service(user));
            await Task.Delay(3);
            IssuedToken c = await Store.CreateAsync(Login(user));
            IssuedToken elsewhere = await Store.CreateAsync(Login(Guid.NewGuid()));
            await Store.RevokeAsync(b.Principal.TokenId);

            IReadOnlyList<TokenSummary> listed = await Store.ListAsync(user);

            Assert.That(listed.Select(s => s.Principal.TokenId), Is.EqualTo(new[] { a.Principal.TokenId, c.Principal.TokenId }));
            Assert.That(listed.All(s => s.Principal.UserId == user), Is.True);
            foreach (TokenSummary summary in listed)
            {
                string shown = TokenRules.Serialize(summary.Principal) + summary;
                foreach (IssuedToken issued in new[] { a, b, c, elsewhere })
                {
                    Assert.That(shown, Does.Not.Contain(issued.Token));
                    Assert.That(shown, Does.Not.Contain(HashOf(issued.Token)));
                }
            }
            Assert.That(await Store.ListAsync(Guid.NewGuid()), Is.Empty);
        }

        [Test]
        public async Task List_DropsTokensThatLapsed()
        {
            Guid user = Guid.NewGuid();
            await Store.CreateAsync(Login(user, idle: TimeSpan.FromMilliseconds(500), lifetime: TimeSpan.FromMilliseconds(700)));
            IssuedToken kept = await Store.CreateAsync(Login(user));

            await Task.Delay(1200);

            Assert.That((await Store.ListAsync(user)).Select(s => s.Principal.TokenId), Is.EqualTo(new[] { kept.Principal.TokenId }));
        }

        [Test]
        public async Task Find_ShowsWhenATokenWasLastUsed()
        {
            IssuedToken issued = await Store.CreateAsync(Service(Guid.NewGuid()));

            TokenSummary before = await Store.FindAsync(issued.Principal.TokenId);
            Assert.That(before, Is.Not.Null);
            Assert.That(before.LastUsedAt, Is.Null);
            Assert.That(before.Principal.Label, Is.EqualTo("grid manager"));

            await Store.ValidateAsync(issued.Token);
            TokenSummary after = await Store.FindAsync(issued.Principal.TokenId);
            Assert.That(after.LastUsedAt, Is.Not.Null);
            Assert.That(after.LastUsedAt.Value, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromSeconds(30)));

            Assert.That(await Store.FindAsync("nothing"), Is.Null);
            Assert.That(await Store.FindAsync(new string('f', 32)), Is.Null);
        }

        // ---- throttle ----

        [Test]
        public async Task Throttle_CountsWithinItsWindowAndThenForgets()
        {
            string key = "name:" + Guid.NewGuid().ToString("N");
            string other = "address:" + Guid.NewGuid().ToString("N");
            TimeSpan window = TimeSpan.FromMilliseconds(800);

            Assert.That(await Store.GetThrottleAsync(key), Is.EqualTo(0));
            ThrottleCount first = await Store.IncrementThrottleAsync(key, window);
            ThrottleCount second = await Store.IncrementThrottleAsync(key, window);
            ThrottleCount third = await Store.IncrementThrottleAsync(key, window);
            await Store.IncrementThrottleAsync(other, window);

            Assert.That(new[] { first.Count, second.Count, third.Count }, Is.EqualTo(new[] { 1L, 2L, 3L }));
            Assert.That(third.RetryAfter, Is.GreaterThan(TimeSpan.Zero).And.LessThanOrEqualTo(window));
            Assert.That(await Store.GetThrottleAsync(key), Is.EqualTo(3));
            Assert.That(await Store.GetThrottleAsync(other), Is.EqualTo(1));

            await Task.Delay(1300);

            Assert.That(await Store.GetThrottleAsync(key), Is.EqualTo(0), "the window lapsed");
            Assert.That((await Store.IncrementThrottleAsync(key, window)).Count, Is.EqualTo(1));
            await Store.ResetThrottleAsync(key);
            Assert.That(await Store.GetThrottleAsync(key), Is.EqualTo(0));
        }

        [Test]
        public async Task Throttle_RefusesKeysItCannotUse()
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Store.IncrementThrottleAsync("", TimeSpan.FromSeconds(1)));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.IncrementThrottleAsync(new string('k', TokenRules.MaxThrottleKeyLength + 1), TimeSpan.FromSeconds(1)));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.IncrementThrottleAsync("k", TimeSpan.Zero));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.IncrementThrottleAsync("k", TokenRules.MaxThrottleWindow + TimeSpan.FromSeconds(1)));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.IncrementThrottleAsync("k", TimeSpan.MaxValue));
            await Assert.ThrowsAsync<ArgumentException>(() => Store.GetThrottleAsync(null));
        }

        // ---- failure and secrecy ----

        [Test]
        public async Task StoreDown_EveryOperationFailsClosed()
        {
            (ITokenStore store, Func<Task> takeDown) = await OpenStoreToTakeDown();
            m_opened.Add(store);
            IssuedToken issued = await store.CreateAsync(Login(Guid.NewGuid()));
            Assert.That(store.IsAvailable, Is.True);

            await takeDown();

            TokenStoreUnavailableException e = await Assert.ThrowsAsync<TokenStoreUnavailableException>(() => store.ValidateAsync(issued.Token));
            Assert.That(e.Message, Does.Not.Contain(issued.Token));
            Assert.That(e.InnerException, Is.Null, "the client library's exception text can name keys");
            TokenStoreUnavailableException peeked = await Assert.ThrowsAsync<TokenStoreUnavailableException>(() => store.PeekAsync(issued.Token));
            Assert.That(peeked.Message, Does.Not.Contain(issued.Token));
            try
            {
                // A malformed token is refused without a read, so the store being down may not show.
                Assert.That((await store.ValidateAsync("not a token")).IsValid, Is.False);
            }
            catch (TokenStoreUnavailableException)
            {
            }
            await Assert.ThrowsAsync<TokenStoreUnavailableException>(() => store.CreateAsync(Login(Guid.NewGuid())));
            await Assert.ThrowsAsync<TokenStoreUnavailableException>(() => store.RevokeAsync(issued.Principal.TokenId));
            await Assert.ThrowsAsync<TokenStoreUnavailableException>(() => store.RevokeAllAsync(issued.Principal.UserId));
            await Assert.ThrowsAsync<TokenStoreUnavailableException>(() => store.ListAsync(issued.Principal.UserId));
            await Assert.ThrowsAsync<TokenStoreUnavailableException>(() => store.FindAsync(issued.Principal.TokenId));
            await Assert.ThrowsAsync<TokenStoreUnavailableException>(() => store.IncrementThrottleAsync("k", TimeSpan.FromSeconds(1)));
            Assert.That(store.IsAvailable, Is.False);
        }

        [Test]
        public async Task Logs_NeverHoldATokenOrItsHash()
        {
            List<string> secrets = new List<string>();
            using (LogCapture log = new LogCapture())
            {
                Guid user = Guid.NewGuid();
                IssuedToken login = await Store.CreateAsync(Login(user, idle: TimeSpan.FromMilliseconds(600), lifetime: TimeSpan.FromSeconds(30)));
                IssuedToken service = await Store.CreateAsync(Service(user));
                secrets.AddRange(new[] { login.Token, service.Token, HashOf(login.Token), HashOf(service.Token) });

                await Store.ValidateAsync(login.Token);
                await Store.ValidateAsync(login.Token.Substring(0, 63) + (login.Token[63] == 'A' ? 'B' : 'A'));
                await Store.ValidateAsync(new string('x', 5000));
                await Store.ListAsync(user);
                await Store.FindAsync(service.Principal.TokenId);
                await Store.RevokeAsync(service.Principal.TokenId);
                await Store.IncrementThrottleAsync("name:test admin", TimeSpan.FromSeconds(1));
                await Task.Delay(900);
                await Store.ValidateAsync(login.Token);
                await Store.RevokeAllAsync(user);
                await Store.ValidateAsync(login.Token);

                (ITokenStore downStore, Func<Task> takeDown) = await OpenStoreToTakeDown();
                m_opened.Add(downStore);
                IssuedToken doomed = await downStore.CreateAsync(Login(Guid.NewGuid()));
                secrets.AddRange(new[] { doomed.Token, HashOf(doomed.Token) });
                await takeDown();
                try
                {
                    await downStore.ValidateAsync(doomed.Token);
                }
                catch (TokenStoreUnavailableException)
                {
                }

                string all = String.Join("\n", log.Lines);
                foreach (string secret in secrets)
                {
                    Assert.That(all, Does.Not.Contain(secret));
                    Assert.That(all, Does.Not.Contain(secret.Substring(0, 16)), "not even a prefix");
                }
            }
        }

        // ---- scopes that were removed (brief 43 stage 5: the console's two) ----

        [Test]
        public async Task ATokenThatStillNamesARemovedScopeKeepsItsOtherScopesAndTheNameIsDroppedWithOneLogLine()
        {
            // A token issued before the remote console was removed holds console:execute (and, here, console:read). The store reads it back without those names and says so once.
            TokenRules.ForgetNamedRemovedScopes();
            using LogCapture log = new LogCapture();
            IssuedToken old = await Store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.Service,
                UserId = Guid.NewGuid(),
                UserName = "grid manager",
                Scopes = new[] { "console:execute", "console:read", "announce:write" },
                Label = "issued before the console was removed",
                Origin = "created by an administrator",
            });

            TokenCheck first = await Store.ValidateAsync(old.Token);
            TokenCheck second = await Store.ValidateAsync(old.Token);

            Assert.That(first.IsValid, Is.True, "the token still works for what it can do");
            Assert.That(first.Principal.Scopes, Is.EqualTo(new[] { "announce:write" }));
            Assert.That(second.Principal.Scopes, Is.EqualTo(new[] { "announce:write" }));
            Assert.That(log.Lines.Count(l => l.Contains("console:execute") && l.Contains("removed")), Is.EqualTo(1), "named once, not on every request");
            Assert.That(log.Lines.Count(l => l.Contains("console:read") && l.Contains("removed")), Is.EqualTo(1));
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain(old.Token), "never the token");
        }
    }

    /// <summary>The contract against the in-process store.</summary>
    [TestFixture]
    public class MemoryTokenStoreTests : TokenStoreContract
    {
        protected override ITokenStore OpenStore()
        {
            return new MemoryTokenStore();
        }

        protected override Task<(ITokenStore Store, Func<Task> TakeDown)> OpenStoreToTakeDown()
        {
            MemoryTokenStore store = new MemoryTokenStore();
            return Task.FromResult<(ITokenStore, Func<Task>)>((store, () =>
            {
                store.Dispose();
                return Task.CompletedTask;
            }));
        }
    }
}
