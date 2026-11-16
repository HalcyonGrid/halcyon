/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>What happens in the region: objects, chat, movement.</summary>
    [TestFixture]
    public class RegionTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        internal static Primitive.ConstructionData Box()
        {
            return new Primitive.ConstructionData
            {
                PCode = PCode.Prim,
                Material = Material.Wood,
                ProfileCurve = ProfileCurve.Square,
                PathCurve = PathCurve.Line,
                ProfileBegin = 0f,
                ProfileEnd = 1f,
                PathBegin = 0f,
                PathEnd = 1f,
                PathScaleX = 1f,
                PathScaleY = 1f,
                PathShearX = 0f,
                PathShearY = 0f,
                PathTaperX = 0f,
                PathTaperY = 0f,
                PathTwist = 0f,
                PathTwistBegin = 0f,
                PathRadiusOffset = 0f,
                PathRevolutions = 1f,
                PathSkew = 0f,
            };
        }

        [Test]
        public async Task ABoxIsRezzedAndTheViewerIsToldAboutIt()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Simulator sim = viewer.Client.Network.CurrentSim;
                List<Primitive> seen = new List<Primitive>();
                viewer.Client.Objects.ObjectUpdate += (s, e) =>
                {
                    lock (seen)
                    {
                        if (e.Prim.OwnerID == account.Id || e.Prim.Properties?.OwnerID == account.Id)
                            seen.Add(e.Prim);
                    }
                };

                Vector3 position = viewer.Client.Self.SimPosition + new Vector3(0, 0, 2);
                viewer.Client.Objects.AddPrim(sim, Box(), UUID.Zero, position, new Vector3(1, 1, 1), Quaternion.Identity);

                await LoginTests.WaitFor(() => { lock (seen) return seen.Count > 0; }, "the rezzed box to be sent to the viewer");
                Primitive box = seen.First();
                Assert.That(box.PrimData.PCode, Is.EqualTo(PCode.Prim));
                Assert.That(box.PrimData.ProfileCurve, Is.EqualTo(ProfileCurve.Square));
                Assert.That(Vector3.Distance(box.Position, position), Is.LessThan(1.0f));
            }
        }

        [Test]
        public async Task ChatIsHeardByASecondViewer()
        {
            ViewerAccount speaker = await World.CreateAccount();
            ViewerAccount listener = await World.CreateAccount();
            await using (ViewerSession speakerViewer = await ViewerSession.LogIn(World, speaker))
            await using (ViewerSession listenerViewer = await ViewerSession.LogIn(World, listener))
            {
                string said = "hello from " + Guid.NewGuid().ToString("N");
                List<ChatEventArgs> heard = new List<ChatEventArgs>();
                listenerViewer.Client.Self.ChatFromSimulator += (s, e) => { lock (heard) heard.Add(e); };

                // The listener must be in the speaker's range, which they are: both log in at the region's default position.
                await Task.Delay(1000);
                speakerViewer.Client.Self.Chat(said, 0, ChatType.Normal);

                await LoginTests.WaitFor(() => { lock (heard) return heard.Any(c => c.Message == said); }, "the chat to arrive");
                ChatEventArgs chat = heard.First(c => c.Message == said);
                Assert.That(chat.SourceID, Is.EqualTo(speaker.Id));
                Assert.That(chat.FromName, Is.EqualTo(speaker.First + " " + speaker.Last));
                Assert.That(chat.Type, Is.EqualTo(ChatType.Normal));
            }
        }

        [Test]
        public async Task ATeleportWithinTheRegionMovesTheAvatar()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Simulator sim = viewer.Client.Network.CurrentSim;
                Vector3 target = new Vector3(40, 50, 60);

                bool arrived = await viewer.Client.Self.TeleportAsync(sim.Handle, target);
                Assert.That(arrived, Is.True, "The teleport failed: " + viewer.Client.Self.TeleportMessage + "\n" + World.Logs());

                await LoginTests.WaitFor(() => Vector3.Distance(viewer.Client.Self.SimPosition, target) < 2.0f, "the avatar to be at the destination (is at " + viewer.Client.Self.SimPosition + ")");
                Assert.That(viewer.Client.Network.CurrentSim.Name, Is.EqualTo("Integration Test Region"));
            }
        }
    }
}
