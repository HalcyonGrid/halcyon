using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Simulator.Tests.Metrics;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The guard of ADR 0049 point 2, as <c>PublicUrlGuardTests</c> guards public addresses: the calls that tell a viewer something about an avatar are where the audit found them, and each sender that decides
    /// whom to tell asks the one rule (<c>ParcelPrivacy</c>) before it does. A new call to one of the client methods below outside the listed files fails the census; a sender of the list that no longer asks
    /// fails the second test. The sound senders (<c>SoundModule</c>, the attached sound messages and a prim's volume and preload messages) are on the list too, and each of them
    /// asks the sound rule of point 7 (<c>MayHear</c>) as well: a new call that sends a sound without the check fails the census, and a sound sender of the list that no longer asks it fails the third test.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacySenderGuardTests
    {
        private static string SourceRoot()
        {
            return Path.Combine(MetricsCatalog.RepositoryRoot(), "src", "Halcyon.Region");
        }

        private static IEnumerable<string> Sources()
        {
            string[] skip = { Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, Path.DirectorySeparatorChar + "LindenUDP" + Path.DirectorySeparatorChar };
            return Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
                .Where(f => !skip.Any(f.Contains))
                .Where(f => Path.GetFileName(f) != "SilentClient.cs");
        }

        /// <summary>The client methods that tell a viewer about an avatar, its attachments, or where avatars are, and the four that make a sound heard (point 7).</summary>
        private const string ClientMethods = @"\.(SendAvatarData|SendAvatarTerseUpdate|SendAppearance|SendAnimations|SendViewerEffect|SendCoarseLocationUpdate|SendSimStats|SendPrimitiveToClient|SendPrimitiveToClientImmediate|SendPrimTerseUpdate|SendObjectAnimation|SendMapItemReply|SendObjectPropertiesFamilyData|SendObjectPropertiesReply|SendGenericStreamingMessage|SendPlayAttachedSound|SendTriggeredSound|SendAttachedSoundGainChange|SendPreLoadSound)\(";

        [Test]
        public void TheCallsThatTellAViewerAboutAnAvatarAreOnlyInTheFilesTheAuditFound()
        {
            Regex regex = new Regex(ClientMethods, RegexOptions.CultureInvariant);
            Dictionary<string, int> found = Sources()
                .Select(f => (File: Path.GetFileName(f), Count: File.ReadAllLines(f).Count(l => !l.TrimStart().StartsWith("//") && !l.TrimStart().StartsWith("*") && regex.IsMatch(l))))
                .Where(x => x.Count > 0)
                .GroupBy(x => x.File)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Count));

            Assert.That(found, Is.EquivalentTo(new Dictionary<string, int>
            {
                // the scene view: the avatar's terse update (checked in SendAvatarTerseUpdate) and its full update (SendFullUpdateToOtherClient)
                { "SceneView.cs", 2 },
                // the presence: the call into the scene view of the observer; the coarse list (one per observer); the full update of an avatar to a client (its callers ask), its appearance, the animations of
                // every viewer that may see it and of one client
                { "ScenePresence.cs", 6 },
                // an attachment's three prim senders, its object animations, its property reply; the volume change of an attached sound and the preload of a sound (both ask the sound rule)
                { "SceneObjectPart.cs", 7 },
                // the three ways a sound reaches a listener: an attached sound, a triggered sound, a triggered sound limited to a box (each asks the sound rule of every listener)
                { "SoundModule.cs", 3 },
                // the family reply of an object
                { "SceneObjectGroup.cs", 1 },
                // the viewer effects, and the statistics (the whole packet when no avatar is hidden, a copy with the viewer's own count otherwise)
                { "Scene.cs", 3 },
                // the green dots: the local answer and the relay of another region's answer to the asking viewer
                { "WorldMapModule.cs", 2 },
                // a prim's PBR override message
                { "GltfMaterialService.cs", 1 },
            }), "a new site that tells a viewer about an avatar must ask ParcelPrivacy first (ADR 0049 point 2) and is added here with the reason");
        }

        /// <summary>The text of the method whose declaration line matches <paramref name="signature"/>, braces matched, comments and strings not special-cased (the sources have no braces in them where it matters).</summary>
        private static string MethodBody(string file, string signature)
        {
            string path = Directory.EnumerateFiles(SourceRoot(), file, SearchOption.AllDirectories).Single(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar));
            string text = File.ReadAllText(path);
            Match start = new Regex(signature, RegexOptions.CultureInvariant).Match(text);
            Assert.That(start.Success, Is.True, file + ": " + signature + " is where the guard expects it");
            int open = text.IndexOf('{', start.Index);
            int depth = 0, i = open;
            for (; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}' && --depth == 0) break;
            }
            return text.Substring(start.Index, i - start.Index + 1);
        }

        private static readonly (string File, string Signature, string Why)[] Senders =
        {
            ("SceneView.cs", @"public void SendAvatarTerseUpdate\(", "the avatar's terse update to this viewer"),
            ("SceneView.cs", @"public void SendFullUpdateToOtherClient\(", "the avatar's full update to another viewer"),
            ("SceneView.cs", @"public void SendPresenceToUs\(", "the avatar, its appearance, animations and attachments to this viewer"),
            ("SceneView.cs", @"public void SendGroupUpdate\(", "an object's prims to this viewer: an attachment's only to a viewer that may see its wearer"),
            ("SceneView.cs", @"public void SendPartUpdate\(", "a prim to this viewer, recorded as sent"),
            ("SceneView.cs", @"private void CheckForDistantAvatarsToShow\(", "the decision to show an avatar within the draw distance of the avatar or its camera"),
            ("SceneView.cs", @"private void CheckForDistantPrimsToShow\(", "the attachments the culling pass would send"),
            ("SceneView.cs", @"private void SendOverridesOfPart\(", "an attachment's override message"),
            ("ScenePresence.cs", @"public void SendAnimPack\(UUID\[\] animations", "an avatar's animations to every viewer"),
            ("ScenePresence.cs", @"public void SendAppearanceToOtherAgent\(", "an avatar's appearance to one viewer"),
            ("ScenePresence.cs", @"public void PostProcessMakeRootAgent\(", "the animations of the others to a new root"),
            ("ScenePresence.cs", @"public void SendFullUpdateForAttachments\(", "an avatar's attachments to one viewer"),
                        ("Scene.cs", @"void HandleViewerEffect\(", "look-at, point-at and beams"),
            ("Scene.cs", @"private void UpdateCoarseLocations\(", "the minimap and people list: a list for each viewer"),
            ("Scene.cs", @"private void SendSimStatsPackets\(", "the Agents statistic of each viewer"),
            ("Scene.PacketHandlers.cs", @"public void SelectPrim\(", "the properties of a selected attachment"),
            ("Scene.PacketHandlers.cs", @"public void RequestPrim\(", "an attachment the viewer asks for by local id"),
            ("SceneObjectPart.cs", @"public void SendFullUpdateToClient\(IClientAPI remoteClient, Vector3 lPos", "an attachment's prim, queued"),
            ("SceneObjectPart.cs", @"public void SendFullUpdateToClientImmediate\(IClientAPI", "an attachment's prim, at once"),
            ("SceneObjectPart.cs", @"public void SendTerseUpdateToClient\(IClientAPI", "an attachment's prim, terse"),
            ("SceneObjectPart.cs", @"public void GetProperties\(IClientAPI", "an attachment's properties"),
            ("SceneObjectGroup.cs", @"public void ServiceObjectPropertiesFamilyRequest\(", "an attachment's family properties"),
            ("ObjectAnimationService.cs", @"public void Flush\(\)", "an attachment's object animations, from the per-viewer queue"),
            ("GltfMaterialService.cs", @"public void Flush\(\)", "an attachment's overrides, from the per-viewer queue"),
            ("GltfMaterialService.cs", @"public void SendAsItIs\(", "an attachment's overrides to the viewer that asked"),
            ("WorldMapModule.cs", @"public virtual void HandleMapItemRequest\(", "the green dots for a viewer"),
            ("WorldMapModule.cs", @"public OSD HandleRemoteMapItemRequest\(", "the green dots for another region's viewer"),
            ("DisplayNamesModule.cs", @"internal void Announce\(", "the update of a display name change, which names the avatar, to the viewers that may see it (an event on the viewer's queue)"),
        };

        [Test]
        public void EveryListedSenderAsksTheRuleBeforeItTellsAViewer()
        {
            List<string> without = new List<string>();
            foreach ((string file, string signature, string why) in Senders)
            {
                if (!MethodBody(file, signature).Contains("ParcelPrivacy."))
                    without.Add(file + " " + signature + " (" + why + ")");
            }

            Assert.That(without, Is.Empty, "these senders do not ask ParcelPrivacy (ADR 0049 point 2)");
        }

        /// <summary>The methods that make a sound heard: each asks the sound rule (<c>MayHear</c>: the listener may see the speaker, and the parcel of each allows the speaker's sounds) for every listener, or decides what the object update carries.</summary>
        private static readonly (string File, string Signature, string Why, string Asks)[] SoundSenders =
        {
            ("SoundModule.cs", @"public virtual void PlayAttachedSound\(", "an attached sound message: a prim of an attachment speaks for its wearer", ".MayHear("),
            ("SoundModule.cs", @"private void SendTriggeredTo\(", "a triggered sound, from a script or a viewer, to every listener who may hear the speaker", ".MayHear("),
            ("SoundModule.cs", @"public virtual void TriggerSound\(", "a triggered sound of an object: an attachment's speaks for its wearer", "ParcelPrivacy."),
            ("SoundModule.cs", @"public virtual void TriggerSoundFromViewer\(", "a viewer's own sound trigger: the speaker is the sending agent", "ParcelPrivacy."),
            ("SoundModule.cs", @"public virtual void TriggerSoundLimited\(", "a triggered sound limited to a box", ".MayHear("),
            ("SceneObjectPart.cs", @"public void AdjustSoundGain\(", "the volume change of an attached sound", ".MayHear("),
            ("SceneObjectPart.cs", @"public void PreloadSound\(", "the preload of a sound", ".MayHear("),
            ("SceneObjectPart.cs", @"public void SendFullUpdateToClient\(IClientAPI remoteClient, Vector3 lPos", "an attachment's looping sound in the object update", "WithholdsAttachmentSound("),
            ("SceneObjectPart.cs", @"public void SendFullUpdateToClientImmediate\(IClientAPI", "an attachment's looping sound in the object update sent at once", "WithholdsAttachmentSound("),
        };

        [Test]
        public void EveryListedSoundSenderAsksTheSoundRuleForEveryListener()
        {
            List<string> without = new List<string>();
            foreach ((string file, string signature, string why, string asks) in SoundSenders)
            {
                if (!MethodBody(file, signature).Contains(asks))
                    without.Add(file + " " + signature + " (" + why + "): does not contain " + asks);
            }

            Assert.That(without, Is.Empty, "these sound senders do not ask the sound rule (ADR 0049 point 7)");
        }

        [Test]
        public void TheRawSendersOfAnAvatarsDataAreCalledOnlyByTheSendersThatAsk()
        {
            // SendAvatarData and SendAnimPackToClient take a client, not an observer: the scene view asks, then calls them; the rest are an avatar's data to its own client.
            Regex regex = new Regex(@"\b(SendAvatarData|SendAnimPackToClient)\(", RegexOptions.CultureInvariant);
            Dictionary<string, int> found = Sources()
                .Select(f => (File: Path.GetFileName(f), Count: File.ReadAllLines(f).Count(l => !l.TrimStart().StartsWith("//") && !l.TrimStart().StartsWith("*") && regex.IsMatch(l))))
                .Where(x => x.Count > 0)
                .GroupBy(x => x.File)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Count));

            Assert.That(found, Is.EquivalentTo(new Dictionary<string, int>
            {
                // SceneView: SendFullUpdateToOtherClient (asks) and SendPresenceToUs (asks); the presence: its own two, its own to its own client (the root's first full update, the held rider's takeover),
                // the two declarations, and PostProcessMakeRootAgent's others' animations to the new root (asks)
                { "SceneView.cs", 2 },
                { "ScenePresence.cs", 6 },
                { "ScenePresence.Held.cs", 2 },
            }));
        }
    }
}
