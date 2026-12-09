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
 *     * Neither the name of the OpenSimulator Project nor the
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
using System.ComponentModel;
using System.Xml;
using System.Xml.Serialization;

using LibreMetaverse;

namespace Halcyon.Framework
{
    /// <summary>
    /// Details of a Parcel of land
    /// </summary>
    public class LandData
    {
        // use only one serializer to give the runtime a chance to
        // optimize it (it won't do that if you use a new instance
        // every time)
        private static XmlSerializer serializer = new XmlSerializer(typeof(LandData));

        private Vector3 _AABBMax = new Vector3();
        private Vector3 _AABBMin = new Vector3();
        private int _area = 0;
        private uint _auctionID = 0; //Unemplemented. If set to 0, not being auctioned
        private UUID _authBuyerID = UUID.Zero; //Unemplemented. Authorized Buyer's UUID
        private ParcelCategory _category = ParcelCategory.None; //Unemplemented. Parcel's chosen category
        private int _claimDate = 0;
        private int _claimPrice = 0; //Unemplemented
        private UUID _globalID = UUID.Zero;
        private UUID _groupID = UUID.Zero;
        private int _groupPrims = 0;
        private bool _isGroupOwned = false;
        private byte[] _bitmap = new byte[512];
        private string _description = String.Empty;

        private uint _flags = (uint)ParcelFlags.AllowFly | (uint)ParcelFlags.AllowLandmark |
                                (uint)ParcelFlags.AllowAPrimitiveEntry |
                                (uint)ParcelFlags.AllowDeedToGroup |
                                (uint)ParcelFlags.CreateObjects | (uint)ParcelFlags.AllowOtherScripts |
                                (uint)ParcelFlags.SoundLocal | (uint)ParcelFlags.AllowVoiceChat;

        private byte _landingType = 2;  // Blocked = 0, LandingPoint = 1, Anywhere = 2
        private string _name = "Your Parcel";
        private ParcelStatus _status = ParcelStatus.Leased;
        private int _localID = 0;
        private byte _mediaAutoScale = 0;
        private UUID _mediaID = UUID.Zero;
        private string _mediaURL = String.Empty;
        private string _musicURL = String.Empty;
        private int _otherPrims = 0;
        private UUID _ownerID = UUID.Zero;
        private int _ownerPrims = 0;
        private List<ParcelAccessEntry> _parcelAccessList = new List<ParcelAccessEntry>();
        private float _passHours = 0;
        private int _passPrice = 0;
        private int _salePrice = 0; //Unemeplemented. Parcels price.
        private int _selectedPrims = 0;
        private int _simwideArea = 0;
        private int _simwidePrims = 0;
        private UUID _snapshotID = UUID.Zero;
        private Vector3 _userLocation = new Vector3();
        private Vector3 _userLookAt = new Vector3();
        private int _otherCleanTime = 0;
        private string _mediaType = "none/none";
        private string _mediaDescription = String.Empty;
        private int _mediaHeight = 0;
        private int _mediaWidth = 0;
        private bool _mediaLoop = false;
        private bool _obscureMusic = false;
        private bool _obscureMedia = false;
        private float _dwell = 0;
        private bool _seeAVs = true;
        private bool _anyAVSounds = true;
        private bool _groupAVSounds = true;

        /// <summary>
        /// Traffic count of parcel
        /// </summary>
        [XmlIgnore]
        public float Dwell
        {
            get
            {
                return _dwell;
            }
            set
            {
                _dwell = value;
            }
        }

        /// <summary>
        /// Whether to obscure parcel media URL
        /// </summary>
        [XmlIgnore]
        public bool ObscureMedia
        {
            get
            {
                return _obscureMedia;
            }
            set
            {
                _obscureMedia = value;
            }
        }

        /// <summary>
        /// Whether to obscure parcel music URL
        /// </summary>
        [XmlIgnore]
        public bool ObscureMusic
        {
            get
            {
                return _obscureMusic;
            }
            set
            {
                _obscureMusic = value;
            }
        }

