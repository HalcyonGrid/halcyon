using System;
using System.Collections.Generic;
using System.IO;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>The snapshot as the message that travels, and the comparison that decides whether a change is a change (ADR 0050 point 4, handoff brief 63d-c stage C3).</summary>
    public sealed partial class AccessSnapshot
    {
        private const int IdBytes = 16;

        /// <summary>The same snapshot with another sequence number (the snapshot itself is never changed: the arrays are shared, and nobody writes to them).</summary>
        public AccessSnapshot WithSequence(long sequence)
        {
            return new AccessSnapshot
            {
                RegionHandle = RegionHandle,
                StartedUtcTicks = StartedUtcTicks,
                Sequence = sequence,
                FacingX = FacingX,
                FacingY = FacingY,
                BandX = BandX,
                BandY = BandY,
                BandWidth = BandWidth,
                BandHeight = BandHeight,
                Region = Region,
                Parcels = Parcels,
                CellParcel = CellParcel,
                CellGround = CellGround,
            };
        }

        /// <summary>
        /// Whether <paramref name="other"/> says the same of the land as this does, at <paramref name="nowUtc"/>: the same region rules, band, parcels, cells and ground, whatever their version. An entry of this snapshot that has run out
        /// by <paramref name="nowUtc"/> is taken as absent, as the holder takes it: an entry that merely expires is not a change (a push is due when one is added or removed, not when the clock passes its time).
        /// </summary>
        public bool SameContentAs(AccessSnapshot other, DateTime nowUtc)
        {
            if (other == null || RegionHandle != other.RegionHandle || FacingX != other.FacingX || FacingY != other.FacingY
                || BandX != other.BandX || BandY != other.BandY || BandWidth != other.BandWidth || BandHeight != other.BandHeight
                || Parcels.Length != other.Parcels.Length || !Region.SameAs(other.Region) || !SameCells(other))
                return false;

            for (int i = 0; i < Parcels.Length; i++)
            {
                AccessParcel a = Parcels[i], b = other.Parcels[i];
                if (a.Owner != b.Owner || a.Group != b.Group || a.IsGroupOwned != b.IsGroupOwned || a.UseAccessList != b.UseAccessList || a.UseAccessGroup != b.UseAccessGroup
                    || !SameEntries(a.Access, b.Access, nowUtc) || !SameEntries(a.Bans, b.Bans, nowUtc))
                    return false;
            }
            return true;
        }

        private bool SameCells(AccessSnapshot other)
        {
            if (CellParcel.Length != other.CellParcel.Length || CellGround.Length != other.CellGround.Length)
                return false;
            for (int i = 0; i < CellParcel.Length; i++)
            {
                if (CellParcel[i] != other.CellParcel[i])
                    return false;
            }
            for (int i = 0; i < CellGround.Length; i++)
            {
                if (CellGround[i] != other.CellGround[i])
                    return false;
            }
            return true;
        }

        /// <summary>The entries that count at <paramref name="nowUtc"/> in each list, in order, are the same.</summary>
        private static bool SameEntries(AccessCopyEntry[] older, AccessCopyEntry[] newer, DateTime nowUtc)
        {
            int i = 0, j = 0;
            while (true)
            {
                while (i < older.Length && !older[i].Counts(nowUtc))
                    i++;
                while (j < newer.Length && !newer[j].Counts(nowUtc))
                    j++;
                if (i >= older.Length || j >= newer.Length)
                    return i >= older.Length && j >= newer.Length;
                if (older[i].Agent != newer[j].Agent || older[i].ExpiresTicks != newer[j].ExpiresTicks)
                    return false;
                i++;
                j++;
            }
        }

        // ---- the message

        /// <summary>The snapshot as a message.</summary>
        public AccessCopyMessage ToMessage()
        {
            AccessCopyMessage message = new AccessCopyMessage
            {
                RegionHandle = RegionHandle,
                StartedUtcTicks = StartedUtcTicks,
                Sequence = Sequence,
                FacingX = FacingX,
                FacingY = FacingY,
                BandX = BandX,
                BandY = BandY,
                BandWidth = BandWidth,
                BandHeight = BandHeight,
                Region = new AccessRegionRulesMessage
                {
                    StrictAccessControlOff = !Region.StrictAccessControl,
                    BypassPermissions = Region.BypassPermissions,
                    ProductAccess = (int)Region.ProductAccess,
                    PublicAccess = Region.PublicAccess,
                    EstateOwner = Region.EstateOwner.Guid,
                    MasterAvatar = Region.MasterAvatar.Guid,
                    EstateOwnerPartner = Region.EstateOwnerPartner.Guid,
                    EstateManagers = PackIds(Region.EstateManagers),
                    EstateAccess = PackIds(Region.EstateAccess),
                    EstateGroups = PackIds(Region.EstateGroups),
                    EstateBans = PackIds(Region.EstateBans),
                    Blacklist = PackIds(Region.Blacklist),
                },
                Parcels = new List<AccessParcelMessage>(Parcels.Length),
                CellParcel = new int[CellParcel.Length],
                CellGround = (float[])CellGround.Clone(),
            };

            foreach (AccessParcel parcel in Parcels)
            {
                message.Parcels.Add(new AccessParcelMessage
                {
                    Owner = parcel.Owner.Guid,
                    Group = parcel.Group.Guid,
                    IsGroupOwned = parcel.IsGroupOwned,
                    UseAccessList = parcel.UseAccessList,
                    UseAccessGroup = parcel.UseAccessGroup,
                    AccessAgents = PackAgents(parcel.Access),
                    AccessExpires = PackExpires(parcel.Access),
                    BanAgents = PackAgents(parcel.Bans),
                    BanExpires = PackExpires(parcel.Bans),
                });
            }
            for (int i = 0; i < CellParcel.Length; i++)
                message.CellParcel[i] = CellParcel[i];
            return message;
        }

        /// <summary>
        /// The snapshot a message carries, or false and what is wrong with it (never an id from it). A message no sound sender writes is read as no snapshot at all: a facing that is no neighbour, a band that is not the
        /// band of that facing at a depth, cells that name a parcel that is not there, a ground that is not a number, a list that is not whole ids. The copy answers by indexing these, so none of it is trusted.
        /// </summary>
        public static bool TryFromMessage(AccessCopyMessage message, out AccessSnapshot snapshot, out string problem)
        {
            snapshot = null;
            problem = null;
            if (message == null || message.Region == null)
            {
                problem = "no rules";
                return false;
            }
            if (message.FacingX < -1 || message.FacingX > 1 || message.FacingY < -1 || message.FacingY > 1 || (message.FacingX == 0 && message.FacingY == 0))
            {
                problem = "facing";
                return false;
            }

            int depth = message.FacingX != 0 ? message.BandWidth : message.BandHeight;
            if (depth < 1 || depth > RideAlong.CellsPerSide)
            {
                problem = "band";
                return false;
            }
            BandFor(message.FacingX, message.FacingY, depth, out int bandX, out int bandY, out int width, out int height);
            if (message.BandX != bandX || message.BandY != bandY || message.BandWidth != width || message.BandHeight != height)
            {
                problem = "band";
                return false;
            }

            int cells = width * height;
            short[] cellParcel = new short[cells];
            float[] cellGround = new float[cells];
            int[] sentParcels = message.CellParcel ?? Array.Empty<int>();
            float[] sentGround = message.CellGround ?? Array.Empty<float>();
            int parcelCount = message.Parcels?.Count ?? 0;
            if (sentParcels.Length != cells || sentGround.Length != cells || parcelCount > cells)
            {
                problem = "cells";
                return false;
            }
            for (int i = 0; i < cells; i++)
            {
                if (sentParcels[i] < -1 || sentParcels[i] >= parcelCount || float.IsNaN(sentGround[i]) || float.IsInfinity(sentGround[i]))
                {
                    problem = "cells";
                    return false;
                }
                cellParcel[i] = (short)sentParcels[i];
                cellGround[i] = sentGround[i];
            }

            AccessRegionRulesMessage rules = message.Region;
            if (rules.ProductAccess < 0 || rules.ProductAccess > (int)ProductAccessUse.PlusOnly)
            {
                problem = "product access";
                return false;
            }
            if (!TryUnpackIds(rules.EstateManagers, out UUID[] managers) || !TryUnpackIds(rules.EstateAccess, out UUID[] access) || !TryUnpackIds(rules.EstateGroups, out UUID[] groups)
                || !TryUnpackIds(rules.EstateBans, out UUID[] bans) || !TryUnpackIds(rules.Blacklist, out UUID[] blacklist))
            {
                problem = "ids";
                return false;
            }

            AccessParcel[] parcels = new AccessParcel[parcelCount];
            for (int i = 0; i < parcelCount; i++)
            {
                AccessParcelMessage sent = message.Parcels[i];
                if (sent == null || !TryUnpackEntries(sent.AccessAgents, sent.AccessExpires, out AccessCopyEntry[] passList) || !TryUnpackEntries(sent.BanAgents, sent.BanExpires, out AccessCopyEntry[] banList))
                {
                    problem = "entries";
                    return false;
                }
                parcels[i] = new AccessParcel
                {
                    Owner = new UUID(sent.Owner),
                    Group = new UUID(sent.Group),
                    IsGroupOwned = sent.IsGroupOwned,
                    UseAccessList = sent.UseAccessList,
                    UseAccessGroup = sent.UseAccessGroup,
                    Access = passList,
                    Bans = banList,
                };
            }

            snapshot = new AccessSnapshot
            {
                RegionHandle = message.RegionHandle,
                StartedUtcTicks = message.StartedUtcTicks,
                Sequence = message.Sequence,
                FacingX = message.FacingX,
                FacingY = message.FacingY,
                BandX = bandX,
                BandY = bandY,
                BandWidth = width,
                BandHeight = height,
                Region = new AccessRegionRules
                {
                    StrictAccessControl = !rules.StrictAccessControlOff,
                    BypassPermissions = rules.BypassPermissions,
                    ProductAccess = (ProductAccessUse)rules.ProductAccess,
                    PublicAccess = rules.PublicAccess,
                    EstateOwner = new UUID(rules.EstateOwner),
                    MasterAvatar = new UUID(rules.MasterAvatar),
                    EstateOwnerPartner = new UUID(rules.EstateOwnerPartner),
                    EstateManagers = managers,
                    EstateAccess = access,
                    EstateGroups = groups,
                    EstateBans = bans,
                    Blacklist = blacklist,
                },
                Parcels = parcels,
                CellParcel = cellParcel,
                CellGround = cellGround,
            };
            return true;
        }

        private static byte[] PackIds(UUID[] ids)
        {
            byte[] bytes = new byte[ids.Length * IdBytes];
            for (int i = 0; i < ids.Length; i++)
                ids[i].ToBytes(bytes, i * IdBytes);
            return bytes;
        }

        private static byte[] PackAgents(AccessCopyEntry[] entries)
        {
            byte[] bytes = new byte[entries.Length * IdBytes];
            for (int i = 0; i < entries.Length; i++)
                entries[i].Agent.ToBytes(bytes, i * IdBytes);
            return bytes;
        }

        private static long[] PackExpires(AccessCopyEntry[] entries)
        {
            long[] times = new long[entries.Length];
            for (int i = 0; i < entries.Length; i++)
                times[i] = entries[i].ExpiresTicks;
            return times;
        }

        private static bool TryUnpackIds(byte[] bytes, out UUID[] ids)
        {
            bytes = bytes ?? Array.Empty<byte>();
            ids = null;
            if (bytes.Length % IdBytes != 0)
                return false;
            ids = new UUID[bytes.Length / IdBytes];
            for (int i = 0; i < ids.Length; i++)
                ids[i] = new UUID(bytes, i * IdBytes);
            return true;
        }

        private static bool TryUnpackEntries(byte[] agents, long[] times, out AccessCopyEntry[] entries)
        {
            times = times ?? Array.Empty<long>();
            entries = null;
            if (!TryUnpackIds(agents, out UUID[] ids) || ids.Length != times.Length)
                return false;
            entries = new AccessCopyEntry[ids.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                if (times[i] < 0)
                {
                    entries = null;
                    return false;
                }
                entries[i] = new AccessCopyEntry(ids[i], times[i]);
            }
            return true;
        }
    }

    /// <summary>The message as bytes: protobuf, as every message between regions that is not an object or an avatar.</summary>
    public static class AccessCopyWire
    {
        public static byte[] Write(AccessSnapshot snapshot)
        {
            return Write(snapshot.ToMessage());
        }

        public static byte[] Write(AccessCopyMessage message)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, message);
                return stream.ToArray();
            }
        }

        /// <summary>The snapshot the bytes carry, or false and what is wrong (never an id from it).</summary>
        public static bool TryRead(byte[] bytes, out AccessSnapshot snapshot, out string problem)
        {
            snapshot = null;
            AccessCopyMessage message;
            try
            {
                using (MemoryStream stream = new MemoryStream(bytes))
                    message = ProtoBuf.Serializer.Deserialize<AccessCopyMessage>(stream);
            }
            catch (Exception e) when (e is ProtoBuf.ProtoException || e is InvalidOperationException || e is EndOfStreamException || e is ArgumentException || e is OverflowException)
            {
                problem = "not a message";
                return false;
            }
            return AccessSnapshot.TryFromMessage(message, out snapshot, out problem);
        }
    }
}
