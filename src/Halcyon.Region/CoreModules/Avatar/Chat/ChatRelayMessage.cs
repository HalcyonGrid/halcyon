using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Chat
{
    /// <summary>
    /// The numbers and rules of chat relayed between regions in different processes (handoff brief 110 part 2; ADR 0045 point 8 for the checks of the endpoint). Every bound here is a ceiling for a
    /// sound sender and a limit on what a wrong one can make a region do; none of them is a setting.
    /// </summary>
    public static class ChatRelayRules
    {
        /// <summary>The chat debug channel: never relayed (a script's error is for its owner, in its own region).</summary>
        public const int DebugChannel = 2147483647;

        /// <summary>The longest text a message may carry, in UTF-8 bytes. A script says at most 1,023 UTF-16 units and a viewer sends at most 1,023 bytes; three bytes a unit makes 3,069.</summary>
        public const int TextBytes = 4096;

        /// <summary>The longest speaker name, in UTF-8 bytes (an object name is 63 characters, an avatar's two names a few dozen).</summary>
        public const int NameBytes = 256;

        /// <summary>Messages one queue holds for one neighbour. A full queue drops its oldest message to take a new one, and counts it.</summary>
        public const int QueueLength = 256;

        /// <summary>How long a neighbour that answered <c>404</c> (the previous minor has no endpoint, ADR 0047) is not asked again.</summary>
        public static readonly TimeSpan NotThereBackoff = TimeSpan.FromSeconds(60);

        /// <summary>How long a neighbour that did not answer at all (a closed connection, no reply in <see cref="SendTimeoutMilliseconds"/>) is not asked again.</summary>
        public static readonly TimeSpan NoAnswerBackoff = TimeSpan.FromSeconds(5);

        /// <summary>How long a request to a neighbour may take.</summary>
        public const int SendTimeoutMilliseconds = 5000;

        /// <summary>The most messages a region takes from one neighbour in a second, and how many at once. More are refused with <c>429</c> and counted, before anything is delivered to a viewer or a listen.</summary>
        public const int InboundPerSecond = 200;

        public const int InboundBurst = 200;

        /// <summary>The most messages a region takes from all its neighbours together in a second (and at once): two neighbours' worth, so that a flood from several regions cannot make a region's viewers more than that.</summary>
        public const int InboundTotalPerSecond = 2 * InboundPerSecond;

        public const int InboundTotalBurst = 2 * InboundBurst;

        /// <summary>
        /// What one speaker may put on the queue to the neighbours (per speaker, counted once however many neighbours it reaches): an object's key, an avatar's id. Lines over it are dropped before they are
        /// queued, and counted. An object may say 20 lines at once and then 10 a second; an avatar, which no viewer makes say more than a few a second, 40 at once and 20 a second.
        /// </summary>
        public const int ObjectBurst = 20;

        public const int ObjectPerSecond = 10;

        public const int AvatarBurst = 40;

        public const int AvatarPerSecond = 20;

        /// <summary>The most speakers the sender tracks at once. A speaker that has been quiet long enough to have its whole burst again is forgotten; with this many busy ones, a new one is dropped until one is.</summary>
        public const int SpeakerTable = 1024;

        /// <summary>The most senders that are not known neighbours a region looks up in the grid's record in a second (a flood of invented handles costs one query at a time, and no more than this many).</summary>
        public const int UnknownSenderLookupsPerSecond = 5;

        /// <summary>
        /// How far outside its own region's square a speaker's claimed position may be (a prim just over the line, an avatar being moved). A sender cannot claim to stand deeper in the receiver's region than this,
        /// so what it can reach is what a speaker at its own border could.
        /// </summary>
        public const double SenderSlackMetres = 8.0;

        /// <summary>A region's width: no varregions.</summary>
        private const double Width = Constants.RegionSize;

        /// <summary>The types of chat a message may carry: whisper, say, shout and the obsolete type 3 (say). Everything else stays in its region (typing, debug, region, owner, direct and broadcast).</summary>
        public static bool CarriesType(int type)
        {
            return type >= (int)ChatTypeEnum.Whisper && type <= 3;
        }

        /// <summary>
        /// The neighbours (as steps of the region's grid location) a speaker at (<paramref name="x"/>, <paramref name="y"/>), in grid metres, reaches with chat that travels <paramref name="range"/> metres: those whose
        /// square is within that distance of the speaker, measured horizontally. A neighbour is one of the eight around the speaker's own region, never further, whatever the range.
        /// </summary>
        public static List<(int Dx, int Dy)> NeighboursInRange(double x, double y, uint locX, uint locY, double range)
        {
            List<(int, int)> reached = new List<(int, int)>(3);
            if (!(range > 0) || double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y))
                return reached;

            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0)
                        continue;
                    long nx = (long)locX + dx;
                    long ny = (long)locY + dy;
                    if (nx < 0 || ny < 0 || nx >= MaxLocation || ny >= MaxLocation)
                        continue;
                    double west = nx * Width, south = ny * Width;
                    double gapX = Math.Max(0.0, Math.Max(west - x, x - (west + Width)));
                    double gapY = Math.Max(0.0, Math.Max(south - y, y - (south + Width)));
                    if (Math.Sqrt(gapX * gapX + gapY * gapY) <= range)
                        reached.Add((dx, dy));
                }
            }
            return reached;
        }

        /// <summary>The grid's last region location: a region handle holds the position in metres in 32 bits.</summary>
        private const long MaxLocation = (1L << 32) / (long)Constants.RegionSize;

        /// <summary>Whether two regions are neighbours, one of the eight around the other.</summary>
        public static bool AreNeighbours(uint locX, uint locY, uint otherX, uint otherY)
        {
            long dx = (long)otherX - locX;
            long dy = (long)otherY - locY;
            return Math.Abs(dx) <= 1 && Math.Abs(dy) <= 1 && (dx != 0 || dy != 0);
        }
    }

    /// <summary>
    /// One line of chat on its way to a neighbouring region: the body of a <c>POST /chat/</c> (handoff brief 110). It carries what the speaker said and who and where the speaker was, in grid metres, and
    /// <b>no range</b>: the receiving region applies its own distances to its own avatars and listens. Read tolerantly (a member a later minor adds is ignored), strictly as to types and bounds.
    /// </summary>
    public sealed class ChatRelayMessage
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            MaxDepth = 4,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            NumberHandling = JsonNumberHandling.Strict,
        };

        /// <summary>The sending region's handle: the region the speaker is in.</summary>
        [JsonPropertyName("sender_region")]
        public required ulong SenderRegion { get; set; }

        /// <summary>The receiving region's handle: which of the regions of the process the message is for.</summary>
        [JsonPropertyName("target_region")]
        public required ulong TargetRegion { get; set; }

        /// <summary>0 whisper, 1 say, 2 shout, 3 the obsolete say.</summary>
        [JsonPropertyName("type")]
        public required int Type { get; set; }

        [JsonPropertyName("channel")]
        public required int Channel { get; set; }

        /// <summary>1 an avatar, 2 an object.</summary>
        [JsonPropertyName("source")]
        public required int Source { get; set; }

        [JsonPropertyName("name")]
        public required string Name { get; set; }

        [JsonPropertyName("id")]
        public required string Id { get; set; }

        [JsonPropertyName("owner")]
        public required string Owner { get; set; }

        /// <summary>The one it is said to; empty or null for everyone.</summary>
        [JsonPropertyName("destination")]
        public string Destination { get; set; }

        /// <summary>The speaker's position in grid metres: the sender's region location times 256, plus the position in the region.</summary>
        [JsonPropertyName("x")]
        public required double X { get; set; }

        [JsonPropertyName("y")]
        public required double Y { get; set; }

        [JsonPropertyName("z")]
        public required double Z { get; set; }

        [JsonPropertyName("text")]
        public required string Text { get; set; }

        public byte[] ToBytes()
        {
            return JsonSerializer.SerializeToUtf8Bytes(this, Options);
        }

        /// <summary>The message in a body, or null when the body is not one (not JSON, a member missing or of the wrong type, nested too deep).</summary>
        public static ChatRelayMessage Parse(string body)
        {
            try
            {
                return JsonSerializer.Deserialize<ChatRelayMessage>(body, Options);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>Why this message cannot be believed (a fixed phrase, never part of the message), or null. Nothing here looks at who sent it.</summary>
        public string Problem()
        {
            if (!ChatRelayRules.CarriesType(Type))
                return "type";
            if (Channel == ChatRelayRules.DebugChannel)
                return "channel";
            if (Source != (int)ChatSourceType.Agent && Source != (int)ChatSourceType.Object)
                return "source";
            if (Name == null || Encoding.UTF8.GetByteCount(Name) > ChatRelayRules.NameBytes)
                return "name";
            if (string.IsNullOrEmpty(Text) || Encoding.UTF8.GetByteCount(Text) > ChatRelayRules.TextBytes)
                return "text";
            if (!UUID.TryParse(Id ?? string.Empty, out _) || !UUID.TryParse(Owner ?? string.Empty, out _))
                return "id";
            if (!string.IsNullOrEmpty(Destination) && !UUID.TryParse(Destination, out _))
                return "destination";
            if (!Plausible(X) || !Plausible(Y) || !Plausible(Z))
                return "position";
            return null;
        }

        /// <summary>A number a position can be: finite, and inside the grid's span of metres (a handle holds 32 bits of metres) with room for the height.</summary>
        private static bool Plausible(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value > -1e6 && value < 4294967296.0 + 1e6;
        }

        public UUID IdKey { get { return UUID.Parse(Id); } }
        public UUID OwnerKey { get { return UUID.Parse(Owner); } }
        public UUID DestinationKey { get { return string.IsNullOrEmpty(Destination) ? UUID.Zero : UUID.Parse(Destination); } }
    }
}
