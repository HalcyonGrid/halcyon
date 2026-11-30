using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Phlox.Types;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The media commands of <c>llParcelMediaCommandList</c>, <c>llParcelMediaQuery</c>, <c>llSetPrimMediaParams</c> and <c>llGetPrimMediaParams</c> (handoff brief 105 batch S1-11). The first two used to
    /// shout "not implemented" (and, through an <c>Enum.Parse</c> of the script's own value, throw for a string) for any command number they have no case for; every command the wiki documents is handled,
    /// and a number nobody documented is skipped without a word (a script's list is its own affair and a shout per entry is a flood). <c>llGetPrimMediaParams</c> answered 0 for
    /// <c>PRIM_MEDIA_ALT_IMAGE_ENABLE</c> whatever the script had set.
    /// </summary>
    [TestFixture]
    public class LslMediaCommandsTests : LslGapFixture
    {
        private LandData m_data;
        private ILandObject m_parcel;

        [SetUp]
        public void MediaSetUp()
        {
            m_data = new LandData { GlobalID = UUID.Random(), MediaURL = "http://example.org/a.mp4", MediaType = "video/mp4", MediaDescription = "d", MediaWidth = 640, MediaHeight = 480, MediaID = UUID.Random() };
            m_parcel = Substitute.For<ILandObject>();
            m_parcel.landData.Returns(m_data);
            ILandChannel land = Substitute.For<ILandChannel>();
            land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(m_parcel);
            land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(m_parcel);
            World.LandChannel = land;
        }

        private LSLSystemAPI Api()
        {
            SceneObjectPart host = Host();
            return ApiFor(host);
        }

        private static bool Shouted(IEnumerable<string> debug)
        {
            return debug.Any(s => s.IndexOf("implemented", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("not supported", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("not yet", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        // ---------------------------------------------------------------- llParcelMediaCommandList

        [Test]
        public void ACommandNumberNobodyDocumentedIsSkippedWithoutAShoutOrAThrow()
        {
            LSLSystemAPI api = Api();
            foreach (object[] list in new[] { new object[] { 999 }, new object[] { -5 }, new object[] { int.MinValue, int.MaxValue }, new object[] { "not a number" }, new object[] { 3.5f }, new object[] { new Vector3(1, 2, 3) } })
                Assert.DoesNotThrow(() => api.llParcelMediaCommandList(new LSLList(list)), string.Join(",", list));
            Assert.That(Shouted(Say.Debug), Is.False, string.Join(" | ", Say.Debug));
        }

        [Test]
        public void ADocumentedCommandNextToAnUnknownOneStillTakesEffect()
        {
            LSLSystemAPI api = Api();
            api.llParcelMediaCommandList(new LSLList(new object[] { 999, ScriptBaseClass.PARCEL_MEDIA_COMMAND_TYPE, "audio/ogg", "x", ScriptBaseClass.PARCEL_MEDIA_COMMAND_DESC, "hello" }));
            Assert.That(m_data.MediaType, Is.EqualTo("audio/ogg"));
            Assert.That(m_data.MediaDescription, Is.EqualTo("hello"));
            Assert.That(Shouted(Say.Debug), Is.False, string.Join(" | ", Say.Debug));
        }

        [Test]
        public void ALongListOfUnknownCommandsIsOneCheapPassAndNotAFloodOnTheDebugChannel()
        {
            LSLSystemAPI api = Api();
            api.llParcelMediaCommandList(new LSLList(Enumerable.Repeat((object)999, 5000).ToArray()));
            Assert.That(Say.Debug.Count, Is.LessThanOrEqualTo(1), "at most one line however long the list");
        }

        [Test]
        public void EveryDocumentedCommandIsHandledWithoutAShoutWhateverItsArgument()
        {
            LSLSystemAPI api = Api();
            int[] noArgument = { ScriptBaseClass.PARCEL_MEDIA_COMMAND_STOP, ScriptBaseClass.PARCEL_MEDIA_COMMAND_PAUSE, ScriptBaseClass.PARCEL_MEDIA_COMMAND_PLAY, ScriptBaseClass.PARCEL_MEDIA_COMMAND_LOOP, ScriptBaseClass.PARCEL_MEDIA_COMMAND_UNLOAD };
            foreach (int c in noArgument)
                Assert.DoesNotThrow(() => api.llParcelMediaCommandList(new LSLList(new object[] { c })), c.ToString());
            int[] oneArgument = { ScriptBaseClass.PARCEL_MEDIA_COMMAND_TEXTURE, ScriptBaseClass.PARCEL_MEDIA_COMMAND_URL, ScriptBaseClass.PARCEL_MEDIA_COMMAND_TIME, ScriptBaseClass.PARCEL_MEDIA_COMMAND_AGENT,
                ScriptBaseClass.PARCEL_MEDIA_COMMAND_AUTO_ALIGN, ScriptBaseClass.PARCEL_MEDIA_COMMAND_TYPE, ScriptBaseClass.PARCEL_MEDIA_COMMAND_DESC, ScriptBaseClass.PARCEL_MEDIA_COMMAND_SIZE };
            foreach (int c in oneArgument)
            {
                Assert.DoesNotThrow(() => api.llParcelMediaCommandList(new LSLList(new object[] { c })), "no argument: " + c);                          // the list ends
                Assert.DoesNotThrow(() => api.llParcelMediaCommandList(new LSLList(new object[] { c, new Vector3(1, 1, 1), new Vector3(2, 2, 2) })), "wrong type: " + c);
            }
            Assert.That(Shouted(Say.Debug), Is.False, string.Join(" | ", Say.Debug));
        }

        // ---------------------------------------------------------------- llParcelMediaQuery

        [Test]
        public void TheQueryAnswersTheDocumentedCommandsAndSkipsTheRestWithoutAShoutOrAThrow()
        {
            LSLSystemAPI api = Api();
            LSLList answer = null;
            Assert.DoesNotThrow(() => answer = api.llParcelMediaQuery(new LSLList(new object[]
            {
                ScriptBaseClass.PARCEL_MEDIA_COMMAND_URL, 999, "not a number", ScriptBaseClass.PARCEL_MEDIA_COMMAND_PLAY, ScriptBaseClass.PARCEL_MEDIA_COMMAND_SIZE, 2.5f,
            })));
            Assert.That(answer.Data.Select(o => o.ToString()), Is.EqualTo(new[] { "http://example.org/a.mp4", "640", "480" }));
            Assert.That(Shouted(Say.Debug), Is.False, string.Join(" | ", Say.Debug));
        }

        [Test]
        public void TheQueryAnswersTextureTypeAndDescriptionToo()
        {
            LSLList answer = Api().llParcelMediaQuery(new LSLList(new object[] { ScriptBaseClass.PARCEL_MEDIA_COMMAND_TEXTURE, ScriptBaseClass.PARCEL_MEDIA_COMMAND_TYPE, ScriptBaseClass.PARCEL_MEDIA_COMMAND_DESC }));
            Assert.That(answer.Data.Select(o => o.ToString()), Is.EqualTo(new[] { m_data.MediaID.ToString(), "video/mp4", "d" }));
        }

        // ---------------------------------------------------------------- llGetPrimMediaParams / llSetPrimMediaParams

        private sealed class OneFaceMoap : IMoapModule
        {
            public MediaEntry Entry;
            public MediaEntry GetMediaEntry(SceneObjectPart part, int face) { return Entry; }
            public void SetMediaEntry(SceneObjectPart part, int face, MediaEntry me) { Entry = me; }
            public void ClearMediaEntry(SceneObjectPart part, int face) { Entry = null; }
        }

        [Test]
        public void TheAlternativeImageSettingReadsBackWhatTheScriptSet()
        {
            OneFaceMoap moap = new OneFaceMoap();
            World.RegisterModuleInterface<IMoapModule>(moap);
            LSLSystemAPI api = Api();

            Assert.That(api.llSetPrimMediaParams(0, new LSLList(new object[] { ScriptBaseClass.PRIM_MEDIA_ALT_IMAGE_ENABLE, 1 })), Is.EqualTo((int)ScriptBaseClass.LSL_STATUS_OK));
            Assert.That(api.llGetPrimMediaParams(0, new LSLList(new object[] { ScriptBaseClass.PRIM_MEDIA_ALT_IMAGE_ENABLE })).Data.Single().ToString(), Is.EqualTo("1"));

            api.llSetPrimMediaParams(0, new LSLList(new object[] { ScriptBaseClass.PRIM_MEDIA_ALT_IMAGE_ENABLE, 0 }));
            Assert.That(api.llGetPrimMediaParams(0, new LSLList(new object[] { ScriptBaseClass.PRIM_MEDIA_ALT_IMAGE_ENABLE })).Data.Single().ToString(), Is.EqualTo("0"));
            Assert.That(Shouted(Say.Debug), Is.False);
        }
    }
}
