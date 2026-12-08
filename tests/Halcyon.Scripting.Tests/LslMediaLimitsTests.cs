using System.Linq;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.World.Media.Moap;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The six <c>PRIM_MEDIA_MAX_*</c> and <c>PRIM_MEDIA_PARAM_MAX</c> constants (handoff brief 123 item B5, parity batch S1-10). Each carries Second Life's number, so a script that checks its own values against it
    /// reads the same limit here. Halcyon's media code does not enforce them (the owner's rule: a limit the server does not itself need is not enforced): the media of a face is stored as it is given and sent to a
    /// viewer, which has its own limits, in a capability that carries no 255-byte field. These tests pin both.
    /// </summary>
    [TestFixture]
    public class LslMediaLimitsTests : LslGapFixture
    {
        private MoapModule m_moap;

        /// <summary>A box: the test kit's random prim has one face and a media version string no region would write, which the module cannot step.</summary>
        private new SceneObjectPart Host()
        {
            SceneObjectPart host = base.Host();
            host.Shape = Halcyon.Framework.PrimitiveBaseShape.CreateBox();
            host.MediaUrl = null;
            return host;
        }

        [SetUp]
        public void RegisterTheRealMediaModule()
        {
            m_moap = new MoapModule();
            m_moap.Initialize(new ConfigSource());
            m_moap.AddRegion(World);
        }

        [Test]
        public void TheConstantsHaveSecondLifesValues()
        {
            string[] names = { "PRIM_MEDIA_MAX_HEIGHT_PIXELS", "PRIM_MEDIA_MAX_URL_LENGTH", "PRIM_MEDIA_MAX_WHITELIST_COUNT", "PRIM_MEDIA_MAX_WHITELIST_SIZE", "PRIM_MEDIA_MAX_WIDTH_PIXELS", "PRIM_MEDIA_PARAM_MAX" };
            int[] values = { 2048, 1024, 64, 1024, 2048, 14 };
            string globals = string.Join(" ", names.Select((n, i) => "integer g" + i + ";"));
            string body = string.Join(" ", names.Select((n, i) => "g" + i + " = " + n + ";"));

            Assert.That(Run(globals + " default { state_entry() { " + body + " } }").ScriptState.Globals, Is.EqualTo(values.Cast<object>().ToArray()));
        }

        [Test]
        public void TheParameterMaximumIsTheHighestParameterNumberTheCallsTake()
        {
            Assert.That(Run("integer a; integer b; default { state_entry() { a = PRIM_MEDIA_PARAM_MAX; b = PRIM_MEDIA_PERMS_CONTROL; } }").ScriptState.Globals, Is.EqualTo(new object[] { 14, 14 }));
        }

        [Test]
        public void AnAmountOverASecondLifeLimitIsStoredAndReadBackWhole()
        {
            SceneObjectPart host = Host();
            string longUrl = "http://example.org/" + new string('a', 3000);
            string whitelist = string.Join(",", Enumerable.Range(0, 100).Select(i => "http://site" + i + ".example.org/"));
            Assert.That(whitelist.Length, Is.GreaterThan(1024), "the setup: over the size limit");
            Assert.That(whitelist.Split(',').Length, Is.GreaterThan(64), "the setup: over the count limit");

            object[] g = Run(host, "integer s; integer w; integer h; string u; string l; default { state_entry() { " +
                "s = llSetPrimMediaParams(0, [PRIM_MEDIA_CURRENT_URL, \"" + longUrl + "\", PRIM_MEDIA_WIDTH_PIXELS, 4096, PRIM_MEDIA_HEIGHT_PIXELS, 4096, PRIM_MEDIA_WHITELIST_ENABLE, TRUE, PRIM_MEDIA_WHITELIST, \"" + whitelist + "\"]); " +
                "list r = llGetPrimMediaParams(0, [PRIM_MEDIA_CURRENT_URL, PRIM_MEDIA_WIDTH_PIXELS, PRIM_MEDIA_HEIGHT_PIXELS, PRIM_MEDIA_WHITELIST]); " +
                "u = llList2String(r, 0); w = llList2Integer(r, 1); h = llList2Integer(r, 2); l = llList2String(r, 3); } }").ScriptState.Globals;

            Assert.That(g[0], Is.EqualTo((int)ScriptBaseClass.LSL_STATUS_OK), "no limit refuses the call");
            Assert.That(g[1], Is.EqualTo(4096));
            Assert.That(g[2], Is.EqualTo(4096));
            Assert.That(g[3].ToString(), Is.EqualTo(longUrl), "the URL is not cut at 1024");
            Assert.That(g[4].ToString().Split(',').Length, Is.EqualTo(100), "the whitelist is not cut at 64 entries or 1024 characters");
        }

        [Test]
        public void ARegionsMediaModuleKeepsAnEntryOverTheLimitsAsItIsGiven()
        {
            // what a viewer's own update and a script both end in: the entry on the face, as given
            SceneObjectPart host = Host();
            MediaEntry entry = new MediaEntry { HomeURL = "http://example.org/" + new string('b', 2000), Width = 5000, Height = 5000 };

            m_moap.SetMediaEntry(host, 0, entry);
            MediaEntry read = m_moap.GetMediaEntry(host, 0);

            Assert.That(read.HomeURL, Is.EqualTo(entry.HomeURL));
            Assert.That(read.Width, Is.EqualTo(5000));
            Assert.That(read.Height, Is.EqualTo(5000));
        }

        [Test]
        public void TheLargestAllowedAndOnePastItBothStore()
        {
            // the limit and one past it are alike to storage
            SceneObjectPart host = Host();
            foreach (int width in new[] { 2048, 2049 })
            {
                m_moap.SetMediaEntry(host, 1, new MediaEntry { Width = width, Height = width, HomeURL = new string('c', 1024 + (width - 2048)) });
                MediaEntry read = m_moap.GetMediaEntry(host, 1);
                Assert.That(read.Width, Is.EqualTo(width));
                Assert.That(read.HomeURL.Length, Is.EqualTo(1024 + (width - 2048)));
            }
        }
    }
}