        /// <summary>
        /// Whether to loop parcel media
        /// </summary>
        [XmlIgnore]
        public bool MediaLoop
        {
            get
            {
                return _mediaLoop;
            }
            set
            {
                _mediaLoop = value;
            }
        }

        /// <summary>
        /// Height of parcel media render
        /// </summary>
        [XmlIgnore]
        public int MediaHeight
        {
            get
            {
                return _mediaHeight;
            }
            set
            {
                _mediaHeight = value;
            }
        }

        /// <summary>
        /// Width of parcel media render
        /// </summary>
        [XmlIgnore]
        public int MediaWidth
        {
            get
            {
                return _mediaWidth;
            }
            set
            {
                _mediaWidth = value;
            }
        }

        /// <summary>
        /// Upper corner of the AABB for the parcel
        /// </summary>
        [XmlIgnore]
        public Vector3 AABBMax
        {
            get
            {
                return _AABBMax;
            }
            set
            {
                _AABBMax = value;
            }
        }
        /// <summary>
        /// Lower corner of the AABB for the parcel
        /// </summary>
        [XmlIgnore]
        public Vector3 AABBMin
        {
            get
            {
                return _AABBMin;
            }
            set
            {
                _AABBMin = value;
            }
        }

        /// <summary>
        /// Area in meters^2 the parcel contains
        /// </summary>
        public int Area
        {
            get
            {
                return _area;
            }
            set
            {
                _area = value;
            }
        }

        /// <summary>
        /// ID of auction (3rd Party Integration) when parcel is being auctioned
        /// </summary>
        public uint AuctionID
        {
            get
            {
                return _auctionID;
            }
            set
            {
                _auctionID = value;
            }
        }

        /// <summary>
        /// UUID of authorized buyer of parcel.  This is UUID.Zero if anyone can buy it.
        /// </summary>
        public UUID AuthBuyerID
        {
            get
            {
                return _authBuyerID;
            }
            set
            {
                _authBuyerID = value;
            }
        }

        /// <summary>
        /// Category of parcel.  Used for classifying the parcel in classified listings
        /// </summary>
        public ParcelCategory Category
        {
            get
            {
                return _category;
            }
            set
            {
                _category = value;
            }
        }

        /// <summary>
        /// Date that the current owner purchased or claimed the parcel
        /// </summary>
        public int ClaimDate
        {
            get
            {
                return _claimDate;
            }
            set
            {
                _claimDate = value;
            }
        }

        /// <summary>
        /// The last price that the parcel was sold at
        /// </summary>
        public int ClaimPrice
        {
            get
            {
                return _claimPrice;
            }
            set
            {
                _claimPrice = value;
            }
        }

        /// <summary>
        /// Global ID for the parcel.  (3rd Party Integration)
        /// </summary>
        public UUID GlobalID
        {
            get
            {
                return _globalID;
            }
            set
            {
                _globalID = value;
            }
        }

        /// <summary>
        /// Unique ID of the Group that owns
        /// </summary>
        public UUID GroupID
        {
            get
            {
                return _groupID;
            }
            set
            {
                _groupID = value;
            }
        }

        public int GroupPrims {
            get {
                return _groupPrims;
            }
            set {
                _groupPrims = value;
            }
        }

        /// <summary>
        /// Returns true if the Land Parcel is owned by a group
        /// </summary>
        public bool IsGroupOwned
        {
            get
            {
                return _isGroupOwned;
            }
            set
            {
                _isGroupOwned = value;
            }
        }

        /// <summary>
        /// jp2 data for the image representative of the parcel in the parcel dialog
        /// </summary>
        public byte[] Bitmap
        {
            get
            {
                return _bitmap;
            }
            set
            {
                _bitmap = value;
            }
        }

        /// <summary>
        /// Parcel Description
        /// </summary>
        public string Description
        {
            get
            {
                return _description;
            }
            set
            {
                _description = value;
            }
        }

        /// <summary>
        /// Parcel settings.  Access flags, Fly, NoPush, Voice, Scripts allowed, etc.  ParcelFlags
        /// </summary>
        public uint Flags
        {
            get
            {
                return _flags;
            }
            set
            {
                _flags = value;
            }
        }

