using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>EstateAccess</c>, <c>EstateChangeInfo</c> and <c>DispatchRegionInfo</c> as the viewer's estate tools use them (handoff brief 20 session C item 6, <c>docs/estate-capabilities.md</c>; Firestorm
    /// <c>llfloaterregioninfo.cpp</c>: <c>LLPanelEstateAccess::requestEstateGetAccessCoro</c> and <c>LLPanelRegionGeneralInfo::sendUpdate</c>; <c>llestateinfomodel.cpp</c>:
    /// <c>LLEstateInfoModel::commitEstateInfoCapsCoro</c>). They run on the same logic as the estate messages, so both ways agree, and with the same permission test.
    /// </summary>
    [TestFixture]
    public class EstateCapsTests
    {
        private const uint Bit9 = 1u << 9;

        private sealed class NoEstateStore : IEstateDataStore
        {
            public void Initialize(string connectstring) { }
            public EstateSettings LoadEstateSettings(UUID regionID, string regionName, UUID masterAvatarID, bool writable) { return null; }
            public EstateSettings LoadEstateSettings(UUID regionID) { return null; }
            public void StoreEstateSettings(EstateSettings es, uint listsToSave) { }
            public List<UUID> GetEstateRegions(uint estateID) { return new List<UUID>(); }
            public Telehub FindTelehub(UUID regionID) { return null; }
            public void AddTelehub(Telehub telehub) { }
            public void RemoveTelehub(UUID regionID) { }
        }

        private sealed class Rig : IDisposable
        {
            public Scene Scene;
            public EstateManagementModule Estate;
            public ExtEnvironmentModule Environment;
            public readonly UUID Manager = UUID.Random();
            public readonly UUID Stranger = UUID.Random();
            public readonly AgentRateLimiter Reads = new AgentRateLimiter();
            public readonly AgentRateLimiter Changes = new AgentRateLimiter();

            public Rig(int port)
            {
                Scene = SceneHelper.CreateFullScene((ushort)port, 1000, 1000);
                typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(Scene.StorageManager, new NoEstateStore());
                Estate = new EstateManagementModule();
                Estate.Initialize(Scene, new global::Halcyon.Configuration.ConfigSource());
                Environment = new ExtEnvironmentModule();
                Environment.Initialize(new global::Halcyon.Configuration.ConfigSource());
                Environment.AddRegion(Scene);

                // The permissions module is not in the test scene: the estate rule is what the real one answers for a manager and for everybody else.
                UUID manager = Manager;
                Scene.Permissions.OnIssueEstateCommand += (user, scene, ownerCommand) => user == manager;
            }

            public EstateCapsModule.EstateCaps Caps(UUID agent) { return new EstateCapsModule.EstateCaps(Scene, Estate, agent, Reads, Changes); }

            public void Dispose() { SceneHelper.TearDownScene(Scene); }
        }

        private static OSDMap Map(params (string Key, OSD Value)[] pairs)
        {
            OSDMap map = new OSDMap();
            foreach ((string key, OSD value) in pairs)
                map[key] = value;
            return map;
        }

        private Rig m_rig;

        [SetUp]
        public void SetUp() { m_rig = new Rig(9271); }

        [TearDown]
        public void TearDown() { m_rig.Dispose(); }

        // ---- EstateAccess

        [Test]
        public void TheAccessListsAreRefusedToAnAgentWhoMayNotIssueEstateCommands()
        {
            EstateCapsModule.EstateCaps.Reply reply = m_rig.Caps(m_rig.Stranger).Access();

            Assert.That(reply.Status, Is.EqualTo(403), "the same test the estate message getinfo uses");
            Assert.That(reply.Body.ToString(), Does.Not.Contain("AllowedAgents"));
        }

        [Test]
        public void TheAccessListsCarryTheFieldsTheViewerReads()
        {
            UUID allowed = UUID.Random(), group = UUID.Random(), banned = UUID.Random(), managerToo = UUID.Random();
            m_rig.Scene.RegionInfo.EstateSettings.AddAccess(allowed);
            m_rig.Scene.RegionInfo.EstateSettings.AddGroup(group);
            m_rig.Scene.RegionInfo.EstateSettings.AddEstateManager(managerToo);
            m_rig.Scene.RegionInfo.EstateSettings.AddBan(new EstateBan { BannedUserID = banned, EstateID = m_rig.Scene.RegionInfo.EstateSettings.EstateID });

            EstateCapsModule.EstateCaps.Reply reply = m_rig.Caps(m_rig.Manager).Access();

            Assert.That(reply.Status, Is.EqualTo(200));
            OSDMap body = (OSDMap)reply.Body;
            // LLPanelEstateAccess::requestEstateGetAccessCoro: the four lists, by these names, and in each row the key it reads.
            Assert.That(((OSDArray)body["AllowedAgents"]).Select(r => ((OSDMap)r)["id"].AsUUID()), Is.EqualTo(new[] { allowed }));
            Assert.That(((OSDArray)body["AllowedGroups"]).Select(r => ((OSDMap)r)["id"].AsUUID()), Is.EqualTo(new[] { group }));
            Assert.That(((OSDArray)body["Managers"]).Select(r => ((OSDMap)r)["agent_id"].AsUUID()), Is.EqualTo(new[] { managerToo }));

            OSDMap ban = (OSDMap)((OSDArray)body["BannedAgents"]).Single();
            Assert.That(ban["id"].AsUUID(), Is.EqualTo(banned));
            Assert.That(ban["banning_id"].AsUUID(), Is.EqualTo(UUID.Zero), "Halcyon does not record who banned: the viewer shows n/a");
            Assert.That(ban["ban_date"].AsString(), Is.EqualTo("0000-00-00 00:00:00"), "the date the viewer reads as 'not known' (it shows n/a)");
            Assert.That(ban["last_login_date"].AsString(), Is.EqualTo(""), "not known to the region: left empty, not made up");
        }

        [Test]
        public void AListLargerThanTheBoundIsCutAndTheRestIsNotSent()
        {
            for (int i = 0; i < EstateCapsModule.EstateCaps.MaxListEntries + 50; i++)
                m_rig.Scene.RegionInfo.EstateSettings.AddAccess(UUID.Random());

            OSDMap body = (OSDMap)m_rig.Caps(m_rig.Manager).Access().Body;

            Assert.That(((OSDArray)body["AllowedAgents"]).Count, Is.LessThanOrEqualTo(EstateCapsModule.EstateCaps.MaxListEntries));
            Assert.That(((OSDArray)body["AllowedAgents"]).Count, Is.GreaterThan(5000), "the bound was 5000 and is now 20000 or what fits in the size bound, whichever is less");
        }

        [Test]
        public void TheAnswerIsKeptUnderTheSizeBoundWhateverTheListsHold()
        {
            EstateSettings estate = m_rig.Scene.RegionInfo.EstateSettings;
            for (int i = 0; i < 20050; i++)
            {
                estate.AddAccess(UUID.Random());
                estate.AddGroup(UUID.Random());
                estate.AddBan(new EstateBan { BannedUserID = UUID.Random(), EstateID = estate.EstateID });
            }

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Info))
            {
                OSD body = m_rig.Caps(m_rig.Manager).Access().Body;
                int size = System.Text.Encoding.UTF8.GetByteCount(OSDParser.SerializeLLSDXmlString(body));

                Assert.That(size, Is.LessThan(EstateCapsModule.EstateCaps.MaxAnswerBytes), "the answer, as the viewer receives it");
                Assert.That(size, Is.GreaterThan(EstateCapsModule.EstateCaps.MaxAnswerBytes / 2), "and not cut far short of the bound");
                foreach (string list in new[] { "AllowedAgents", "AllowedGroups", "BannedAgents" })
                    Assert.That(((OSDArray)((OSDMap)body)[list]).Count, Is.LessThanOrEqualTo(EstateCapsModule.EstateCaps.MaxListEntries));

                string[] cut = log.Messages.Where(m => m.Contains("EstateAccess") && m.Contains("cut")).ToArray();
                Assert.That(cut, Has.Length.EqualTo(1), "one Info line for the request that was cut");
                Assert.That(cut[0], Does.Contain("20050"), "with the counts");
                Assert.That(cut[0], Does.Not.Match("[0-9a-f]{8}-[0-9a-f]{4}-"), "and no id or name");
            }
        }

        [Test]
        public void ARequestThatIsNotCutWritesNoLine()
        {
            m_rig.Scene.RegionInfo.EstateSettings.AddAccess(UUID.Random());

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Info))
            {
                m_rig.Caps(m_rig.Manager).Access();

                Assert.That(log.Messages.Where(m => m.Contains("EstateAccess")), Is.Empty);
            }
        }

        [Test]
        public void ANullAndAZeroIdBanEntryAreSkippedAsTheMessageSkipsThem()
        {
            UUID real = UUID.Random();
            m_rig.Scene.RegionInfo.EstateSettings.EstateBans = new[] { null, new EstateBan { BannedUserID = UUID.Zero }, new EstateBan { BannedUserID = real } };

            OSDArray banned = (OSDArray)((OSDMap)m_rig.Caps(m_rig.Manager).Access().Body)["BannedAgents"];

            Assert.That(banned.Select(b => ((OSDMap)b)["id"].AsUUID()), Is.EqualTo(new[] { real }));
        }

        [Test]
        public void ReadsAreRateLimitedPerAgent()
        {
            EstateCapsModule.EstateCaps caps = m_rig.Caps(m_rig.Manager);
            for (int i = 0; i < EstateCapsModule.EstateCaps.ReadsPerMinute; i++)
                Assert.That(caps.Access().Status, Is.EqualTo(200));

            Assert.That(caps.Access().Status, Is.EqualTo(429));
            Assert.That(m_rig.Caps(UUID.Random()).Access().Status, Is.EqualTo(403), "another agent has a window of its own (and is refused for another reason)");
        }

        // ---- EstateChangeInfo

        private static OSDMap ChangeBody(bool sunFixed = false, double sunHour = 0, bool visible = true, bool voice = false, bool directTeleport = false, bool denyAnonymous = false,
                                         bool denyAgeUnverified = false, bool environment = true)
        {
            // What LLEstateInfoModel::commitEstateInfoCapsCoro sends.
            return Map(
                ("estate_name", OSD.FromString("Estate")),
                ("sun_hour", OSD.FromReal(sunHour)),
                ("is_sun_fixed", OSD.FromBoolean(sunFixed)),
                ("is_externally_visible", OSD.FromBoolean(visible)),
                ("allow_direct_teleport", OSD.FromBoolean(directTeleport)),
                ("deny_anonymous", OSD.FromBoolean(denyAnonymous)),
                ("deny_age_unverified", OSD.FromBoolean(denyAgeUnverified)),
                ("block_bots", OSD.FromBoolean(false)),
                ("allow_voice_chat", OSD.FromBoolean(voice)),
                ("override_public_access", OSD.FromBoolean(false)),
                ("override_environment", OSD.FromBoolean(environment)),
                ("invoice", OSD.FromUUID(UUID.Random())));
        }

        [Test]
        public void AnAgentWhoMayNotIssueEstateCommandsChangesNothing()
        {
            uint before = m_rig.Estate.GetEstateFlags();

            EstateCapsModule.EstateCaps.Reply reply = m_rig.Caps(m_rig.Stranger).ChangeInfo(ChangeBody(sunFixed: true, voice: true, denyAnonymous: true));

            Assert.That(reply.Status, Is.EqualTo(403));
            Assert.That(m_rig.Estate.GetEstateFlags(), Is.EqualTo(before));
        }

        [Test]
        public void TheEstateSettingsTheViewerSendsAreStored()
        {
            EstateCapsModule.EstateCaps.Reply reply = m_rig.Caps(m_rig.Manager).ChangeInfo(ChangeBody(sunFixed: true, sunHour: 9.5, visible: false, voice: true, directTeleport: true, denyAnonymous: true, denyAgeUnverified: true, environment: false));

            Assert.That(reply.Status, Is.EqualTo(200));
            EstateSettings estate = m_rig.Scene.RegionInfo.EstateSettings;
            Assert.That(estate.FixedSun, Is.True);
            Assert.That(estate.PublicAccess, Is.False, "is_externally_visible");
            Assert.That(estate.AllowVoice, Is.True);
            Assert.That(estate.AllowDirectTeleport, Is.True);
            Assert.That(estate.DenyAnonymous, Is.True);
            Assert.That(estate.DenyMinors, Is.True, "deny_age_unverified");
            Assert.That(estate.UseGlobalTime, Is.False);
            Assert.That(estate.SunPosition, Is.EqualTo(9.5 - 6.0).Within(0.01), "the viewer's sun hour is the position plus six, as the message carries it");
            Assert.That(m_rig.Environment.AllowParcelEnvironment, Is.False, "override_environment is the estate tools' Allow parcel environment (region flag bit 9)");
        }

        [Test]
        public void ASunHourOfZeroIsTheGlobalTime()
        {
            m_rig.Caps(m_rig.Manager).ChangeInfo(ChangeBody(sunHour: 9.5));
            Assert.That(m_rig.Scene.RegionInfo.EstateSettings.UseGlobalTime, Is.False);

            m_rig.Caps(m_rig.Manager).ChangeInfo(ChangeBody(sunHour: 0));
            Assert.That(m_rig.Scene.RegionInfo.EstateSettings.UseGlobalTime, Is.True, "the message's 0 means 'use the global time'");
        }

        [Test]
        public void TheCapabilityAndTheEstateMessageAgree()
        {
            using (Rig other = new Rig(9272))
            {
                // The same settings, one through the capability and one as the old message's flags word and sun.
                m_rig.Caps(m_rig.Manager).ChangeInfo(ChangeBody(sunFixed: true, sunHour: 12, visible: true, voice: true, directTeleport: false, denyAnonymous: true, denyAgeUnverified: false, environment: true));

                uint flags = 0x10 | 0x8000 | 0x10000000 | 0x800000 | Bit9;
                other.Estate.handleEstateChangeInfo(null, UUID.Random(), other.Manager, flags, (uint)(12 * 1024));

                Assert.That(m_rig.Estate.GetEstateFlags(), Is.EqualTo(other.Estate.GetEstateFlags()));
                Assert.That(m_rig.Estate.GetEstateSunParameter(), Is.EqualTo(other.Estate.GetEstateSunParameter()));
                Assert.That(m_rig.Estate.GetRegionFlags(), Is.EqualTo(other.Estate.GetRegionFlags()));
            }
        }

        [Test]
        public void AFieldLeftOutKeepsTheSettingAndTheOnesTheCapabilityDoesNotCarryAreNotTouched()
        {
            m_rig.Scene.RegionInfo.EstateSettings.DenyIdentified = true;
            m_rig.Scene.RegionInfo.EstateSettings.AllowVoice = true;

            EstateCapsModule.EstateCaps.Reply reply = m_rig.Caps(m_rig.Manager).ChangeInfo(Map(("is_sun_fixed", OSD.FromBoolean(true))));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(m_rig.Scene.RegionInfo.EstateSettings.FixedSun, Is.True);
            Assert.That(m_rig.Scene.RegionInfo.EstateSettings.AllowVoice, Is.True, "not in the request: kept");
            Assert.That(m_rig.Scene.RegionInfo.EstateSettings.DenyIdentified, Is.True, "the capability has no such field: kept");
        }

        [Test]
        public void ARequestThatIsNotAMapOrHasTheWrongTypesIsRefusedAndChangesNothing()
        {
            uint before = m_rig.Estate.GetEstateFlags();
            EstateCapsModule.EstateCaps caps = m_rig.Caps(m_rig.Manager);

            Assert.That(caps.ChangeInfo(new OSDArray()).Status, Is.EqualTo(400));
            Assert.That(caps.ChangeInfo(null).Status, Is.EqualTo(400));
            Assert.That(caps.ChangeInfo(Map(("is_sun_fixed", new OSDMap()))).Status, Is.EqualTo(400));
            Assert.That(caps.ChangeInfo(Map(("allow_voice_chat", OSD.FromBoolean(true)), ("sun_hour", OSD.FromString("noon")))).Status, Is.EqualTo(400));
            Assert.That(caps.ChangeInfo(Map(("sun_hour", OSD.FromReal(double.NaN)))).Status, Is.EqualTo(400));
            Assert.That(caps.ChangeInfo(Map(("sun_hour", OSD.FromReal(-3)))).Status, Is.EqualTo(400));
            Assert.That(caps.ChangeInfo(Map(("sun_hour", OSD.FromReal(1e12)))).Status, Is.EqualTo(400));

            Assert.That(m_rig.Estate.GetEstateFlags(), Is.EqualTo(before), "a refused request is applied in part by nothing");
        }

        // The viewer's own encoding of the estate's sun (LLEstateInfoModel::getSunHour, sendEstateInfo): 0 is "use the global time" (a viewer that does not fix the sun sends it, and Firestorm never fixes it);
        // otherwise the hour is the sun's position plus six, so 6 to 30, which is what the server sent it (GetEstateSunParameter).
        [TestCase(0.0, 200)]
        [TestCase(6.0, 200)]
        [TestCase(9.5, 200)]
        [TestCase(30.0, 200)]
        [TestCase(0.5, 400)]
        [TestCase(3.0, 400)]
        [TestCase(5.99, 400)]
        [TestCase(30.01, 400)]
        [TestCase(-0.5, 400)]
        public void OnlyTheSunHourTheViewerEncodesIsAcceptedZeroOrSixToThirty(double hour, int status)
        {
            m_rig.Scene.RegionInfo.EstateSettings.AllowVoice = false;

            EstateCapsModule.EstateCaps.Reply reply = m_rig.Caps(m_rig.Manager).ChangeInfo(Map(("sun_hour", OSD.FromReal(hour)), ("allow_voice_chat", OSD.FromBoolean(true))));

            Assert.That(reply.Status, Is.EqualTo(status));
            if (status != 200)
            {
                Assert.That(m_rig.Scene.RegionInfo.EstateSettings.AllowVoice, Is.False, "a refused request applies nothing");
                Assert.That(m_rig.Scene.RegionInfo.EstateSettings.SunPosition, Is.InRange(0.0, 24.0));
            }
        }

        [Test]
        public void TheSunPositionOfAnAcceptedHourIsTheHourMinusSixAndNeverOutsideTheDay()
        {
            m_rig.Caps(m_rig.Manager).ChangeInfo(Map(("sun_hour", OSD.FromReal(6.0))));
            Assert.That(m_rig.Scene.RegionInfo.EstateSettings.SunPosition, Is.EqualTo(0.0).Within(0.001));
            Assert.That(m_rig.Scene.RegionInfo.EstateSettings.UseGlobalTime, Is.False);

            m_rig.Caps(m_rig.Manager).ChangeInfo(Map(("sun_hour", OSD.FromReal(30.0))));
            Assert.That(m_rig.Scene.RegionInfo.EstateSettings.SunPosition, Is.EqualTo(24.0).Within(0.001));
        }

        [TestCase(1u)]
        [TestCase(1000u)]
        [TestCase(0x17FFu)]
        [TestCase(0x7801u)]
        [TestCase(uint.MaxValue)]
        public void TheMessageKeepsTheSunAsItWasForAParameterTheViewerCouldNotHaveSentWhereItUsedToUnderflowToMillionsOfHours(uint parameter)
        {
            m_rig.Estate.ChangeEstateInfo(null, UUID.Random(), 0, 12 * 1024);   // a sun of 6 hours
            EstateSettings estate = m_rig.Scene.RegionInfo.EstateSettings;
            double before = estate.SunPosition;
            Assert.That(before, Is.EqualTo(6.0).Within(0.001));

            m_rig.Estate.ChangeEstateInfo(null, UUID.Random(), 0x10000000, parameter);

            Assert.That(estate.SunPosition, Is.EqualTo(before).Within(0.001), "ignored: kept");
            Assert.That(estate.UseGlobalTime, Is.False, "and not turned into the global time either");
            Assert.That(estate.AllowVoice, Is.True, "the flags of the same message are still applied");
            Assert.That(m_rig.Estate.GetEstateSunParameter(), Is.EqualTo(12u * 1024));
        }

        [Test]
        public void TheMessageStillTakesTheEdgesOfTheRangeAndZeroForTheGlobalTime()
        {
            EstateSettings estate = m_rig.Scene.RegionInfo.EstateSettings;

            m_rig.Estate.ChangeEstateInfo(null, UUID.Random(), 0, 0x1800);
            Assert.That(estate.SunPosition, Is.EqualTo(0.0).Within(0.001));
            Assert.That(estate.UseGlobalTime, Is.False);

            m_rig.Estate.ChangeEstateInfo(null, UUID.Random(), 0, 0x7800);
            Assert.That(estate.SunPosition, Is.EqualTo(24.0).Within(0.001));

            m_rig.Estate.ChangeEstateInfo(null, UUID.Random(), 0, 0);
            Assert.That(estate.UseGlobalTime, Is.True);
        }

        // ---- "Allow parcel environment" that could not be switched

        private sealed class EnvironmentThatCannotBeSwitched : IExtEnvironment
        {
            public int Calls;
            public bool Allowed;
            public int ParcelEnvironmentVersion(UUID parcelId) { return -1; }
            public bool AllowParcelEnvironment { get { return Allowed; } }
            public bool SetAllowParcelEnvironment(bool allow) { Calls++; return false; }   // no EEP state, or the store refused
            public EnvironmentReadStatus ReadEnvironment(Vector3 position, IReadOnlyList<int> rules, double epochSeconds, out List<object> values, out int badRule) { values = new List<object>(); badRule = 0; return EnvironmentReadStatus.NoParcel; }
            public int SetEnvironment(UUID ownerId, UUID scriptId, Vector3 position, IReadOnlyList<object> rules, System.Func<string, UUID?> resolveTexture, out string reason) { reason = null; return -3; }
            public string ExportRegionEnvironment() { return null; }
            public bool ImportRegionEnvironment(string llsdXml) { return false; }
            public bool ImportParcelEnvironment(UUID parcelId, int parcelLocalId, string llsdXml) { return false; }
            public bool ImportScriptOverrides(UUID parcelId, int parcelLocalId, IReadOnlyList<object> rules) { return false; }
            public int ReplaceEnvironment(UUID ownerId, UUID scriptId, Vector3 position, string environment, int trackNo, int dayLength, int dayOffset, System.Func<string, UUID?> findInObject, out string reason, out bool say) { reason = null; say = false; return -3; }
        }

        private EnvironmentThatCannotBeSwitched Unswitchable(bool allowed)
        {
            m_rig.Scene.UnregisterModuleInterface<IExtEnvironment>(m_rig.Environment);
            EnvironmentThatCannotBeSwitched environment = new EnvironmentThatCannotBeSwitched { Allowed = allowed };
            m_rig.Scene.RegisterModuleInterface<IExtEnvironment>(environment);
            return environment;
        }

        [Test]
        public void AParcelEnvironmentSwitchThatCannotBeMadeIsAnErrorAndNothingOfTheRequestIsApplied()
        {
            EnvironmentThatCannotBeSwitched environment = Unswitchable(allowed: false);
            m_rig.Scene.RegionInfo.EstateSettings.AllowVoice = false;
            uint before = m_rig.Estate.GetEstateFlags();

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                EstateCapsModule.EstateCaps.Reply reply = m_rig.Caps(m_rig.Manager).ChangeInfo(Map(("override_environment", OSD.FromBoolean(true)), ("allow_voice_chat", OSD.FromBoolean(true)), ("sun_hour", OSD.FromReal(9.5))));

                Assert.That(reply.Status, Is.EqualTo(500), "not success:true");
                Assert.That(reply.Body.ToString(), Does.Not.Contain("success"));
                Assert.That(environment.Calls, Is.EqualTo(1));
                Assert.That(m_rig.Scene.RegionInfo.EstateSettings.AllowVoice, Is.False, "the environment is switched first: nothing else was applied");
                Assert.That(m_rig.Estate.GetEstateFlags(), Is.EqualTo(before));
                Assert.That(log.Messages.Count(m => m.Contains("environment")), Is.EqualTo(1), "one warning, with no name or id in it");
            }
        }

        [Test]
        public void ARequestThatLeavesTheParcelEnvironmentAsItIsDoesNotNeedTheSwitchAndSucceeds()
        {
            EnvironmentThatCannotBeSwitched environment = Unswitchable(allowed: false);

            Assert.That(m_rig.Caps(m_rig.Manager).ChangeInfo(Map(("override_environment", OSD.FromBoolean(false)), ("allow_voice_chat", OSD.FromBoolean(true)))).Status, Is.EqualTo(200));
            Assert.That(m_rig.Caps(m_rig.Manager).ChangeInfo(Map(("allow_voice_chat", OSD.FromBoolean(false)))).Status, Is.EqualTo(200), "left out: kept");
            Assert.That(environment.Calls, Is.EqualTo(0), "the switch is not asked for what is already so");
        }

        [Test]
        public void TheMessageCannotAnswerAnErrorSoItAppliesTheRestAndWarnsOnce()
        {
            Unswitchable(allowed: false);
            m_rig.Scene.RegionInfo.EstateSettings.AllowVoice = false;

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                m_rig.Estate.ChangeEstateInfo(null, UUID.Random(), Bit9 | 0x10000000, 0);

                Assert.That(m_rig.Scene.RegionInfo.EstateSettings.AllowVoice, Is.True, "the message has no way to say no: the other flags are applied");
                Assert.That(m_rig.Estate.GetEstateFlags() & Bit9, Is.EqualTo(0u), "and the flags the estate tools are sent say what is so: the environment switch is not set");
                Assert.That(log.Messages.Count(m => m.Contains("environment")), Is.EqualTo(1));
            }
        }

        [Test]
        public void TheEstateNameIsNotChangedAsTheMessageDoesNotChangeIt()
        {
            string before = m_rig.Scene.RegionInfo.EstateSettings.EstateName;

            m_rig.Caps(m_rig.Manager).ChangeInfo(Map(("estate_name", OSD.FromString("A new name")), ("is_sun_fixed", OSD.FromBoolean(false))));

            Assert.That(m_rig.Scene.RegionInfo.EstateSettings.EstateName, Is.EqualTo(before));
        }

        [Test]
        public void ChangesAreRateLimitedPerAgent()
        {
            EstateCapsModule.EstateCaps caps = m_rig.Caps(m_rig.Manager);
            for (int i = 0; i < EstateCapsModule.EstateCaps.ChangesPerMinute; i++)
                Assert.That(caps.ChangeInfo(ChangeBody()).Status, Is.EqualTo(200));

            Assert.That(caps.ChangeInfo(ChangeBody()).Status, Is.EqualTo(429));
            Assert.That(caps.RegionInfo(Map(("agent_limit", OSD.FromInteger(20)))).Status, Is.EqualTo(429), "the two changing capabilities share the agent's budget");
        }

        // ---- DispatchRegionInfo

        private static OSDMap RegionBody(int simAccess = 21, int agentLimit = 30, double bonus = 1.5)
        {
            // What LLPanelRegionGeneralInfo::sendUpdate sends (the access combo's value is a string in the viewer's XUI).
            return Map(
                ("block_terraform", OSD.FromBoolean(true)),
                ("block_fly", OSD.FromBoolean(true)),
                ("block_fly_over", OSD.FromBoolean(false)),
                ("allow_damage", OSD.FromBoolean(true)),
                ("allow_land_resell", OSD.FromBoolean(false)),
                ("agent_limit", OSD.FromReal(agentLimit)),
                ("prim_bonus", OSD.FromReal(bonus)),
                ("sim_access", OSD.FromString(simAccess.ToString())),
                ("restrict_pushobject", OSD.FromBoolean(true)),
                ("allow_parcel_changes", OSD.FromBoolean(false)),
                ("block_parcel_search", OSD.FromBoolean(true)));
        }

        [Test]
        public void AnAgentWhoMayNotIssueEstateCommandsChangesNoRegionSetting()
        {
            int limit = m_rig.Scene.RegionInfo.RegionSettings.AgentLimit;

            Assert.That(m_rig.Caps(m_rig.Stranger).RegionInfo(RegionBody()).Status, Is.EqualTo(403));
            Assert.That(m_rig.Scene.RegionInfo.RegionSettings.AgentLimit, Is.EqualTo(limit));
        }

        [Test]
        public void TheRegionTabsSettingsAreStored()
        {
            EstateCapsModule.EstateCaps.Reply reply = m_rig.Caps(m_rig.Manager).RegionInfo(RegionBody());

            Assert.That(reply.Status, Is.EqualTo(200));
            RegionSettings settings = m_rig.Scene.RegionInfo.RegionSettings;
            Assert.That(settings.BlockTerraform, Is.True);
            Assert.That(settings.BlockFly, Is.True);
            Assert.That(settings.AllowDamage, Is.True);
            Assert.That(settings.AllowLandResell, Is.False, "allow_land_resell false: the region blocks reselling");
            Assert.That(settings.AgentLimit, Is.EqualTo(30));
            Assert.That(settings.ObjectBonus, Is.EqualTo(1.5).Within(0.001));
            Assert.That(settings.Maturity, Is.EqualTo(1), "sim_access 21 is Mature");
            Assert.That(settings.RestrictPushing, Is.True);
            Assert.That(settings.AllowLandJoinDivide, Is.False);
            Assert.That(settings.BlockShowInSearch, Is.True, "block_parcel_search: the field the old message does not carry");
        }

        [Test]
        public void TheSearchSwitchIsSavedToTheDatabaseAtOnceBecauseTheSearchReadsItThere()
        {
            // The parcel searches (AvatarSearchModule) read regionsettings.block_show_in_search at each query, so the capability's change must be saved, not held in memory.
            bool savedWithTheSwitchSet = false;
            RegionSettings settings = m_rig.Scene.RegionInfo.RegionSettings;
            settings.OnSave += saved => savedWithTheSwitchSet = saved.BlockShowInSearch;

            m_rig.Caps(m_rig.Manager).RegionInfo(Map(("block_parcel_search", OSD.FromBoolean(true))));
            Assert.That(savedWithTheSwitchSet, Is.True, "saved with the switch set");

            m_rig.Caps(m_rig.Manager).RegionInfo(Map(("block_parcel_search", OSD.FromBoolean(false))));
            Assert.That(savedWithTheSwitchSet, Is.False, "and saved again when it is unset");
        }

        [Test]
        public void TheCapabilityAndTheEstateMessageAgreeOnTheRegionTab()
        {
            using (Rig other = new Rig(9273))
            {
                m_rig.Caps(m_rig.Manager).RegionInfo(RegionBody(simAccess: 42, agentLimit: 12, bonus: 2.0));
                // The old message: setregioninfo's nine fields, through the same logic.
                other.Estate.SetRegionInfo(true, true, true, true, 12, 2.0f, 42, true, false, null);

                RegionSettings a = m_rig.Scene.RegionInfo.RegionSettings, b = other.Scene.RegionInfo.RegionSettings;
                Assert.That((a.BlockTerraform, a.BlockFly, a.AllowDamage, a.AllowLandResell, a.AgentLimit, a.ObjectBonus, a.Maturity, a.RestrictPushing, a.AllowLandJoinDivide),
                            Is.EqualTo((b.BlockTerraform, b.BlockFly, b.AllowDamage, b.AllowLandResell, b.AgentLimit, b.ObjectBonus, b.Maturity, b.RestrictPushing, b.AllowLandJoinDivide)));
                Assert.That(m_rig.Estate.GetRegionFlags() & ~(uint)RegionFlags.BlockParcelSearch, Is.EqualTo(other.Estate.GetRegionFlags()));
            }
        }

        [TestCase(13, 0)]
        [TestCase(21, 1)]
        [TestCase(42, 2)]
        public void TheAccessLevelIsMappedAsTheMessageMapsIt(int simAccess, int maturity)
        {
            m_rig.Caps(m_rig.Manager).RegionInfo(RegionBody(simAccess: simAccess));
            Assert.That(m_rig.Scene.RegionInfo.RegionSettings.Maturity, Is.EqualTo(maturity));
        }

        [Test]
        public void AnAgentLimitOutsideTheByteIsBroughtInsideAndANonsenseBonusIsIgnored()
        {
            double bonus = m_rig.Scene.RegionInfo.RegionSettings.ObjectBonus;

            m_rig.Caps(m_rig.Manager).RegionInfo(RegionBody(agentLimit: 100000, bonus: double.PositiveInfinity));
            Assert.That(m_rig.Scene.RegionInfo.RegionSettings.AgentLimit, Is.EqualTo(255), "not wrapped to a small number");
            Assert.That(m_rig.Scene.RegionInfo.RegionSettings.ObjectBonus, Is.EqualTo(bonus), "infinity is not a bonus");

            m_rig.Caps(m_rig.Manager).RegionInfo(RegionBody(agentLimit: -5, bonus: -1));
            Assert.That(m_rig.Scene.RegionInfo.RegionSettings.AgentLimit, Is.EqualTo(0));
            Assert.That(m_rig.Scene.RegionInfo.RegionSettings.ObjectBonus, Is.EqualTo(bonus), "negative is not a bonus");
        }

        [Test]
        public void ARegionRequestOfTheWrongShapeIsRefusedAndChangesNothing()
        {
            RegionSettings settings = m_rig.Scene.RegionInfo.RegionSettings;
            int limit = settings.AgentLimit;
            EstateCapsModule.EstateCaps caps = m_rig.Caps(m_rig.Manager);

            Assert.That(caps.RegionInfo(new OSDArray()).Status, Is.EqualTo(400));
            Assert.That(caps.RegionInfo(Map(("block_terraform", new OSDArray()))).Status, Is.EqualTo(400));
            Assert.That(caps.RegionInfo(Map(("agent_limit", OSD.FromString("many")))).Status, Is.EqualTo(400));
            Assert.That(caps.RegionInfo(Map(("sim_access", OSD.FromString("adult")))).Status, Is.EqualTo(400));
            Assert.That(settings.AgentLimit, Is.EqualTo(limit));
        }

        [Test]
        public void AFieldLeftOutKeepsTheRegionSetting()
        {
            m_rig.Scene.RegionInfo.RegionSettings.BlockTerraform = true;
            m_rig.Scene.RegionInfo.RegionSettings.AgentLimit = 33;

            Assert.That(m_rig.Caps(m_rig.Manager).RegionInfo(Map(("block_fly", OSD.FromBoolean(true)))).Status, Is.EqualTo(200));

            Assert.That(m_rig.Scene.RegionInfo.RegionSettings.BlockFly, Is.True);
            Assert.That(m_rig.Scene.RegionInfo.RegionSettings.BlockTerraform, Is.True);
            Assert.That(m_rig.Scene.RegionInfo.RegionSettings.AgentLimit, Is.EqualTo(33));
        }

        // ---- The old message keeps working through the shared logic

        [Test]
        public void TheOldMessagesAgentLimitIsNowClampedNotWrapped_CharacterisationOfTheOneChangeToThePath()
        {
            // setregioninfo used to cast the limit to a byte (300 became 44). The shared logic brings it inside the byte instead.
            m_rig.Estate.SetRegionInfo(false, false, false, false, 300, 1.0f, 21, false, true, null);
            Assert.That(m_rig.Scene.RegionInfo.RegionSettings.AgentLimit, Is.EqualTo(255));
        }
    }
}
