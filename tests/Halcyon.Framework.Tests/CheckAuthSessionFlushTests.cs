using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Handoff brief 64 follow-up, item 6: the user server's <c>check_auth_session</c> flushed the avatar's cached profile and checked a second time on every mismatch, so a stream of invented
    /// sessions naming a real avatar id was a profile reload each (the flush makes the second check read the database). The flush is now taken <b>once per avatar per few seconds</b>; a mismatch
    /// inside the window is refused on the first check, with the same answer, and the table of avatars that were flushed is bounded.
    /// </summary>
    [TestFixture]
    public class CheckAuthSessionFlushTests
    {
        private sealed class Users : UserProfileManager
        {
            public int Verifies;
            public UUID RealSession = UUID.Random();

            public Users() : base(null) { }

            public override bool VerifySession(UUID userID, UUID sessionID)
            {
                Verifies++;
                return sessionID == RealSession;
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private sealed class Service : LoginService
        {
            public Service(Users users) : base(users, null, "welcome", null, null) { }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(LibreMetaverse.UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
        }

        private static string Check(Service service, UUID avatar, UUID session)
        {
            XmlRpcRequest request = new XmlRpcRequest("check_auth_session", new ArrayList { new Hashtable { { "avatar_uuid", avatar.ToString() }, { "session_id", session.ToString() } } });
            XmlRpcResponse answer = service.XmlRPCCheckAuthSession(request, new IPEndPoint(IPAddress.Loopback, 1));
            return answer.IsFault ? "fault" : ((Hashtable)answer.Value).ContainsKey("auth_session") ? (string)((Hashtable)answer.Value)["auth_session"] : "other";
        }

        private Users _users;
        private Service _service;
        private ManualTime _time;

        private sealed class ManualTime : TimeProvider
        {
            private long _ticks;
            public override long TimestampFrequency { get { return TimeSpan.TicksPerSecond; } }
            public override long GetTimestamp() { return _ticks; }
            public void Advance(TimeSpan by) { _ticks += by.Ticks; }
        }

        [SetUp]
        public void SetUp()
        {
            _users = new Users();
            _service = new Service(_users);
            _time = new ManualTime();
            _service.SessionFlushLimiter = new SessionFlushLimiter(_time);
        }

        [Test]
        public void TheRightSessionIsConfirmedWithOneCheck()
        {
            Assert.That(Check(_service, UUID.Random(), _users.RealSession), Is.EqualTo("TRUE"));
            Assert.That(_users.Verifies, Is.EqualTo(1));
        }

        [Test]
        public void TheFirstWrongSessionFlushesAndChecksAgain()
        {
            Check(_service, UUID.Random(), UUID.Random());

            Assert.That(_users.Verifies, Is.EqualTo(2), "check, flush, check: a session made on another copy is still found");
        }

        [Test]
        public void AFlushedAvatarIsNotFlushedAgainInsideTheWindowAndTheRefusalIsTheSame()
        {
            UUID avatar = UUID.Random();
            string first = Check(_service, avatar, UUID.Random());
            _users.Verifies = 0;

            string again = null;
            for (int i = 0; i < 20; i++)
                again = Check(_service, avatar, UUID.Random());

            Assert.That(_users.Verifies, Is.EqualTo(20), "one check each, no reload");
            Assert.That(again, Is.EqualTo(first), "the answer is the same refusal");
        }

        [Test]
        public void TheRightSessionIsStillConfirmedInsideTheWindow()
        {
            UUID avatar = UUID.Random();
            Check(_service, avatar, UUID.Random());

            Assert.That(Check(_service, avatar, _users.RealSession), Is.EqualTo("TRUE"));
        }

        [Test]
        public void AnotherAvatarIsFlushedInsideTheWindow()
        {
            Check(_service, UUID.Random(), UUID.Random());
            _users.Verifies = 0;

            Check(_service, UUID.Random(), UUID.Random());

            Assert.That(_users.Verifies, Is.EqualTo(2));
        }

        [Test]
        public void AnAvatarIsFlushedAgainWhenTheWindowHasPassed()
        {
            UUID avatar = UUID.Random();
            Check(_service, avatar, UUID.Random());
            _time.Advance(TimeSpan.FromSeconds(SessionFlushLimiter.WindowSeconds + 1));
            _users.Verifies = 0;

            Check(_service, avatar, UUID.Random());

            Assert.That(_users.Verifies, Is.EqualTo(2));
        }

        [Test]
        public void TheTableOfFlushedAvatarsIsBounded()
        {
            for (int i = 0; i < SessionFlushLimiter.MaxAvatars * 3; i++)
                Check(_service, UUID.Random(), UUID.Random());

            Assert.That(_service.SessionFlushLimiter.Count, Is.LessThanOrEqualTo(SessionFlushLimiter.MaxAvatars));
        }

        [Test]
        public void AFullTableRefusesTheFlushRatherThanGrowing()
        {
            // Every entry is inside its window and the table is full: a new avatar gets no flush (one check) and nothing is added.
            for (int i = 0; i < SessionFlushLimiter.MaxAvatars; i++)
                Check(_service, UUID.Random(), UUID.Random());
            _users.Verifies = 0;

            string answer = Check(_service, UUID.Random(), UUID.Random());

            Assert.That(_users.Verifies, Is.EqualTo(1));
            Assert.That(_service.SessionFlushLimiter.Count, Is.EqualTo(SessionFlushLimiter.MaxAvatars));
            Assert.That(answer, Is.Not.EqualTo("TRUE"));
        }
    }
}