        /// <summary>
        /// Determines if people are able to teleport where they please on the parcel or if they 
        /// get constrainted to a specific point on teleport within the parcel
        /// </summary>
        public byte LandingType
        {
            get
            {
                return _landingType;
            }
            set
            {
                _landingType = value;
            }
        }

        /// <summary>
        /// Parcel Name
        /// </summary>
        public string Name
        {
            get
            {
                return _name;
            }
            set
            {
                _name = value;
            }
        }

        /// <summary>
        /// Status of Parcel, Leased, Abandoned, For Sale
        /// </summary>
        public ParcelStatus Status
        {
            get
            {
                return _status;
            }
            set
            {
                _status = value;
            }
        }

        /// <summary>
        /// Internal ID of the parcel.  Sometimes the client will try to use this value
        /// </summary>
        public int LocalID
        {
            get
            {
                return _localID;
            }
            set
            {
                _localID = value;
            }
        }

        /// <summary>
        /// Determines if we scale the media based on the surface it's on
        /// </summary>
        public byte MediaAutoScale
        {
            get
            {
                return _mediaAutoScale;
            }
            set
            {
                _mediaAutoScale = value;
            }
        }

        /// <summary>
        /// Texture Guid to replace with the output of the media stream
        /// </summary>
        public UUID MediaID
        {
            get
            {
                return _mediaID;
            }
            set
            {
                _mediaID = value;
            }
        }

        /// <summary>
        /// URL to the media file to display
        /// </summary>
        public string MediaURL
        {
            get
            {
                return _mediaURL;
            }
            set
            {
                _mediaURL = value;
            }
        }

        public string MediaType
        {
            get
            {
                return _mediaType;
            }
            set
            {
                _mediaType = value;
            }
        }

        /// <summary>
        /// URL to the shoutcast music stream to play on the parcel
        /// </summary>
        public string MusicURL
        {
            get
            {
                return _musicURL;
            }
            set
            {
                _musicURL = value;
            }
        }

        public int OtherPrims {
            get {
                return _otherPrims;
            }
            set {
                _otherPrims = value;
            }
        }

        /// <summary>
        /// Owner Avatar or Group of the parcel.  Naturally, all land masses must be
        /// owned by someone
        /// </summary>
        public UUID OwnerID
        {
            get
            {
                return _ownerID;
            }
            set
            {
                _ownerID = value;
            }
        }

        public int OwnerPrims {
            get {
                return _ownerPrims;
            }
            set {
                _ownerPrims = value;
            }
        }

        /// <summary>
        /// List of access data for the parcel.  User data, some bitflags, and a time
        /// </summary>
        public List<ParcelAccessEntry> ParcelAccessList
        {
            get
            {
                return _parcelAccessList;
            }
            set
            {
                _parcelAccessList = value;
            }
        }

        #region The pass list and the ban list (handoff brief 123 item L1)

        // ParcelAccessEntry (LibreMetaverse) is a struct with no Equals of its own, so List.Contains, Remove and IndexOf compare the agent, the time and the kind together: a probe with the default time never
        // finds an entry that has a time. An entry is found by its agent and its kind, here and only here (ParcelAccessListGuardTests holds the source to it), and its time says only when it stops counting.
        // The time is the moment the entry expires, UTC, or the default (no time) for an entry that does not: what a viewer sets, and what a script sets with hours of zero. The mutators change this object in place:
        // a parcel's list is changed through LandObject.ChangeAccessList, on a copy handed to the land channel's update, so that it is stored, sent and pushed as a viewer's edit is.

        /// <summary>The most hours a pass is given for: the wiki, llAddToLandPassList, "Any value greater than 144 will be silently reduced to 144".</summary>
        public const float MaxPassHours = 144f;

        /// <summary>
        /// The most hours a ban is given for, 8760 (a year). The wiki (llAddToLandBanList) names no limit: this is a decision of brief 123 item L1. A script's hours above it, and a viewer's time further off than it, are held to it
        /// (the ban is not made for good); hours of zero are for good.
        /// </summary>
        public const float MaxBanHours = 8760f;

