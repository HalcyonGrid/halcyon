// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What was wrong with a stored linkset data buffer. <see cref="None"/> means it was accepted; every other value is the one defined failure of <see cref="LinksetData.TryRead"/>.</summary>
    public enum LinksetStoreError
    {
        None = 0,
        /// <summary>More than <see cref="LinksetData.MaxEncodedBytes"/> bytes (refused unread).</summary>
        TooLong,
        /// <summary>The first byte is not the one format version (1).</summary>
        BadVersion,
        /// <summary>A version byte and nothing after it: an empty store is written as no bytes at all, so this is not a store Halcyon writes.</summary>
        NoPairs,
        /// <summary>A length that is not a minimal varint of at most 3 bytes.</summary>
        BadVarint,
        /// <summary>A length or a check that runs past the end of the buffer.</summary>
        Truncated,
        EmptyName,
        EmptyValue,
        BadUtf8,
        /// <summary>The names are not strictly ascending (an unordered or a repeated name).</summary>
        NotAscending,
        /// <summary>The pairs cost more than <see cref="LinksetData.MaxCost"/>.</summary>
        TooLarge,
    }

    /// <summary>The <c>linkset_data</c> event a change raises: <see cref="Raised"/> is false when nothing changed (or the call failed) and no event is due.</summary>
    public readonly struct LinksetEvent
    {
        public LinksetEvent(int action, string name, string value)
        {
            Raised = true;
            Action = action;
            Name = name;
            Value = value;
        }

        public bool Raised { get; }
        public int Action { get; }
        public string Name { get; }
        public string Value { get; }
    }

    /// <summary>One pair of a store as bytes: the name and the value in UTF-8, and the pass check of a protected pair (32 bytes; null for an unprotected one).</summary>
    internal readonly struct LinksetPair
    {
        public LinksetPair(byte[] name, byte[] value, byte[] check)
        {
            Name = name;
            Value = value;
            Check = check;
        }

        public byte[] Name { get; }
        public byte[] Value { get; }
        public byte[] Check { get; }
        public bool IsProtected { get { return Check != null; } }
    }

    /// <summary>
    /// A linkset's key-value store (ADR scripting/0003): up to 131072 bytes of pairs counted in UTF-8, a protected pair 32 bytes more, shared by the scripts of one
    /// linkset and kept with its root. Held as its encoded buffer (Halcyon's one byte layout, version 1: one writer, one reader, one validator, so the database column, the Thoosa member, the XML
    /// element and the crossing bodies all carry the same bytes) and, from the first call that needs it, an array of the offsets of its pairs, so a read is a binary search over the names' bytes and
    /// a write is a splice of the buffer. One lock guards it; a serializer copies the bytes under the lock (<see cref="ToBytes"/>) and never holds it while it writes.
    /// <para>
    /// The reader checks every byte, every time, from every source (<see cref="TryRead"/>): a buffer that fails is refused whole, with one defined failure and no text of the store anywhere.
    /// A pass phrase is never kept: a protected pair holds SHA-256 over a fixed prefix, the name and the pass phrase, compared in constant time.
    /// </para>
    /// </summary>
    public sealed class LinksetData
    {
        /// <summary>The store's size limit: the cost of all pairs, in bytes (Second Life's 128 KiB).</summary>
        public const int MaxCost = 131072;

        /// <summary>What a protected pair costs beyond its name and value (the 32 bytes of its check).</summary>
        public const int ProtectedExtraCost = 32;

        /// <summary>The longest encoded store: 65,536 pairs of a one-byte name and a one-byte value, four bytes each, and the version byte.</summary>
        public const int MaxEncodedBytes = 1 + 2 * MaxCost;

        /// <summary>The length of a pass check.</summary>
        public const int CheckLength = 32;

        /// <summary>The one format version of 10.x.</summary>
        public const byte FormatVersion = 1;

        /// <summary>The longest pattern a script may use, in code points.</summary>
        public const int MaxPatternCodePoints = 1024;

        /// <summary>The time one call may spend scanning names: the budget of the wiki's time limit, Halcyon's own number.</summary>
        public const int ScanBudgetMilliseconds = 10;

        // The return codes of the write and delete functions (LINKSETDATA_OK and the rest).
        public const int Ok = 0;
        public const int EMemory = 1;
        public const int ENoKey = 2;
        public const int EProtected = 3;
        public const int NotFound = 4;
        public const int NoUpdate = 5;

        // The actions of the linkset_data event.
        public const int ActionReset = 0;
        public const int ActionUpdate = 1;
        public const int ActionDelete = 2;
        public const int ActionMultiDelete = 3;

        // Bad UTF-16 (a lone surrogate) becomes U+FFFD, as the JSON functions do (forgiving input, strict output).
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, false);

        private static readonly byte[] CheckPrefix = Encoding.ASCII.GetBytes("halcyon-lsd-1");
        private static readonly byte[] Zero = { 0 };

        private readonly object m_lock = new object();
        private byte[] m_buf = Array.Empty<byte>();
        private int m_len;     // the encoded length: 0 for an empty store, else the version byte and the pairs
        private int m_count;   // the number of pairs
        private int m_cost;    // the accounted cost of all pairs
        private int[] m_off;   // the offset of each pair in m_buf, null until a call needs it

        public LinksetData()
        {
        }

        // ---------------------------------------------------------------- the stored form

        /// <summary>
        /// Reads an encoded store. An empty buffer is the empty store. Anything else must pass every check of the layout (ADR scripting/0003 point 2) or the whole store is refused and
        /// <paramref name="data"/> is an empty store: nothing is repaired and nothing is read in part. Allocates the copy of the bytes the store keeps, and nothing that grows with a hostile
        /// buffer beyond it.
        /// </summary>
        public static LinksetStoreError TryRead(ReadOnlySpan<byte> bytes, out LinksetData data)
        {
            data = new LinksetData();
            LinksetStoreError error = Validate(bytes, out int count, out int cost);
            if (error != LinksetStoreError.None || bytes.Length == 0)
                return error;

            data.m_buf = bytes.ToArray();
            data.m_len = bytes.Length;
            data.m_count = count;
            data.m_cost = cost;
            return LinksetStoreError.None;
        }

        /// <summary>The encoded store (a copy, taken under the lock), or null for an empty store, so an object without one is stored, sent and archived as it was before.</summary>
        public byte[] ToBytes()
        {
            lock (m_lock)
            {
                if (m_len == 0)
                    return null;
                byte[] copy = new byte[m_len];
                Buffer.BlockCopy(m_buf, 0, copy, 0, m_len);
                return copy;
            }
        }

        /// <summary>A store of its own, equal to this one at this moment: the bytes are copied, the index is not.</summary>
        public LinksetData Copy()
        {
            LinksetData copy = new LinksetData();
            lock (m_lock)
            {
                if (m_len == 0)
                    return copy;
                copy.m_buf = new byte[m_len];
                Buffer.BlockCopy(m_buf, 0, copy.m_buf, 0, m_len);
                copy.m_len = m_len;
                copy.m_count = m_count;
                copy.m_cost = m_cost;
            }
            return copy;
        }

        public bool IsEmpty { get { lock (m_lock) return m_len == 0; } }

        public int Count { get { lock (m_lock) return m_count; } }

        /// <summary>The cost of all pairs, in bytes.</summary>
        public int Cost { get { lock (m_lock) return m_cost; } }

        /// <summary>What <c>llLinksetDataAvailable</c> answers.</summary>
        public int Available { get { lock (m_lock) return MaxCost - m_cost; } }

        /// <summary>Every check of the layout, on a buffer nobody has trusted. Allocates nothing.</summary>
        internal static LinksetStoreError Validate(ReadOnlySpan<byte> b, out int count, out int cost)
        {
            count = 0;
            cost = 0;
            if (b.Length == 0)
                return LinksetStoreError.None;
            if (b.Length > MaxEncodedBytes)
                return LinksetStoreError.TooLong;
            if (b[0] != FormatVersion)
                return LinksetStoreError.BadVersion;
            if (b.Length == 1)
                return LinksetStoreError.NoPairs;

            int pos = 1;
            long total = 0;
            int pairs = 0;
            ReadOnlySpan<byte> previous = default;
            while (pos < b.Length)
            {
                LinksetStoreError e = ReadVarint(b, ref pos, out int lengthAndFlag);
                if (e != LinksetStoreError.None)
                    return e;
                bool isProtected = (lengthAndFlag & 1) != 0;
                int nameLength = lengthAndFlag >> 1;
                if (nameLength == 0)
                    return LinksetStoreError.EmptyName;
                if (nameLength > b.Length - pos)
                    return LinksetStoreError.Truncated;
                ReadOnlySpan<byte> name = b.Slice(pos, nameLength);
                pos += nameLength;
                if (!System.Text.Unicode.Utf8.IsValid(name))
                    return LinksetStoreError.BadUtf8;

                e = ReadVarint(b, ref pos, out int valueLength);
                if (e != LinksetStoreError.None)
                    return e;
                if (valueLength == 0)
                    return LinksetStoreError.EmptyValue;
                if (valueLength > b.Length - pos)
                    return LinksetStoreError.Truncated;
                ReadOnlySpan<byte> value = b.Slice(pos, valueLength);
                pos += valueLength;
                if (!System.Text.Unicode.Utf8.IsValid(value))
                    return LinksetStoreError.BadUtf8;

                if (isProtected)
                {
                    if (CheckLength > b.Length - pos)
                        return LinksetStoreError.Truncated;
                    pos += CheckLength;
                }

                if (pairs > 0 && name.SequenceCompareTo(previous) <= 0)
                    return LinksetStoreError.NotAscending;

                total += (long)nameLength + valueLength + (isProtected ? ProtectedExtraCost : 0);
                if (total > MaxCost)
                    return LinksetStoreError.TooLarge;

                previous = name;
                pairs++;
            }

            count = pairs;
            cost = (int)total;
            return LinksetStoreError.None;
        }

        private static LinksetStoreError ReadVarint(ReadOnlySpan<byte> b, ref int pos, out int value)
        {
            value = 0;
            int shift = 0;
            for (int i = 0; i < 3; i++)
            {
                if (pos >= b.Length)
                    return LinksetStoreError.Truncated;
                byte x = b[pos++];
                value |= (x & 0x7F) << shift;
                if ((x & 0x80) == 0)
                    return i > 0 && x == 0 ? LinksetStoreError.BadVarint : LinksetStoreError.None;   // a last group of zero is a longer way to write the same number
                shift += 7;
            }
            return LinksetStoreError.BadVarint;   // a fourth byte would be needed
        }

        private static int VarintSize(int value)
        {
            return value < 0x80 ? 1 : value < 0x4000 ? 2 : 3;
        }

        private static int WriteVarint(byte[] dst, int pos, int value)
        {
            while (value >= 0x80)
            {
                dst[pos++] = (byte)(value | 0x80);
                value >>= 7;
            }
            dst[pos++] = (byte)value;
            return pos;
        }

        /// <summary>One pair's record: the name's length and protection, the name, the value's length, the value, the check of a protected pair.</summary>
        private static byte[] EncodeRecord(byte[] name, byte[] value, byte[] check)
        {
            int lengthAndFlag = (name.Length << 1) | (check != null ? 1 : 0);
            byte[] record = new byte[VarintSize(lengthAndFlag) + name.Length + VarintSize(value.Length) + value.Length + (check != null ? CheckLength : 0)];
            int pos = WriteVarint(record, 0, lengthAndFlag);
            Buffer.BlockCopy(name, 0, record, pos, name.Length);
            pos += name.Length;
            pos = WriteVarint(record, pos, value.Length);
            Buffer.BlockCopy(value, 0, record, pos, value.Length);
            pos += value.Length;
            if (check != null)
                Buffer.BlockCopy(check, 0, record, pos, CheckLength);
            return record;
        }

        /// <summary>The store the pairs make (they must be in ascending order of name, valid and within the limit): the writer the reader's test compares against.</summary>
        internal static byte[] Encode(IReadOnlyList<LinksetPair> pairs)
        {
            if (pairs.Count == 0)
                return null;
            List<byte[]> records = new List<byte[]>(pairs.Count);
            int total = 1;
            foreach (LinksetPair p in pairs)
            {
                byte[] r = EncodeRecord(p.Name, p.Value, p.Check);
                records.Add(r);
                total += r.Length;
            }
            byte[] bytes = new byte[total];
            bytes[0] = FormatVersion;
            int pos = 1;
            foreach (byte[] r in records)
            {
                Buffer.BlockCopy(r, 0, bytes, pos, r.Length);
                pos += r.Length;
            }
            return bytes;
        }

        /// <summary>The pairs as bytes, in order (a snapshot; for tests and the merge).</summary>
        internal IReadOnlyList<LinksetPair> Pairs()
        {
            lock (m_lock)
            {
                List<LinksetPair> list = new List<LinksetPair>(m_count);
                int pos = 1;
                while (pos < m_len)
                {
                    int end = Parse(m_buf, pos, out int nameStart, out int nameLength, out int valueStart, out int valueLength, out bool isProtected);
                    byte[] check = null;
                    if (isProtected)
                    {
                        check = new byte[CheckLength];
                        Buffer.BlockCopy(m_buf, valueStart + valueLength, check, 0, CheckLength);
                    }
                    list.Add(new LinksetPair(Slice(m_buf, nameStart, nameLength), Slice(m_buf, valueStart, valueLength), check));
                    pos = end;
                }
                return list;
            }
        }

        private static byte[] Slice(byte[] b, int start, int length)
        {
            byte[] r = new byte[length];
            Buffer.BlockCopy(b, start, r, 0, length);
            return r;
        }

        /// <summary>Reads the record at <paramref name="start"/> of a buffer already validated; answers the offset just past it.</summary>
        private static int Parse(byte[] b, int start, out int nameStart, out int nameLength, out int valueStart, out int valueLength, out bool isProtected)
        {
            ReadOnlySpan<byte> s = b;
            int pos = start;
            ReadVarint(s, ref pos, out int lengthAndFlag);
            isProtected = (lengthAndFlag & 1) != 0;
            nameLength = lengthAndFlag >> 1;
            nameStart = pos;
            pos += nameLength;
            ReadVarint(s, ref pos, out valueLength);
            valueStart = pos;
            pos += valueLength;
            if (isProtected)
                pos += CheckLength;
            return pos;
        }

        // ---------------------------------------------------------------- the index

        private void EnsureIndex()
        {
            if (m_off != null)
                return;
            int[] off = new int[Math.Max(m_count, 8)];
            int pos = 1;
            int n = 0;
            while (pos < m_len)
            {
                off[n++] = pos;
                pos = Parse(m_buf, pos, out _, out _, out _, out _, out _);
            }
            m_off = off;
        }

        /// <summary>The bytes of the index, for the allocation checks of the tests.</summary>
        internal int IndexBytes
        {
            get
            {
                lock (m_lock)
                {
                    EnsureIndex();
                    return m_off.Length * sizeof(int);
                }
            }
        }

        private ReadOnlySpan<byte> NameAt(int index)
        {
            // the name is all a search needs: its length is one byte for any name of up to 63 bytes (the common case), read without parsing the rest of the record
            byte[] buf = m_buf;
            int at = m_off[index];
            int first = buf[at];
            if (first < 0x80)
                return new ReadOnlySpan<byte>(buf, at + 1, first >> 1);

            Parse(buf, at, out int nameStart, out int nameLength, out _, out _, out _);
            return new ReadOnlySpan<byte>(buf, nameStart, nameLength);
        }

        /// <summary>The index of the pair named <paramref name="name"/>, or where it would go.</summary>
        private int Find(ReadOnlySpan<byte> name, out bool found)
        {
            int lo = 0;
            int hi = m_count - 1;
            while (lo <= hi)
            {
                int mid = (int)(((uint)lo + (uint)hi) >> 1);
                int c = NameAt(mid).SequenceCompareTo(name);
                if (c == 0)
                {
                    found = true;
                    return mid;
                }
                if (c < 0)
                    lo = mid + 1;
                else
                    hi = mid - 1;
            }
            found = false;
            return lo;
        }

        private struct Pair
        {
            public int Start, End, NameStart, NameLength, ValueStart, ValueLength;
            public bool IsProtected;
            public int Cost { get { return NameLength + ValueLength + (IsProtected ? ProtectedExtraCost : 0); } }
        }

        private Pair PairAt(int index)
        {
            Pair p = new Pair { Start = m_off[index] };
            p.End = Parse(m_buf, p.Start, out p.NameStart, out p.NameLength, out p.ValueStart, out p.ValueLength, out p.IsProtected);
            return p;
        }

        private bool CheckMatches(Pair p, byte[] nameBytes, byte[] passBytes)
        {
            // The check is worked out whether or not the pass phrase is empty, and compared in constant time; an empty pass phrase never opens a protected pair (none is made with one).
            byte[] computed = ComputeCheck(nameBytes, passBytes);
            bool equal = CryptographicOperations.FixedTimeEquals(new ReadOnlySpan<byte>(m_buf, p.ValueStart + p.ValueLength, CheckLength), computed);
            return equal && passBytes.Length > 0;
        }

        private static byte[] ComputeCheck(byte[] nameBytes, byte[] passBytes)
        {
            using (IncrementalHash h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                h.AppendData(CheckPrefix);
                h.AppendData(Zero);
                h.AppendData(nameBytes);
                h.AppendData(Zero);
                h.AppendData(passBytes);
                return h.GetHashAndReset();
            }
        }

        // ---------------------------------------------------------------- splicing

        /// <summary>
        /// Puts <paramref name="record"/> in place of the pair at <paramref name="index"/> (when <paramref name="exists"/>), or before the pair now at <paramref name="index"/>, or removes the pair
        /// (a null record). The index and the buffer are both kept; the caller fixes the count and the cost. The buffer grows by doubling and never beyond the longest legal store.
        /// </summary>
        private void Splice(int index, bool exists, byte[] record)
        {
            int newLength = record == null ? 0 : record.Length;
            int pos;
            int oldLength = 0;
            if (m_len == 0)
            {
                m_buf = new byte[Math.Max(64, newLength + 1)];
                m_buf[0] = FormatVersion;
                m_len = 1;
                m_off = new int[8];
                pos = 1;
            }
            else
            {
                pos = exists ? m_off[index] : index < m_count ? m_off[index] : m_len;
                if (exists)
                    oldLength = PairAt(index).End - pos;
            }

            int delta = newLength - oldLength;
            int needed = m_len + delta;
            if (needed > m_buf.Length)
            {
                int capacity = (int)Math.Min((long)MaxEncodedBytes + 64, Math.Max((long)needed, (long)m_buf.Length * 2));
                Array.Resize(ref m_buf, capacity);
            }

            int tail = m_len - (pos + oldLength);
            if (delta != 0 && tail > 0)
                Buffer.BlockCopy(m_buf, pos + oldLength, m_buf, pos + newLength, tail);
            if (record != null)
                Buffer.BlockCopy(record, 0, m_buf, pos, newLength);
            m_len = needed;

            if (record == null)
            {
                // a pair goes: its index entry goes, and every later one moves by delta (which is negative)
                for (int i = index + 1; i < m_count; i++)
                    m_off[i - 1] = m_off[i] + delta;
                m_count--;
            }
            else if (exists)
            {
                for (int i = index + 1; i < m_count; i++)
                    m_off[i] += delta;
            }
            else
            {
                if (m_count == m_off.Length)
                    Array.Resize(ref m_off, m_off.Length * 2);
                for (int i = m_count; i > index; i--)
                    m_off[i] = m_off[i - 1] + delta;
                m_off[index] = pos;
                m_count++;
            }

            if (m_count == 0)
                Clear();
        }

        private void Clear()
        {
            m_buf = Array.Empty<byte>();
            m_len = 0;
            m_count = 0;
            m_cost = 0;
            m_off = null;
        }

        // ---------------------------------------------------------------- the functions

        private static byte[] Utf8Bytes(string s)
        {
            return string.IsNullOrEmpty(s) ? Array.Empty<byte>() : Utf8.GetBytes(s);
        }

        private string ValueText(Pair p)
        {
            return Utf8.GetString(m_buf, p.ValueStart, p.ValueLength);
        }

        private bool ValueEquals(Pair p, byte[] value)
        {
            return new ReadOnlySpan<byte>(m_buf, p.ValueStart, p.ValueLength).SequenceEqual(value);
        }

        /// <summary>llLinksetDataWrite.</summary>
        public int Write(string name, string value, out LinksetEvent evt)
        {
            return Put(name, value, null, false, out evt);
        }

        /// <summary>llLinksetDataWriteProtected. An empty pass phrase is exactly <see cref="Write"/>.</summary>
        public int WriteProtected(string name, string value, string pass, out LinksetEvent evt)
        {
            if (string.IsNullOrEmpty(pass))
                return Put(name, value, null, false, out evt);
            return Put(name, value, Utf8Bytes(pass), true, out evt);
        }

        private int Put(string name, string value, byte[] pass, bool protect, out LinksetEvent evt)
        {
            evt = default;
            byte[] nameBytes = Utf8Bytes(name);
            if (nameBytes.Length == 0)
                return ENoKey;
            byte[] valueBytes = Utf8Bytes(value);

            lock (m_lock)
            {
                EnsureIndex();
                int index = Find(nameBytes, out bool found);
                int newCost = nameBytes.Length + valueBytes.Length + (protect ? ProtectedExtraCost : 0);

                if (found)
                {
                    Pair old = PairAt(index);
                    if (old.IsProtected)
                    {
                        if (!protect || !CheckMatches(old, nameBytes, pass))
                            return EProtected;
                    }

                    if (valueBytes.Length == 0)
                    {
                        m_cost -= old.Cost;
                        Splice(index, true, null);
                        evt = new LinksetEvent(ActionDelete, Utf8.GetString(nameBytes), string.Empty);
                        return Ok;
                    }

                    // the same value is no change, unless an unprotected pair is being taken
                    if (ValueEquals(old, valueBytes) && old.IsProtected == protect)
                        return NoUpdate;

                    if (m_cost - old.Cost + newCost > MaxCost)
                        return EMemory;

                    byte[] check = protect ? (old.IsProtected ? Slice(m_buf, old.ValueStart + old.ValueLength, CheckLength) : ComputeCheck(nameBytes, pass)) : null;
                    byte[] record = EncodeRecord(nameBytes, valueBytes, check);
                    m_cost += newCost - old.Cost;
                    Splice(index, true, record);
                    evt = new LinksetEvent(ActionUpdate, Utf8.GetString(nameBytes), protect ? string.Empty : Utf8.GetString(valueBytes));
                    return Ok;
                }

                if (valueBytes.Length == 0)
                    return NotFound;
                if (m_cost + newCost > MaxCost)
                    return EMemory;

                byte[] fresh = EncodeRecord(nameBytes, valueBytes, protect ? ComputeCheck(nameBytes, pass) : null);
                m_cost += newCost;
                Splice(index, false, fresh);
                evt = new LinksetEvent(ActionUpdate, Utf8.GetString(nameBytes), protect ? string.Empty : Utf8.GetString(valueBytes));
                return Ok;
            }
        }

        /// <summary>llLinksetDataRead: the value of an unprotected pair, else the empty string.</summary>
        public string Read(string name)
        {
            byte[] nameBytes = Utf8Bytes(name);
            if (nameBytes.Length == 0)
                return string.Empty;
            lock (m_lock)
            {
                if (m_len == 0)
                    return string.Empty;
                EnsureIndex();
                int index = Find(nameBytes, out bool found);
                if (!found)
                    return string.Empty;
                Pair p = PairAt(index);
                return p.IsProtected ? string.Empty : ValueText(p);
            }
        }

        /// <summary>llLinksetDataReadProtected: an unprotected pair's value whatever the pass phrase; a protected pair's only for its own.</summary>
        public string ReadProtected(string name, string pass)
        {
            byte[] nameBytes = Utf8Bytes(name);
            if (nameBytes.Length == 0)
                return string.Empty;
            byte[] passBytes = Utf8Bytes(pass);
            lock (m_lock)
            {
                if (m_len == 0)
                    return string.Empty;
                EnsureIndex();
                int index = Find(nameBytes, out bool found);
                if (!found)
                    return string.Empty;
                Pair p = PairAt(index);
                if (!p.IsProtected || CheckMatches(p, nameBytes, passBytes))
                    return ValueText(p);
                return string.Empty;
            }
        }

        /// <summary>llLinksetDataDelete.</summary>
        public int Delete(string name, out LinksetEvent evt)
        {
            return Remove(name, null, false, out evt);
        }

        /// <summary>llLinksetDataDeleteProtected: an unprotected pair goes whatever the pass phrase; a protected one only with its own.</summary>
        public int DeleteProtected(string name, string pass, out LinksetEvent evt)
        {
            return Remove(name, Utf8Bytes(pass), true, out evt);
        }

        private int Remove(string name, byte[] pass, bool withPass, out LinksetEvent evt)
        {
            evt = default;
            byte[] nameBytes = Utf8Bytes(name);
            if (nameBytes.Length == 0)
                return NotFound;
            lock (m_lock)
            {
                if (m_len == 0)
                    return NotFound;
                EnsureIndex();
                int index = Find(nameBytes, out bool found);
                if (!found)
                    return NotFound;
                Pair p = PairAt(index);
                if (p.IsProtected && (!withPass || !CheckMatches(p, nameBytes, pass)))
                    return EProtected;
                m_cost -= p.Cost;
                Splice(index, true, null);
                evt = new LinksetEvent(ActionDelete, Utf8.GetString(nameBytes), string.Empty);
                return Ok;
            }
        }

        /// <summary>llLinksetDataReset: every pair goes, protected ones too; the event is raised even on an empty store.</summary>
        public LinksetEvent Reset()
        {
            lock (m_lock)
            {
                Clear();
            }
            return new LinksetEvent(ActionReset, string.Empty, string.Empty);
        }

        /// <summary>llLinksetDataListKeys: the names in key order, from the <paramref name="start"/>-th (a negative start is 0), at most <paramref name="count"/> (all when it is below 1).</summary>
        public string[] ListKeys(int start, int count)
        {
            lock (m_lock)
            {
                if (m_len == 0)
                    return Array.Empty<string>();
                EnsureIndex();
                if (start < 0)
                    start = 0;
                if (start >= m_count)
                    return Array.Empty<string>();
                int available = m_count - start;
                int take = count < 1 ? available : Math.Min(count, available);
                string[] names = new string[take];
                for (int i = 0; i < take; i++)
                    names[i] = Utf8.GetString(NameAt(start + i));
                return names;
            }
        }

        /// <summary>
        /// A test seam: the timestamp source (in <see cref="Stopwatch"/> ticks) the scan's budget is measured with. Null, always so in production, is <see cref="Stopwatch.GetTimestamp"/>. A test that is
        /// not about the budget gives a frozen clock, so that a thread the machine descheduled for ten milliseconds cannot spend a budget the test's three short names never needed.
        /// </summary>
        internal Func<long> Clock;

        /// <summary>
        /// A test seam: the time one match of a pattern a script of this linkset gives may run for (<c>LSLSystemAPI</c> compiles the pattern with it). Null, always so in production, is the scan budget's
        /// (<see cref="LinksetPattern.TryCreate(string, out LinksetPattern)"/>). A script-level test that is not about the time a match takes sets <see cref="Regex.InfiniteMatchTimeout"/> here and a frozen
        /// <see cref="Clock"/>, so that a thread the machine descheduled in the middle of a match cannot end the call as over its budget.
        /// </summary>
        internal TimeSpan? PatternMatchTimeout;

        /// <summary>
        /// Finds the indexes of the names the pattern matches, in key order, stopping after <paramref name="stopAfter"/> of them. False when the scan went over its time budget (the caller answers
        /// the empty result and changes nothing).
        /// </summary>
        private bool Scan(LinksetPattern pattern, int stopAfter, List<int> matches)
        {
            pattern.StartScan();
            if (m_len == 0)
                return true;
            EnsureIndex();
            // The budget is for the whole call: the clock is read after every match and each match is given only the time that is left (its timeout is a bucket no longer than that), so the worst
            // case is the budget plus the overshoot of one match's timeout, not the budget for each name.
            Func<long> clock = Clock;
            long start = clock != null ? clock() : Stopwatch.GetTimestamp();
            long budget = Stopwatch.Frequency * ScanBudgetMilliseconds / 1000;
            char[] rented = null;
            try
            {
                Span<char> small = stackalloc char[256];
                for (int i = 0; i < m_count; i++)
                {
                    long remaining = budget - ((clock != null ? clock() : Stopwatch.GetTimestamp()) - start);
                    if (remaining <= 0)
                        return false;

                    ReadOnlySpan<byte> name = NameAt(i);
                    Span<char> chars = small;
                    if (name.Length > small.Length)
                    {
                        if (rented == null || rented.Length < name.Length)
                        {
                            if (rented != null)
                                System.Buffers.ArrayPool<char>.Shared.Return(rented);
                            rented = System.Buffers.ArrayPool<char>.Shared.Rent(name.Length);
                        }
                        chars = rented;
                    }

                    // the names are valid UTF-8 (the reader checked them), so the transcoding cannot fail
                    System.Text.Unicode.Utf8.ToUtf16(name, chars, out _, out int length, replaceInvalidSequences: false);
                    if (pattern.TooLong(length))
                        return false;
                    if (!pattern.TryIsMatch(chars.Slice(0, length), remaining * 1000.0 / Stopwatch.Frequency, out bool matched))
                        return false;
                    if (matched)
                    {
                        matches.Add(i);
                        if (matches.Count >= stopAfter)
                            return true;
                    }
                }
                return true;
            }
            finally
            {
                if (rented != null)
                    System.Buffers.ArrayPool<char>.Shared.Return(rented);
            }
        }

        /// <summary>llLinksetDataFindKeys. False means the scan went over its budget (the script gets the empty list).</summary>
        public bool TryFindKeys(LinksetPattern pattern, int start, int count, out string[] names)
        {
            names = Array.Empty<string>();
            lock (m_lock)
            {
                if (start < 0)
                    start = 0;
                List<int> hits = new List<int>();
                long want = count < 1 ? int.MaxValue : (long)start + count;
                if (!Scan(pattern, (int)Math.Min(want, int.MaxValue), hits))
                    return false;
                if (start >= hits.Count)
                    return true;
                int take = count < 1 ? hits.Count - start : Math.Min(count, hits.Count - start);
                names = new string[take];
                for (int i = 0; i < take; i++)
                    names[i] = Utf8.GetString(NameAt(hits[start + i]));
                return true;
            }
        }

        /// <summary>llLinksetDataCountFound. False means the scan went over its budget.</summary>
        public bool TryCountFound(LinksetPattern pattern, out int count)
        {
            count = 0;
            lock (m_lock)
            {
                List<int> hits = new List<int>();
                if (!Scan(pattern, int.MaxValue, hits))
                    return false;
                count = hits.Count;
                return true;
            }
        }

        /// <summary>
        /// llLinksetDataDeleteFound. The matches are found first and the deletion done after, so it is all or nothing: false (over the budget) deletes nothing. A match goes if it is unprotected or
        /// the pass phrase is its own (an empty one opens none); the others are counted in <paramref name="protectedMatches"/>. One MULTIDELETE event for the whole call when anything went.
        /// </summary>
        public bool TryDeleteFound(LinksetPattern pattern, string pass, out int deleted, out int protectedMatches, out LinksetEvent evt)
        {
            deleted = 0;
            protectedMatches = 0;
            evt = default;
            byte[] passBytes = Utf8Bytes(pass);
            lock (m_lock)
            {
                List<int> hits = new List<int>();
                if (!Scan(pattern, int.MaxValue, hits))
                    return false;
                if (hits.Count == 0)
                    return true;

                bool[] remove = new bool[m_count];
                List<string> gone = new List<string>();
                foreach (int i in hits)
                {
                    Pair p = PairAt(i);
                    if (p.IsProtected)
                    {
                        byte[] nameBytes = Slice(m_buf, p.NameStart, p.NameLength);
                        if (!CheckMatches(p, nameBytes, passBytes))
                        {
                            protectedMatches++;
                            continue;
                        }
                    }
                    remove[i] = true;
                    gone.Add(Utf8.GetString(m_buf, p.NameStart, p.NameLength));
                    m_cost -= p.Cost;
                }

                deleted = gone.Count;
                if (deleted == 0)
                    return true;

                if (deleted == m_count)
                {
                    Clear();
                }
                else
                {
                    byte[] rebuilt = new byte[m_len];
                    rebuilt[0] = FormatVersion;
                    int pos = 1;
                    for (int i = 0; i < m_count; i++)
                    {
                        if (remove[i])
                            continue;
                        int start = m_off[i];
                        int end = PairAt(i).End;
                        Buffer.BlockCopy(m_buf, start, rebuilt, pos, end - start);
                        pos += end - start;
                    }
                    m_buf = rebuilt;
                    m_len = pos;
                    m_count -= deleted;
                    m_off = null;
                }

                evt = new LinksetEvent(ActionMultiDelete, string.Join(",", gone), string.Empty);
                return true;
            }
        }

        // ---------------------------------------------------------------- linking

        /// <summary>
        /// Takes in the pairs of another store (a linkset linked into this one, ADR scripting/0003 point 9), in key order: a name that is here already keeps its value here, and a pair that would
        /// take the cost over the limit is dropped (the rest are still tried, so smaller later pairs may fit). A protected pair keeps its check. Answers the number of pairs dropped for want of room.
        /// </summary>
        public int Merge(LinksetData other)
        {
            if (ReferenceEquals(other, this))
                return 0;
            byte[] incoming = other.ToBytes();   // a copy under the other store's lock: the two locks are never held together
            if (incoming == null)
                return 0;

            lock (m_lock)
            {
                byte[] merged = new byte[m_len + incoming.Length];
                merged[0] = FormatVersion;
                int outPos = 1;
                int a = m_len == 0 ? 0 : 1;
                int b = 1;
                int count = 0;
                int cost = m_cost;
                int dropped = 0;

                while (a < m_len || b < incoming.Length)
                {
                    int aEnd = 0, bEnd = 0;
                    int aNameStart = 0, aNameLength = 0, bNameStart = 0, bNameLength = 0, bValueStart = 0, bValueLength = 0, aValueStart, aValueLength;
                    bool bProt = false;
                    int takeA;   // 1 take this store's pair, 2 take the incoming one, 3 the same name: this store's wins

                    if (a < m_len)
                        aEnd = Parse(m_buf, a, out aNameStart, out aNameLength, out aValueStart, out aValueLength, out _);
                    if (b < incoming.Length)
                        bEnd = Parse(incoming, b, out bNameStart, out bNameLength, out bValueStart, out bValueLength, out bProt);

                    if (a >= m_len)
                        takeA = 2;
                    else if (b >= incoming.Length)
                        takeA = 1;
                    else
                    {
                        int c = new ReadOnlySpan<byte>(m_buf, aNameStart, aNameLength).SequenceCompareTo(new ReadOnlySpan<byte>(incoming, bNameStart, bNameLength));
                        takeA = c < 0 ? 1 : c > 0 ? 2 : 3;
                    }

                    if (takeA == 1 || takeA == 3)
                    {
                        Buffer.BlockCopy(m_buf, a, merged, outPos, aEnd - a);
                        outPos += aEnd - a;
                        count++;
                        a = aEnd;
                        if (takeA == 3)
                            b = bEnd;
                    }
                    else
                    {
                        int pairCost = bNameLength + bValueLength + (bProt ? ProtectedExtraCost : 0);
                        if (cost + pairCost <= MaxCost)
                        {
                            Buffer.BlockCopy(incoming, b, merged, outPos, bEnd - b);
                            outPos += bEnd - b;
                            cost += pairCost;
                            count++;
                        }
                        else
                        {
                            dropped++;
                        }
                        b = bEnd;
                    }
                }

                m_buf = merged;
                m_len = outPos;
                m_count = count;
                m_cost = cost;
                m_off = null;
                return dropped;
            }
        }
    }

    /// <summary>
    /// A pattern of the linkset data functions: .NET's <see cref="Regex"/>, searched anywhere in a name, with the POSIX bracket classes of Second Life's cheat sheet rewritten (ADR scripting/0003
    /// point 7). At most 1024 code points; one match may run for at most <see cref="LinksetData.ScanBudgetMilliseconds"/>. An invalid pattern (or a longer one) does not compile: the functions then
    /// answer as for no match, silently. One that repeats too much (<see cref="ScriptPatternRules"/>) does not compile either, and the functions say so.
    /// </summary>
    public sealed class LinksetPattern
    {
        private static readonly Dictionary<string, string> Posix = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "alpha", "a-zA-Z" },
            { "digit", "0-9" },
            { "alnum", "a-zA-Z0-9" },
            { "upper", "A-Z" },
            { "lower", "a-z" },
            { "space", "\\x20\\x09-\\x0D" },
            { "blank", "\\x20\\x09" },
            { "punct", "\\x21-\\x2F\\x3A-\\x40\\x5B-\\x60\\x7B-\\x7E" },
            { "xdigit", "0-9A-Fa-f" },
            { "cntrl", "\\x00-\\x1F\\x7F" },
            { "print", "\\x20-\\x7E" },
            { "graph", "\\x21-\\x7E" },
            { "word", "a-zA-Z0-9_" },
        };

        /// <summary>The match timeouts a call may give one match, in milliseconds, longest first: a match gets the longest that is no more than the time left in the call's budget.</summary>
        private static readonly int[] TimeoutBucketsMs = { LinksetData.ScanBudgetMilliseconds, 5, 2, 1 };

        private readonly string m_rewritten;
        private readonly long m_weight;
        private readonly Regex[] m_regexes = new Regex[TimeoutBucketsMs.Length];

        /// <summary>What making the first expression took, and what the ones made since have taken that nobody has been charged yet.</summary>
        private TimeSpan m_making;
        private TimeSpan m_uncharged;

        /// <summary>What a making takes before it is weighed against the time a scan has left.</summary>
        private const double CostlyMakingMs = 5;

        private LinksetPattern(string source, string rewritten, Regex first)
        {
            Source = source;
            m_weight = ScriptPatternRules.Weight(rewritten);
            m_rewritten = rewritten;
            m_regexes[0] = first;
        }

        /// <summary>Whether the last scan stopped at a name too long for the pattern (<see cref="ScriptPatternRules.TooHeavyFor"/>): the scan then answers as for no match, and the function says why.</summary>
        public bool MetNameTooLong { get; private set; }

        internal void StartScan()
        {
            MetNameTooLong = false;
        }

        internal bool TooLong(int nameLength)
        {
            MetNameTooLong = ScriptPatternRules.TooHeavyFor(m_weight, nameLength);
            return MetNameTooLong;
        }

        /// <summary>The script's own text.</summary>
        public string Source { get; }

        /// <summary>Compiles a pattern; false for an invalid one (an unknown POSIX class included) or one of more than 1024 code points.</summary>
        public static bool TryCreate(string pattern, out LinksetPattern result)
        {
            return TryCreate(pattern, out result, TimeSpan.FromMilliseconds(TimeoutBucketsMs[0]));
        }

        /// <summary>
        /// As <see cref="TryCreate(string, out LinksetPattern)"/> with the time one match may run for given: a test seam (the public one gives the budget). A test that is not about the time a match takes
        /// passes <see cref="Regex.InfiniteMatchTimeout"/>, so that a thread the machine descheduled in the middle of a match of three letters cannot end the call as over its budget.
        /// </summary>
        internal static bool TryCreate(string pattern, out LinksetPattern result, TimeSpan firstMatchTimeout)
        {
            return TryCreate(pattern, out result, firstMatchTimeout, out _);
        }

        /// <summary>As <see cref="TryCreate(string, out LinksetPattern, TimeSpan)"/>, saying whether a valid pattern was refused because it repeats too much.</summary>
        internal static bool TryCreate(string pattern, out LinksetPattern result, TimeSpan firstMatchTimeout, out bool repeatsTooMuch)
        {
            repeatsTooMuch = false;
            result = null;
            if (pattern == null)
                pattern = string.Empty;

            int codePoints = 0;
            foreach (Rune unused in pattern.EnumerateRunes())
            {
                if (++codePoints > LinksetData.MaxPatternCodePoints)
                    return false;
            }

            try
            {
                string rewritten = RewritePosixClasses(pattern);
                if (rewritten == null)
                    return false;
                long started = Stopwatch.GetTimestamp();
                Regex regex = new Regex(rewritten, RegexOptions.CultureInvariant, firstMatchTimeout);
                TimeSpan making = Stopwatch.GetElapsedTime(started);
                repeatsTooMuch = ScriptPatternRules.RepeatsTooMuch(rewritten);
                if (repeatsTooMuch)
                    return false;
                result = new LinksetPattern(pattern, rewritten, regex) { m_making = making };
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Whether the pattern matches anywhere in the name, with at most <paramref name="remainingMs"/> milliseconds for this match (the time left in the call's budget). False when the match ran out
        /// of time: the call is then over its budget.
        /// </summary>
        internal bool TryIsMatch(ReadOnlySpan<char> name, double remainingMs, out bool matched)
        {
            matched = false;
            int bucket = -1;
            for (int i = 0; i < TimeoutBucketsMs.Length; i++)
            {
                if (TimeoutBucketsMs[i] <= remainingMs)
                {
                    bucket = i;
                    break;
                }
            }
            if (bucket < 0)
                bucket = TimeoutBucketsMs.Length - 1;   // under a millisecond left: the shortest timeout, so the call overshoots its budget by at most that

            Regex regex = m_regexes[bucket];
            if (regex == null)
            {
                // A shorter limit takes an expression of its own, which costs about what the first one did: when that is costly and more than is left, the scan is over its time.
                if (m_making.TotalMilliseconds > Math.Max(remainingMs, CostlyMakingMs))
                    return false;
                long started = Stopwatch.GetTimestamp();
                regex = m_regexes[bucket] = new Regex(m_rewritten, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(TimeoutBucketsMs[bucket]));
                m_uncharged += Stopwatch.GetElapsedTime(started);
            }
            try
            {
                matched = regex.IsMatch(name);
                return true;
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        /// <summary>The time the expressions made during scans have taken since this was last asked, in milliseconds: the caller charges it to whoever's pattern it is.</summary>
        internal double TakeRemakingMs()
        {
            double ms = m_uncharged.TotalMilliseconds;
            m_uncharged = TimeSpan.Zero;
            return ms;
        }

        /// <summary>
        /// Rewrites the POSIX classes inside bracket expressions to their ASCII ranges (.NET has none of them). Null when a class name is not on the cheat sheet (an invalid pattern, the documented
        /// failure). A pattern with no <c>[:</c> is returned as it is, and .NET's class subtraction (<c>[a-z-[aeiou]]</c>) is left as .NET reads it wherever it is.
        /// </summary>
        internal static string RewritePosixClasses(string pattern)
        {
            if (pattern.IndexOf("[:", StringComparison.Ordinal) < 0)
                return pattern;

            StringBuilder sb = new StringBuilder(pattern.Length + 32);
            int i = 0;
            while (i < pattern.Length)
            {
                char c = pattern[i];
                if (c == '\\')
                {
                    sb.Append(c);
                    if (i + 1 < pattern.Length)
                        sb.Append(pattern[i + 1]);
                    i += 2;
                }
                else if (c == '[')
                {
                    i = CopyBracketExpression(pattern, i, sb);
                    if (i < 0)
                        return null;
                }
                else
                {
                    sb.Append(c);
                    i++;
                }
            }
            return sb.ToString();
        }

        /// <summary>Copies the bracket expression that starts at <paramref name="i"/>, rewriting its POSIX classes; answers the index after it, or -1 for an unknown class.</summary>
        private static int CopyBracketExpression(string p, int i, StringBuilder sb)
        {
            sb.Append('[');
            i++;
            if (i < p.Length && p[i] == '^')
            {
                sb.Append('^');
                i++;
            }
            if (i < p.Length && p[i] == ']')
            {
                sb.Append("\\]");   // a first ] is a letter, as in POSIX
                i++;
            }

            while (i < p.Length)
            {
                char c = p[i];
                if (c == ']')
                {
                    sb.Append(']');
                    return i + 1;
                }
                if (c == '\\')
                {
                    sb.Append(c);
                    if (i + 1 < p.Length)
                        sb.Append(p[i + 1]);
                    i += 2;
                    continue;
                }
                if (c == '-' && i + 2 < p.Length && p[i + 1] == '[' && p[i + 2] != ':')
                {
                    // .NET's class subtraction: the class after the hyphen is copied as a class of its own and the outer class ends after it
                    sb.Append('-');
                    i = CopyBracketExpression(p, i + 1, sb);
                    if (i < 0)
                        return -1;
                    continue;
                }
                if (c == '[')
                {
                    if (i + 1 < p.Length && p[i + 1] == ':')
                    {
                        int end = p.IndexOf(":]", i + 2, StringComparison.Ordinal);
                        if (end > 0)
                        {
                            if (!Posix.TryGetValue(p.Substring(i + 2, end - (i + 2)), out string ranges))
                                return -1;
                            sb.Append(ranges);
                            i = end + 2;
                            continue;
                        }
                    }
                    sb.Append("\\[");   // a letter inside a set
                    i++;
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return i;
        }
    }
}
