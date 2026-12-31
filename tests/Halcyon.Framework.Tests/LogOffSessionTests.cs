using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A log-off ends one session and writes only what it changes. It used to read the agent's row and write all of it back, so a login whose commit landed between the read and the write was overwritten
    /// (the resident came out offline with a dead session), and a log-off of an old session that arrived after a new login marked the new session offline. The write is now one conditional statement
    /// <c>WHERE UUID = ? AND sessionID = ?</c> (<see cref="UserProfileManager.EndAgentSession(UUID, UUID, int, AgentLogoffPlace)"/>): the session the region names (<c>session_id</c> of <c>logout_of_simulator</c>, which a
    /// 10.1 region sends) or, when there is none (a 10.0.x region), the session the log-off read.
    /// </summary>
    [TestFixture]
    public class LogOffSessionTests
    {
        private sealed class Accounts : UserProfileManager
        {
            public UserProfileData Stored;
            public Action AfterRead;                      // runs after a read returns its copy: a login commits in between
            public bool EndFails;                         // the statement throws
            public readonly List<UserAgentData> Written = new List<UserAgentData>();   // whole-row writes (CommitAgent): none are wanted
            public readonly List<(UUID Session, int LogoutTime, AgentLogoffPlace Place)> Ended = new List<(UUID, int, AgentLogoffPlace)>();   // conditional updates that matched
            public readonly List<(UserProfileFields Fields, int LastLogin)> ProfileWrites = new List<(UserProfileFields, int)>();
            public readonly List<(UUID Session, int LogoutTime, AgentLogoffPlace Place)> Attempts = new List<(UUID, int, AgentLogoffPlace)>();   // every conditional update, matched or not

            public Accounts() : base(null) { }

            private static UserAgentData Copy(UserAgentData row)
            {
                return row == null ? null : new UserAgentData { ProfileID = row.ProfileID, SessionID = row.SessionID, SecureSessionID = row.SecureSessionID, AgentOnline = row.AgentOnline, Handle = row.Handle, Region = row.Region, Position = row.Position, LookAt = row.LookAt };
            }

            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
            {
                if (Stored == null || Stored.ID != uuid)
                    return null;
                UserProfileData copy = new UserProfileData { ID = Stored.ID, FirstName = Stored.FirstName, SurName = Stored.SurName, LastLogin = Stored.LastLogin, CurrentAgent = Copy(Stored.CurrentAgent) };
                Action after = AfterRead;
                AfterRead = null;
                after?.Invoke();
                return copy;
            }

            public override bool EndAgentSession(UUID agent, UUID session, int logoutTime)
            {
                return EndAgentSession(agent, session, logoutTime, null);
            }

            public override bool EndAgentSession(UUID agent, UUID session, int logoutTime, AgentLogoffPlace place)
            {
                if (EndFails)
                    throw new InvalidOperationException("the statement failed");
                Attempts.Add((session, logoutTime, place));
                if (Stored == null || Stored.ID != agent || Stored.CurrentAgent == null || Stored.CurrentAgent.SessionID != session)
                    return false;
                Stored.CurrentAgent.AgentOnline = false;
                if (place != null)
                {
                    if (place.Region != UUID.Zero)
                        Stored.CurrentAgent.Region = place.Region;
                    Stored.CurrentAgent.Handle = place.Handle;
                    if (place.Position.HasValue)
                        Stored.CurrentAgent.Position = place.Position.Value;
                    if (place.LookAt.HasValue)
                        Stored.CurrentAgent.LookAt = place.LookAt.Value;
                }
                Ended.Add((session, logoutTime, place));
                return true;
            }

            public override bool UpdateUserProfile(UserProfileData profile, UserProfileFields fields)
            {
                ProfileWrites.Add((fields, profile.LastLogin));
                if (fields.HasFlag(UserProfileFields.LastLogin))
                    Stored.LastLogin = profile.LastLogin;
                return true;
            }

            public override bool CommitAgent(ref UserProfileData profile)
            {
                Written.Add(new UserAgentData { SessionID = profile.CurrentAgent.SessionID, AgentOnline = profile.CurrentAgent.AgentOnline });
                Stored.CurrentAgent = profile.CurrentAgent;   // AddUserAgent replaces the whole row
                return true;
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private static readonly UUID Here = UUID.Random();
        private const ulong HereHandle = 1099511628032000UL;
        private static readonly Vector3 Pos = new Vector3(12f, 34f, 56f);
        private static readonly Vector3 Look = new Vector3(0f, 1f, 0f);

        private Accounts m_accounts;
        private UUID m_agent, m_session;

        [SetUp]
        public void SetUp()
        {
            m_accounts = new Accounts();
            m_agent = UUID.Random();
            m_session = UUID.Random();
            m_accounts.Stored = new UserProfileData { ID = m_agent, FirstName = "T", SurName = "R", LastLogin = 100 };
            m_accounts.Stored.CurrentAgent = new UserAgentData { ProfileID = m_agent, SessionID = m_session, SecureSessionID = UUID.Random(), AgentOnline = true, Handle = 7, Region = UUID.Random() };
        }

        /// <summary>A login commits a new session of the account: what the user server's login does with the row.</summary>
        private void LoginCommits(UUID newSession)
        {
            m_accounts.Stored.CurrentAgent = new UserAgentData { ProfileID = m_agent, SessionID = newSession, SecureSessionID = UUID.Random(), AgentOnline = true, Handle = 9, Region = UUID.Random() };
        }

        [Test]
        public void ALoginThatCommitsBetweenTheReadAndTheWriteIsNotOverwritten()
        {
            UUID newSession = UUID.Random();
            m_accounts.AfterRead = () => LoginCommits(newSession);

            UserProfileManager.LogoffOutcome outcome = m_accounts.LogOffSession(m_agent, UUID.Zero, Here, HereHandle, Pos, Look);

            Assert.That(outcome, Is.EqualTo(UserProfileManager.LogoffOutcome.NotCurrent));
            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession), "the new login's row is still the row");
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True, "the resident is not marked offline with a dead session");
            Assert.That(m_accounts.Written, Is.Empty, "no whole row is written back");
            Assert.That(m_accounts.Attempts[0].Session, Is.EqualTo(m_session), "the condition names the session the log-off read");
            Assert.That(m_accounts.ProfileWrites, Is.Empty, "a log-off that matched no row writes nothing else either");
        }

        [Test]
        public void ALogOffOfAnOldSessionAfterANewLoginHasCommittedMarksNothingOffline()
        {
            UUID newSession = UUID.Random();
            LoginCommits(newSession);

            UserProfileManager.LogoffOutcome outcome = m_accounts.LogOffSession(m_agent, m_session, Here, HereHandle, Pos, Look);

            Assert.That(outcome, Is.EqualTo(UserProfileManager.LogoffOutcome.NotCurrent));
            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Stored.CurrentAgent.Handle, Is.EqualTo(9UL), "the new session's place is not the old session's");
            Assert.That(m_accounts.Attempts[0].Session, Is.EqualTo(m_session), "the condition names the session the region named, not the one the row has now");
            Assert.That(m_accounts.Written, Is.Empty);
            Assert.That(m_accounts.ProfileWrites, Is.Empty, "the account's last log-in is the new session's");
        }

        [Test]
        public void TheSessionTheRegionNamesIsTheOneThatEnds()
        {
            UserProfileManager.LogoffOutcome outcome = m_accounts.LogOffSession(m_agent, m_session, Here, HereHandle, Pos, Look);

            Assert.That(outcome, Is.EqualTo(UserProfileManager.LogoffOutcome.Ended));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.False);
            Assert.That(m_accounts.Ended, Has.Count.EqualTo(1));
            Assert.That(m_accounts.Ended[0].Session, Is.EqualTo(m_session));
            AgentLogoffPlace place = m_accounts.Ended[0].Place;
            Assert.That(place.Region, Is.EqualTo(Here));
            Assert.That(place.Handle, Is.EqualTo(HereHandle));
            Assert.That(place.Position, Is.EqualTo(Pos));
            Assert.That(place.LookAt, Is.EqualTo(Look));
            Assert.That(m_accounts.Ended[0].LogoutTime, Is.GreaterThan(0));
            Assert.That(m_accounts.Written, Is.Empty, "one conditional statement, not a whole row");
        }

        [Test]
        public void ARegionOfTheEarlierReleaseThatNamesNoSessionEndsTheSessionTheLogOffRead()
        {
            UserProfileManager.LogoffOutcome outcome = m_accounts.LogOffSession(m_agent, UUID.Zero, Here, HereHandle, Pos, Look);

            Assert.That(outcome, Is.EqualTo(UserProfileManager.LogoffOutcome.Ended));
            Assert.That(m_accounts.Ended[0].Session, Is.EqualTo(m_session));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.False);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void TheFiveArgumentLogOffOfAnEarlierRegionIsTheSameAsNamingNoSession()
        {
            m_accounts.LogOffUser(m_agent, Here, HereHandle, Pos, Look);

            Assert.That(m_accounts.Ended, Has.Count.EqualTo(1));
            Assert.That(m_accounts.Ended[0].Session, Is.EqualTo(m_session));
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void TheSixArgumentLogOffNamesTheSession()
        {
            UUID newSession = UUID.Random();
            LoginCommits(newSession);

            m_accounts.LogOffUser(m_agent, Here, HereHandle, Pos, Look, m_session);

            Assert.That(m_accounts.Ended, Is.Empty);
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
        }

        [Test]
        public void ALogOffWritesTheAccountsLastLogInOnlyWhenItEndedTheSession()
        {
            m_accounts.LogOffSession(m_agent, m_session, Here, HereHandle, Pos, Look);

            Assert.That(m_accounts.ProfileWrites, Has.Count.EqualTo(1));
            Assert.That(m_accounts.ProfileWrites[0].Fields, Is.EqualTo(UserProfileFields.LastLogin), "of the account's row a log-off changes only the last log-in time");
            Assert.That(m_accounts.ProfileWrites[0].LastLogin, Is.EqualTo(m_accounts.Ended[0].LogoutTime));
        }

        [Test]
        public void AZeroRegionIdKeepsTheStoredRegionAndTheOtherPartsAreWritten()
        {
            UUID stored = m_accounts.Stored.CurrentAgent.Region;

            m_accounts.LogOffSession(m_agent, m_session, UUID.Zero, HereHandle, Pos, Look);

            Assert.That(m_accounts.Ended[0].Place.Region, Is.EqualTo(UUID.Zero), "the place says 'keep the region'");
            Assert.That(m_accounts.Stored.CurrentAgent.Region, Is.EqualTo(stored));
            Assert.That(m_accounts.Stored.CurrentAgent.Handle, Is.EqualTo(HereHandle));
        }

        [Test]
        public void AnUnknownAccountWritesNothing()
        {
            Assert.That(m_accounts.LogOffSession(UUID.Random(), UUID.Random(), Here, HereHandle, Pos, Look), Is.EqualTo(UserProfileManager.LogoffOutcome.NoAgent));
            Assert.That(m_accounts.Attempts, Is.Empty);
        }

        [Test]
        public void AnAccountWithNoAgentRowWritesNothing()
        {
            m_accounts.Stored.CurrentAgent = null;

            Assert.That(m_accounts.LogOffSession(m_agent, UUID.Zero, Here, HereHandle, Pos, Look), Is.EqualTo(UserProfileManager.LogoffOutcome.NoAgent));
            Assert.That(m_accounts.Attempts, Is.Empty);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void AStatementThatCannotBeRunIsLoggedAndNeverThrownIntoTheCaller()
        {
            m_accounts.EndFails = true;

            UserProfileManager.LogoffOutcome outcome = UserProfileManager.LogoffOutcome.Ended;
            Assert.DoesNotThrow(() => outcome = m_accounts.LogOffSession(m_agent, UUID.Zero, Here, HereHandle, Pos, Look));

            Assert.That(m_accounts.ProfileWrites, Is.Empty);
            Assert.That(m_accounts.Written, Is.Empty);
            Assert.That(outcome, Is.EqualTo(UserProfileManager.LogoffOutcome.Failed));
        }

        // ---- the login's own mark of the session it finds online ----

        private sealed class Service : LoginService
        {
            public Service(Accounts users) : base(users, null, "welcome", null, null) { }
            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(LibreMetaverse.UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
            public void Mark(UserProfileData profile) { EndFormerSession(profile); }
        }

        [Test]
        public void ALoginsMarkOfTheFormerSessionMatchesThatSessionAndWritesNoWholeRow()
        {
            UserProfileData read = m_accounts.GetUserProfile(m_agent, true);

            new Service(m_accounts).Mark(read);

            Assert.That(m_accounts.Ended, Has.Count.EqualTo(1));
            Assert.That(m_accounts.Ended[0].Session, Is.EqualTo(m_session));
            Assert.That(m_accounts.Ended[0].Place, Is.Null, "the mark writes the offline flag and the logout time only");
            Assert.That(m_accounts.Written, Is.Empty);
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.False);
        }

        [Test]
        public void ALoginsMarkDoesNotOverwriteAnotherLoginThatCommittedAfterItRead()
        {
            UserProfileData read = m_accounts.GetUserProfile(m_agent, true);
            UUID newSession = UUID.Random();
            LoginCommits(newSession);   // a second login committed its session while this one was between its read and its mark

            new Service(m_accounts).Mark(read);

            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ALoginsMarkThatCannotBeWrittenDoesNotStopTheLogin()
        {
            UserProfileData read = m_accounts.GetUserProfile(m_agent, true);
            m_accounts.EndFails = true;

            Assert.DoesNotThrow(() => new Service(m_accounts).Mark(read));
        }
    }
}