        /// <summary>
        /// How many seconds behind this clock a time that a viewer sends may be and still count as a timed entry: a viewer's clock may run a little behind, so a "ban for N hours" it sets for a very short N arrives already
        /// at, or a moment past, now. Such a time is the shortest timed entry (<see cref="MinTimedHours"/>) and not a refusal; one further back than this has already expired and the entry is not added. A decision of brief 123 item L1.
        /// </summary>
        public const int AccessClockSkewSeconds = 10;

        /// <summary>The smallest number of hours that is a time: the wiki, llAddToLandBanList, "The smallest value that hours will accept is 0.01; anything smaller will be seen as 0". Zero is for good.</summary>
        public const float MinTimedHours = 0.01f;

        /// <summary>Whether the entry has a time and it has passed. An entry with no time (the default) never expires.</summary>
        public static bool IsExpired(ParcelAccessEntry entry, DateTime nowUtc)
        {
            return entry.Time.Ticks != 0 && AccessExpiryUtc(entry) <= nowUtc;
        }

        /// <summary>The moment the entry expires, UTC, or the default when it has no time. A time of unspecified kind is UTC (what a stored one is).</summary>
        public static DateTime AccessExpiryUtc(ParcelAccessEntry entry)
        {
            DateTime time = entry.Time;
            if (time.Ticks == 0)
                return default(DateTime);
            return time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);
        }

        /// <summary>
        /// When an entry that a script adds for <paramref name="hours"/> expires, or the default (for good). Zero, a number smaller than <see cref="MinTimedHours"/> (a negative one, and not-a-number) is for good; a pass is
        /// held to <see cref="MaxPassHours"/> and a ban to <see cref="MaxBanHours"/>.
        /// </summary>
        public static DateTime AccessExpiryFor(AccessList list, float hours, DateTime nowUtc)
        {
            if (float.IsNaN(hours) || hours < MinTimedHours)
                return default(DateTime);

            double capped = Math.Min(hours, list == AccessList.Access ? MaxPassHours : MaxBanHours);
            return DateTime.SpecifyKind(nowUtc.AddTicks((long)(capped * TimeSpan.TicksPerHour)), DateTimeKind.Utc);
        }

        /// <summary>Whether the agent is on the list (pass or ban) now: an entry for the agent and the list that has not expired.</summary>
        public bool IsOnAccessList(UUID agent, AccessList list)
        {
            return IsOnAccessList(agent, list, DateTime.UtcNow);
        }

        public bool IsOnAccessList(UUID agent, AccessList list, DateTime nowUtc)
        {
            List<ParcelAccessEntry> entries = _parcelAccessList;
            for (int i = 0; i < entries.Count; i++)
            {
                ParcelAccessEntry entry = entries[i];
                if (entry.AgentID == agent && entry.Flags == list && !IsExpired(entry, nowUtc))
                    return true;
            }
            return false;
        }

        /// <summary>The entries of the list that have not expired, in the order they are held.</summary>
        public List<ParcelAccessEntry> LiveAccessEntries(AccessList list, DateTime nowUtc)
        {
            List<ParcelAccessEntry> live = new List<ParcelAccessEntry>();
            foreach (ParcelAccessEntry entry in _parcelAccessList)
            {
                if (entry.Flags == list && !IsExpired(entry, nowUtc))
                    live.Add(entry);
            }
            return live;
        }

        /// <summary>Puts the agent on the list until <paramref name="expiresUtc"/> (the default: for good), in place of any entry the agent has on it: one entry for an agent and a list.</summary>
        public void SetAccessEntry(UUID agent, AccessList list, DateTime expiresUtc)
        {
            _parcelAccessList.RemoveAll(e => e.AgentID == agent && e.Flags == list);
            _parcelAccessList.Add(new ParcelAccessEntry { AgentID = agent, Flags = list, Time = expiresUtc });
        }

        /// <summary>Takes the agent off the list, whatever the entry's time. True if there was an entry.</summary>
        public bool RemoveAccessEntry(UUID agent, AccessList list)
        {
            return _parcelAccessList.RemoveAll(e => e.AgentID == agent && e.Flags == list) > 0;
        }

