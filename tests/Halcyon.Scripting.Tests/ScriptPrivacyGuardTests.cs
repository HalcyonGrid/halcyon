using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The guard of ADR 0049 point 8, as <c>PublicUrlGuardTests</c> guards public addresses and <c>ParcelPrivacySenderGuardTests</c> guards what a viewer is told: every place of <c>Halcyon.Scripting</c> that looks
    /// an avatar up (<c>GetScenePresence</c>, <c>GetAvatars</c>, <c>GetScenePresences</c>, <c>TryGetAvatar</c>, and the bot manager's questions about who is a bot) is either one that answers through the one filter
    /// (<c>VisiblePresence</c>, <c>VisiblePart</c> for an attachment's key, or <c>ScriptPrivacy</c> itself: a hidden avatar is absent to a script that may not see it) or is on a list below with the reason it is exempt
    /// (a delivery, a permission the avatar granted, the land holder's authority, an avatar's own act, the owner's own bots). A new lookup that is on neither list fails the census, so a function added later cannot
    /// sense through the line by accident; a listed method that no longer exists, or that no longer asks, fails the other tests. The listen path (point 9) is guarded the same way.
    /// </summary>
    [TestFixture]
    public class ScriptPrivacyGuardTests
    {
        private static string Root()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "Halcyon.slnx not found above the test directory");
            return dir.FullName;
        }

        private static IEnumerable<string> ScriptingSources()
        {
            string root = Path.Combine(Root(), "src", "Halcyon.Scripting");
            string skip1 = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, skip2 = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
            return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(skip1) && !f.Contains(skip2));
        }

        // A way to find an avatar by key, by name, or all of them; and the bot manager's questions about which avatar is a bot and whose.
        private static readonly Regex Lookup = new Regex(
            @"\b(GetScenePresence|TryGetAvatar|ForEachScenePresence|GetScenePresences|GetAvatars|GetRootAgents|GetRootAvatars|GetAvatar|GetAllPresences|ForEachAvatar|ForEachRootScenePresence|GetChildAgents)\(|\bmanager\.(GetAllBots|IsBot|GetBotOwner|GetBotName|StartFollowingAvatar)\(",
            RegexOptions.CultureInvariant);

        private static readonly Regex MethodDeclaration = new Regex(@"^\s{8}(?:public|private|internal|protected)\s[^;=]*?\b(\w+)\s*\(", RegexOptions.CultureInvariant);

        /// <summary>Every lookup of the scripting sources by file and method: what is looked up, how many times.</summary>
        private static SortedDictionary<(string File, string Method), int> Census()
        {
            SortedDictionary<(string, string), int> found = new SortedDictionary<(string, string), int>();
            foreach (string path in ScriptingSources())
            {
                string method = "(outside a method)";
                foreach (string line in File.ReadAllLines(path))
                {
                    string trimmed = line.TrimStart();
                    Match declaration = MethodDeclaration.Match(line);
                    if (declaration.Success && !trimmed.StartsWith("if") && !trimmed.StartsWith("for") && !trimmed.StartsWith("while"))
                        method = declaration.Groups[1].Value;
                    if (trimmed.StartsWith("//") || trimmed.StartsWith("*") || trimmed.StartsWith("///"))
                        continue;
                    if (Lookup.IsMatch(line))
                    {
                        (string, string) key = (Path.GetFileName(path), method);
                        found[key] = found.TryGetValue(key, out int count) ? count + 1 : 1;
                    }
                }
            }
            return found;
        }

        /// <summary>Methods that sense: the answer is as for an avatar not in the region when the script may not see the avatar. Each must ask the filter.</summary>
        private static readonly (string File, string Method, string Why)[] Filtered =
        {
            ("LSLSystemAPI.AgentFunctions.cs", "llIsFriend", "reads an avatar present in the region"),
            ("LSLSystemAPI.AvatarReads.cs", "llGetVisualParams", "reads an avatar's body"),
            ("LSLSystemAPI.AvatarReads.cs", "llGetAttachedListFiltered", "reads an avatar's attachments"),
            ("LSLSystemAPI.GapObjects.cs", "llName2Key", "looks up who is present by name"),
            ("LSLSystemAPI.ObjectDetails.cs", "AddObjectDetail", "llGetObjectDetails on an avatar's key"),
            ("LSLSystemAPI.cs", "GetAgentData", "the shortcut that an avatar that is here is online"),
            ("LSLSystemAPI.cs", "llGetAnimation", "reads an avatar's animation"),
            ("LSLSystemAPI.cs", "llGetAnimationList", "reads an avatar's animations"),
            ("LSLSystemAPI.cs", "llPushObject", "acts on an avatar by key: a hidden avatar is not there for the script"),
            ("LSLSystemAPI.cs", "llRequestPermissions", "asks an avatar by key: a hidden avatar is not there to be asked, and the answer is the one for an absent key"),
            ("LSLSystemAPI.SitFlags.cs", "SitOnLinkAvatar", "the avatar of llSitOnLink: a hidden avatar is not there for the script, whatever it granted"),
            ("LSLSystemAPI.cs", "llGetRegionAgentCount", "counts what the asker may see"),
            ("LSLSystemAPI.cs", "llGetAgentInfo", "reads an avatar's state"),
            ("LSLSystemAPI.cs", "llGetAgentLanguage", "reads an avatar's language"),
            ("LSLSystemAPI.cs", "llKey2Name", "an avatar's name and an attachment's: they answer only for what is present"),
            ("LSLSystemAPI.cs", "llOverMyLand", "says where the avatar is"),
            ("LSLSystemAPI.cs", "llGetAgentSize", "reads an avatar's size"),
            ("LSLSystemAPI.Damage.cs", "llGetHealth", "reads an avatar's health: a hidden avatar answers 0.0, as a key that is not in the region (ADR scripting/0010 point 14)"),
            ("LSLSystemAPI.Damage.cs", "llDamage", "damages an avatar or an object by key: a hidden avatar is answered as a key that is not in the region, with the same code path and the same timing (ADR scripting/0010 point 14)"),
            ("LSLSystemAPI.cs", "HasMatchingGroup", "llSameGroup and iwActiveGroup of an avatar or an attachment"),
            ("LSLSystemAPI.cs", "GetBoundingBox", "llGetBoundingBox and iwGetWorldBoundingBox of an avatar"),
            ("LSLSystemAPI.cs", "GetObjectMassKG", "llGetObjectMass and iwGetObjectMassMKS of an avatar"),
            ("LSLSystemAPI.cs", "llGetObjectDetails", "an avatar's details, or an attachment's"),
            ("LSLSystemAPI.cs", "iwGetAgentList", "the agents of a scope; llGetAgentList asks it too"),
            ("LSLSystemAPI.cs", "iwAvatarName2Key", "looks up who is present by name"),
            ("LSLSystemAPI.cs", "PresenceOf", "llGetDisplayName and llGetUsername find the avatar through it"),
            ("LSLSystemAPI.cs", "iwGetAppearanceParam", "reads an avatar's appearance"),
            ("LSLSystemAPI.cs", "llCastRay", "a ray is sensing: a hidden avatar is not hit"),
            ("LSLSystemAPI.cs", "llGetAttachedList", "reads an avatar's attachments"),
            ("LSLSystemAPI.cs", "botGetAllBotsInRegion", "another owner's hidden bot is left out"),
            ("LSLSystemAPI.cs", "botIsBot", "another owner's hidden bot is not a bot to the script"),
            ("LSLSystemAPI.cs", "botGetOwner", "another owner's hidden bot has no owner to the script"),
            ("LSLSystemAPI.cs", "botGetName", "another owner's hidden bot has no name to the script"),
            ("LSLSystemAPI.cs", "botFollowAvatar", "a hidden target is absent to the bot"),
            ("SensorRepeat.cs", "doAgentSensor", "a sweep compares the zones of the script's object and of each avatar"),
        };

        /// <summary>Lookups that are not sensing, and the reason each is not.</summary>
        private static readonly (string File, string Method, string Why)[] Exempt =
        {
            ("LSLSystemAPI.AgentFunctions.cs", "llSetAgentRot", "a permission the avatar granted"),
            ("LSLSystemAPI.AgentFunctions.cs", "llMapBeacon", "a delivery to the toucher or the owner"),
            ("LSLSystemAPI.Camera.cs", "CameraGranter", "a permission the avatar granted (the camera)"),
            ("LSLSystemAPI.Giving.cs", "GiveAgentInventory", "a delivery: nothing returns to the script unless the avatar answers"),
            ("LSLSystemAPI.Giving.cs", "TransferOwnership", "a delivery (iwDeliverInventory)"),
            ("LSLSystemAPI.Giving.cs", "TeleportAgent", "the land holder's or the avatar's own authority, gated as today"),
            ("LSLSystemAPI.cs", "GetPartRot", "an attachment reads its own wearer"),
            ("LSLSystemAPI.cs", "TakeControlsInternal", "a permission the avatar granted"),
            ("LSLSystemAPI.cs", "ReleaseControlsInternal", "a permission the avatar granted"),
            ("LSLSystemAPI.cs", "WithdrawControlsInternal", "a permission the avatar granted"),
            ("LSLSystemAPI.cs", "AttachInternal", "a permission the avatar granted (attach)"),
            ("LSLSystemAPI.cs", "llDetachFromAvatar", "a permission the avatar granted (attach)"),
            ("LSLSystemAPI.cs", "StartAnimation", "a permission the avatar granted (animation)"),
            ("LSLSystemAPI.cs", "StopAnimation", "a permission the avatar granted (animation)"),
            ("LSLSystemAPI.cs", "llStopAnimation", "a permission the avatar granted (animation)"),
            ("LSLSystemAPI.cs", "GetImplicitPermissions", "the permissions a sitter or wearer grants by being one"),
            ("LSLSystemAPI.cs", "llCreateLink", "a permission the avatar granted (change links)"),
            ("LSLSystemAPI.cs", "_GiveInventory", "a delivery: llGiveInventory to an avatar"),
            ("LSLSystemAPI.cs", "llTeleportAgentHome", "the land holder's authority, gated as today"),
            ("LSLSystemAPI.cs", "PushBlockedByVehicle", "the pusher's own seat"),
            ("LSLSystemAPI.cs", "llUnSit", "the land holder's authority over an avatar on its land, gated as today"),
            ("LSLSystemAPI.cs", "llGetRootRotation", "an attachment reads its own wearer"),
            ("LSLSystemAPI.cs", "llParcelMediaCommandList", "a delivery of media to the avatars of a parcel, or to one"),
            ("LSLSystemAPI.cs", "llGetCameraPos", "a permission the avatar granted (the camera)"),
            ("LSLSystemAPI.cs", "llGetCameraRot", "a permission the avatar granted (the camera)"),
            ("LSLSystemAPI.cs", "llMapDestination", "a delivery to the toucher or the owner"),
            ("LSLSystemAPI.cs", "llSetCameraParams", "a permission the avatar granted (the camera)"),
            ("LSLSystemAPI.cs", "llClearCameraParams", "a permission the avatar granted (the camera)"),
            ("LSLSystemAPI.cs", "llHTTPRequest", "the owner's own presence, for the owner's limits"),
            ("LSLSystemAPI.cs", "llSetContentType", "the owner's own presence"),
            ("LSLSystemAPI.cs", "llSetRegionPos", "an attachment moves its own wearer's frame"),
            ("LSLSystemAPI.cs", "iwTeleportAgent", "the land holder's or the avatar's own authority, gated as today"),
            ("LSLSystemAPI.cs", "botSensor", "the owner's own bot, looking: the sweep compares the bot's zone with each avatar's"),
            ("LSLSystemAPI.cs", "botSensorRepeat", "the owner's own bot, looking: the sweep compares the bot's zone with each avatar's"),
            ("LSLSystemAPI.cs", "botListen", "the owner's own bot: what it hears is the bot's, decided where the line is heard"),
            ("LSLSystemAPI.cs", "botMessageLinked", "the owner's own bot"),
            ("LSLSystemAPI.cs", "AnimationOverrideAvatar", "a permission the avatar granted (animation override)"),
            ("Helpers.cs", "Populate", "the data of a detection: an avatar's own act, or a sensor that already left out the hidden"),
        };

        /// <summary>The filter itself: the one place that looks an avatar up on behalf of a sensing read, and asks the rule (<c>ScriptPrivacy</c>) of each.</summary>
        private static readonly (string File, string Method, string Why)[] TheFilter =
        {
            ("LSLSystemAPI.Privacy.cs", "VisiblePresence", "an avatar by key, by name or by physics local id, as the script's object may see it"),
            ("LSLSystemAPI.Privacy.cs", "VisiblePart", "an object by key, except a hidden avatar's attachment"),
            ("LSLSystemAPI.Privacy.cs", "VisibleAvatars", "the avatars the script's object may see"),
            ("LSLSystemAPI.Privacy.cs", "BotIsVisible", "a bot as an avatar the script may see, the owner's own bots always"),
            ("LSLSystemAPI.Privacy.cs", "HitsAHiddenAvatar", "a ray's hit on an avatar the script may not see"),
        };

        [Test]
        public void EveryRawLookupOfAnAvatarIsInTheFilterOrExemptWithAReason()
        {
            HashSet<(string, string)> known = new HashSet<(string, string)>(TheFilter.Concat(Exempt).Concat(Filtered).Select(x => (x.File, x.Method)));
            List<string> unknown = Census().Keys.Where(k => !known.Contains(k)).Select(k => k.File + " " + k.Method).ToList();

            Assert.That(unknown, Is.Empty, "a lookup of an avatar in Halcyon.Scripting that does not go through the filter: use VisiblePresence (a hidden avatar is absent, ADR 0049 point 8) or list it in Exempt with its reason");
        }

        [Test]
        public void EveryListedLookupStillExists()
        {
            HashSet<(string, string)> census = new HashSet<(string, string)>(Census().Keys);
            List<string> stale = TheFilter.Concat(Exempt).Where(x => !census.Contains((x.File, x.Method))).Select(x => x.File + " " + x.Method).ToList();
            Assert.That(stale, Is.Empty, "these listed methods no longer have a lookup (or are renamed): the lists are kept exact");

            Assert.That(Filtered.Concat(Exempt).Concat(TheFilter).Select(x => (x.File, x.Method)).GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key), Is.Empty, "a method is on one list, once");
        }

        /// <summary>The text of a method of a file of the repository, braces matched.</summary>
        private static string MethodBody(string relativeFile, string method)
        {
            string path = Path.Combine(Root(), relativeFile);
            if (!File.Exists(path))
                path = Directory.EnumerateFiles(Path.Combine(Root(), "src"), Path.GetFileName(relativeFile), SearchOption.AllDirectories).Single(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar));
            string text = File.ReadAllText(path);
            Match start = new Regex(@"^[ \t]*(?:public|private|internal|protected)[^;=\r\n]*?\b" + Regex.Escape(method) + @"\s*\(", RegexOptions.CultureInvariant | RegexOptions.Multiline).Match(text);
            Assert.That(start.Success, Is.True, relativeFile + ": " + method + " is where the guard expects it");
            int open = text.IndexOf('{', start.Index);
            int depth = 0, i = open;
            for (; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}' && --depth == 0) break;
            }
            return text.Substring(start.Index, i - start.Index + 1);
        }

        private static string PathOf(string file)
        {
            string path = ScriptingSources().First(f => Path.GetFileName(f) == file);
            return Path.GetRelativePath(Root(), path);
        }

        private static bool Asks(string body)
        {
            return body.Contains("VisiblePresence(") || body.Contains("VisiblePart(") || body.Contains("VisibleAvatars(") || body.Contains("Visible(") || body.Contains("BotIsVisible(") || body.Contains("HitsAHiddenAvatar(") || body.Contains("ScriptPrivacy.");
        }

        [Test]
        public void EveryFilteredMethodAsksTheFilter()
        {
            List<string> without = Filtered.Where(x => !Asks(MethodBody(PathOf(x.File), x.Method))).Select(x => x.File + " " + x.Method + " (" + x.Why + ")").ToList();

            Assert.That(without, Is.Empty, "these methods look an avatar up and do not ask the filter (ADR 0049 point 8)");
        }

        /// <summary>The methods that read an object by key, which may be a hidden avatar's attachment: its answer is as for an object not in the region.</summary>
        private static readonly (string File, string Method)[] AttachmentReaders =
        {
            ("LSLSystemAPI.cs", "llGetObjectDetails"),
            ("LSLSystemAPI.cs", "llPushObject"),
            ("LSLSystemAPI.cs", "llKey2Name"),
            ("LSLSystemAPI.cs", "llGetOwnerKey"),
            ("LSLSystemAPI.cs", "GetObjectMassKG"),
            ("LSLSystemAPI.cs", "GetBoundingBox"),
            ("LSLSystemAPI.cs", "llGetObjectPrimCount"),
            ("LSLSystemAPI.GapObjects.cs", "llGetObjectLinkKey"),
            ("LSLSystemAPI.cs", "llOverMyLand"),
            ("LSLSystemAPI.cs", "HasMatchingGroup"),
        };

        [Test]
        public void EveryReadOfAnObjectByKeyThatMayBeAnAttachmentAsksForTheVisiblePart()
        {
            List<string> without = AttachmentReaders.Where(x => !MethodBody(PathOf(x.File), x.Method).Contains("VisiblePart(")).Select(x => x.File + " " + x.Method).ToList();

            Assert.That(without, Is.Empty, "a hidden avatar's attachment is absent to a script that may not see its wearer (ADR 0049 point 8)");
        }

        [Test]
        public void TheListenPathAsksTheZoneBeforeItHandsAnAvatarLineToAListen()
        {
            List<string> without = new List<string>();
            foreach ((string file, string method, string token) in new[]
            {
                ("src/Halcyon.Region/CoreModules/Scripting/WorldComm/WorldCommModule.cs", "DeliverLine", "ScriptPrivacy.MayHear("),
                ("src/Halcyon.Region/CoreModules/Scripting/WorldComm/WorldCommModule.cs", "DeliverClientMessage", "DeliverAvatarMessage("),
                ("src/Halcyon.Region/CoreModules/Avatar/Chat/ChatModule.cs", "static void DeliverToListens", "DeliverRelayedAvatarMessage("),
                ("src/Halcyon.Region/ClientStack/LindenUDP/LLClientView.cs", "HandlerScriptDialogReply", "DialogObjectId = "),
            })
            {
                if (!MethodBody(file, method).Contains(token))
                    without.Add(file + " " + method + " does not contain " + token);
            }

            Assert.That(without, Is.Empty, "the listen path (ADR 0049 point 9)");
        }
    }
}