        /// <summary>Empties the list. The number of entries removed.</summary>
        public int RemoveAccessEntries(AccessList list)
        {
            return _parcelAccessList.RemoveAll(e => e.Flags == list);
        }

        /// <summary>Takes off the entries that have expired, of both lists. The number removed.</summary>
        public int RemoveExpiredAccessEntries(DateTime nowUtc)
        {
            return _parcelAccessList.RemoveAll(e => IsExpired(e, nowUtc));
        }

        /// <summary>The moment a viewer's time names (an entry's Time on the wire: seconds since 1970, UTC), or the default for 0, which is no time. A negative number is no time.</summary>
        public static DateTime AccessTimeFromWire(int seconds)
        {
            return seconds <= 0 ? default(DateTime) : DateTime.UnixEpoch.AddSeconds(seconds);
        }

        /// <summary>The time of an entry as it is sent to a viewer: seconds since 1970 of the moment it expires, 0 for an entry that does not (never 0 for one that does, and held to what 32 bits hold).</summary>
        public static int AccessTimeToWire(ParcelAccessEntry entry)
        {
            if (entry.Time.Ticks == 0)
                return 0;

            long seconds = (long)(AccessExpiryUtc(entry) - DateTime.UnixEpoch).TotalSeconds;
            return (int)Math.Max(1L, Math.Min(seconds, int.MaxValue));
        }

        /// <summary>
        /// What a viewer's update of one list does: the list is the agents it sent, each with the time it sent for it (the entry's Time, 0 or the default for none). Only the pass list and the ban list can be set.
        /// <list type="bullet">
        /// <item>An agent that is on the list now (an entry that has not expired) keeps its entry, and so its time, unless the viewer sends a different time that is still ahead: that is the owner editing it, and it wins.
        /// A time of none, or one that has passed, keeps the stored entry.</item>
        /// <item>An agent that is not on it is added: with the time the viewer sent as the moment it expires (held to <see cref="MaxBanHours"/> or <see cref="MaxPassHours"/> from now), or for good when the viewer sent none.
        /// A time that has passed by more than <see cref="AccessClockSkewSeconds"/> is an entry that has already expired and is not added; one that has passed by no more is the shortest timed entry (<see cref="MinTimedHours"/>).</item>
        /// <item>The agents the viewer left out are off the list.</item>
        /// </list>
        /// </summary>
        public void ReplaceAccessList(AccessList list, IEnumerable<ParcelAccessEntry> sent, DateTime nowUtc)
        {
            if (list != AccessList.Access && list != AccessList.Ban)
                return;

            DateTime latest = nowUtc.AddHours(list == AccessList.Access ? MaxPassHours : MaxBanHours);
            List<ParcelAccessEntry> kept = new List<ParcelAccessEntry>();
            foreach (ParcelAccessEntry given in sent)
            {
                UUID agent = given.AgentID;
                if (kept.Exists(e => e.AgentID == agent))
                    continue;

                DateTime time = AccessExpiryUtc(given);
                bool timed = time.Ticks != 0;
                int at = _parcelAccessList.FindIndex(e => e.AgentID == agent && e.Flags == list && !IsExpired(e, nowUtc));

                if (at >= 0)
                {
                    ParcelAccessEntry stored = _parcelAccessList[at];
                    // the viewer echoes a stored time in whole seconds: the same second is the same time
                    if (timed && time > nowUtc && AccessTimeToWire(given) != AccessTimeToWire(stored))
                        stored.Time = time < latest ? time : latest;
                    kept.Add(stored);
                    continue;
                }

                if (!timed)
                {
                    kept.Add(new ParcelAccessEntry { AgentID = agent, Flags = list });
                    continue;
                }

                if (time <= nowUtc)
                {
                    if (nowUtc - time > TimeSpan.FromSeconds(AccessClockSkewSeconds))
                        continue;
                    time = nowUtc.AddHours(MinTimedHours);
                }
                kept.Add(new ParcelAccessEntry { AgentID = agent, Flags = list, Time = time < latest ? time : latest });
            }

            _parcelAccessList.RemoveAll(e => e.Flags == list);
            _parcelAccessList.AddRange(kept);
        }

        #endregion

        /// <summary>
        /// How long in hours a Pass to the parcel is given
        /// </summary>
        public float PassHours
        {
            get
            {
                return _passHours;
            }
            set
            {
                _passHours = value;
            }
        }

        /// <summary>
        /// Price to purchase a Pass to a restricted parcel
        /// </summary>
        public int PassPrice
        {
            get
            {
                return _passPrice;
            }
            set
            {
                _passPrice = value;
            }
        }

        /// <summary>
        /// When the parcel is being sold, this is the price to purchase the parcel
        /// </summary>
        public int SalePrice
        {
            get
            {
                return _salePrice;
            }
            set
            {
                _salePrice = value;
            }
        }

        public int SelectedPrims {
            get {
                return _selectedPrims;
            }
            set {
                _selectedPrims = value;
            }
        }

        /// <summary>
        /// Number of meters^2 in the Simulator
        /// </summary>
        [XmlIgnore]
        public int SimwideArea
        {
            get
            {
                return _simwideArea;
            }
            set
            {
                _simwideArea = value;
            }
        }

        /// <summary>
        /// Number of SceneObjectPart in the Simulator
        /// </summary>
        [XmlIgnore]
        public int SimwidePrims
        {
            get
            {
                return _simwidePrims;
            }
            set
            {
                _simwidePrims = value;
            }
        }

        /// <summary>
        /// ID of the snapshot used in the client parcel dialog of the parcel
        /// </summary>
        public UUID SnapshotID
        {
            get
            {
                return _snapshotID;
            }
            set
            {
                _snapshotID = value;
            }
        }

        /// <summary>
        /// When teleporting is restricted to a certain point, this is the location 
        /// that the user will be redirected to
        /// </summary>
        [XmlIgnore]
        public Vector3 UserLocation
        {
            get
            {
                return _userLocation;
            }
            set
            {
                _userLocation = value;
            }
        }

        [XmlElement("UserLocation")]
        public XmlVector3 XmlUserLocation
        {
            get { return UserLocation; }
            set { UserLocation = value; }
        }

        /// <summary>
        /// When teleporting is restricted to a certain point, this is the rotation 
        /// that the user will be positioned
        /// </summary>
        [XmlIgnore]
        public Vector3 UserLookAt
        {
            get
            {
                return _userLookAt;
            }
            set
            {
                _userLookAt = value;
            }
        }

        [XmlElement("UserLookAt")]
        public XmlVector3 XmlUserLookAt
        {
            get { return UserLookAt; }
            set { UserLookAt = value; }
        }

        /// <summary>
        /// Autoreturn number of minutes to return SceneObjectGroup that are owned by someone who doesn't own 
        /// the parcel and isn't set to the same 'group' as the parcel.
        /// </summary>
        public int OtherCleanTime
        {
            get
            {
                return _otherCleanTime;
            }
            set
            {
                _otherCleanTime = value;
            }
        }

        /// <summary>
        /// parcel media description
        /// </summary>
        public string MediaDescription
        {
            get
            {
                return _mediaDescription;
            }
            set
            {
                _mediaDescription = value;
            }
        }

        /// <summary>
        /// "Avatars on other parcels can see and chat with avatars on this parcel" (About Land, Options). Off, avatars on this parcel and avatars on other parcels do not hear each other's chat. On for a new
        /// parcel, as every parcel has always behaved. Kept in the region database's <c>parcel_privacy</c> table (a row only for a parcel with a setting off), not in the <c>land</c> row; in the XML form of
        /// a parcel only when off, so an open parcel writes the XML it always wrote and an XML without the element reads as on.
        /// </summary>
        [DefaultValue(true)]
        public bool SeeAVs
        {
            get { return _seeAVs; }
            set { _seeAVs = value; }
        }

        /// <summary>"Allow avatar sounds: everyone" (About Land, Sound): off, sounds avatars outside the parcel make do not play for avatars on it. Stored like <see cref="SeeAVs"/>.</summary>
        [DefaultValue(true)]
        public bool AnyAVSounds
        {
            get { return _anyAVSounds; }
            set { _anyAVSounds = value; }
        }

        /// <summary>"Allow avatar sounds: group" (About Land, Sound): the same for members of the parcel's group. Stored like <see cref="SeeAVs"/>.</summary>
        [DefaultValue(true)]
        public bool GroupAVSounds
        {
            get { return _groupAVSounds; }
            set { _groupAVSounds = value; }
        }

        public LandData()
        {
            _globalID = UUID.Random();
        }

        public void UpdateForcedAutoReturn(int maxAutoReturn)
        {
            if (maxAutoReturn != 0)
                if ((OtherCleanTime == 0) || (OtherCleanTime > maxAutoReturn))
                    OtherCleanTime = maxAutoReturn;
        }

        /// <summary>
        /// Make a new copy of the land data
        /// </summary>
        /// <returns></returns>
        public LandData Copy()
        {
            LandData landData = new LandData();

            landData._AABBMax = _AABBMax;
            landData._AABBMin = _AABBMin;
            landData._area = _area;
            landData._auctionID = _auctionID;
            landData._authBuyerID = _authBuyerID;
            landData._category = _category;
            landData._claimDate = _claimDate;
            landData._claimPrice = _claimPrice;
            landData._globalID = _globalID;
            landData._groupID = _groupID;
            landData._groupPrims = _groupPrims;
            landData._otherPrims = _otherPrims;
            landData._ownerPrims = _ownerPrims;
            landData._selectedPrims = _selectedPrims;
            landData._isGroupOwned = _isGroupOwned;
            landData._localID = _localID;
            landData._landingType = _landingType;
            landData._mediaAutoScale = _mediaAutoScale;
            landData._mediaID = _mediaID;
            landData._mediaURL = _mediaURL;
            landData._musicURL = _musicURL;
            landData._ownerID = _ownerID;
            landData._bitmap = (byte[]) _bitmap.Clone();
            landData._description = _description;
            landData._flags = _flags;
            landData._name = _name;
            landData._status = _status;
            landData._passHours = _passHours;
            landData._passPrice = _passPrice;
            landData._salePrice = _salePrice;
            landData._snapshotID = _snapshotID;
            landData._userLocation = _userLocation;
            landData._userLookAt = _userLookAt;
            landData._otherCleanTime = _otherCleanTime;
            landData._mediaType = _mediaType;
            landData._mediaDescription = _mediaDescription;
            landData._mediaWidth = _mediaWidth;
            landData._mediaHeight = _mediaHeight;
            landData._mediaLoop = _mediaLoop;
            landData._obscureMusic = _obscureMusic;
            landData._obscureMedia = _obscureMedia;
            landData._simwideArea = _simwideArea;
            landData._simwidePrims = _simwidePrims;
            landData._dwell = _dwell;
            landData._seeAVs = _seeAVs;
            landData._anyAVSounds = _anyAVSounds;
            landData._groupAVSounds = _groupAVSounds;

            landData._parcelAccessList.Clear();
            foreach (ParcelAccessEntry entry in _parcelAccessList)
            {
                ParcelAccessEntry newEntry = new ParcelAccessEntry();
                newEntry.AgentID = entry.AgentID;
                newEntry.Flags = entry.Flags;
                newEntry.Time = entry.Time;

                landData._parcelAccessList.Add(newEntry);
            }

            return landData;
        }

        public void ToXml(XmlWriter xmlWriter)
        {
            serializer.Serialize(xmlWriter, this);
        }

        /// <summary>
        /// Restore a LandData object from the serialized xml representation.
        /// </summary>
        /// <param name="xmlReader"></param>
        /// <returns></returns>
        public static LandData FromXml(XmlReader xmlReader)
        {
            LandData land = (LandData)serializer.Deserialize(xmlReader);

            return land;
        }

        public void ClearSaleInfo()
        {
            this.SalePrice = 0;
            this.AuthBuyerID = UUID.Zero;
            this.Flags &= ~(uint) (ParcelFlags.ForSale | ParcelFlags.ForSaleObjects | ParcelFlags.SellParcelObjects);
        }

    }
}
