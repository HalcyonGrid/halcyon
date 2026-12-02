using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LibreMetaverse;
using System.Collections;

namespace Halcyon.Phlox.Types
{
    /// <summary>
    /// A value that is a <c>key</c>, for a host function to put in a list it builds (<c>new LSLList(new List&lt;object&gt; { new LSLKeyValue(id) })</c>). A list stores a key as its text, the same
    /// <c>string</c> an entry of type string has, and remembers which entries are keys (<see cref="LSLList.IsKey"/>): the list constructors and <see cref="LSLList.Append(object)"/> and
    /// <see cref="LSLList.Prepend(object)"/> turn an <see cref="LSLKeyValue"/> into its text and set that mark. Nothing outside a list ever holds one.
    /// </summary>
    public sealed class LSLKeyValue
    {
        public readonly string Value;

        public LSLKeyValue(string value)
        {
            Value = value ?? string.Empty;
        }

        public LSLKeyValue(UUID id)
        {
            Value = id.ToString();
        }

        public override string ToString()
        {
            return Value;
        }
    }

    /// <summary>
    /// An LSL script list object. An immutable list.
    /// <para>
    /// <b>Keys are marked, never guessed.</b> A <c>key</c> and a <c>string</c> are both a .NET <c>string</c> at run time, so the list keeps a mark for each entry that is a key (<see cref="IsKey"/>, what
    /// <c>llGetListEntryType</c> answers <c>TYPE_KEY</c> for): set by the compiled code for an entry whose type in the script is <c>key</c> (the <c>list.key</c> instruction), by a host function that
    /// puts an <see cref="LSLKeyValue"/> in the list it builds, and carried by every operation that moves entries from one list to another. An entry is never a key because its text looks like a UUID.
    /// </para>
    /// </summary>
    public class LSLList : IEquatable<LSLList>
    {
        public const int MEM_OVERHEAD = 16;

        private List<object> _members;
        private object[] _membersArray;
        private int _memorySize;

        // One flag per entry, true for a key; null when no entry is a key (almost every list).
        private bool[] _keys;

        public int MemorySize
        {
            get
            {
                return _memorySize + MEM_OVERHEAD;
            }
        }

        public List<object> Members
        {
            get
            {
                return _members;
            }
        }

        /// <summary>
        /// Backwards compat
        /// </summary>
        public object[] Data
        {
            get
            {
                return _membersArray;
            }
            
        }

        public int Length
        {
            get
            {
                return _members.Count;
            }
        }

        private void SetMembersArray()
        {
            _membersArray = _members.ToArray();
        }

        public LSLList()
        {
            _members = new List<object>(0);
            SetMembersArray();
            _memorySize = 0;
        }

        public LSLList(List<object> members)
        {
            this.MembersInit(members);
            CalcMemSize();
        }

        public LSLList(List<object> members, int memorySize)
        {
            this.MembersInit(members);
            _memorySize = memorySize;
            CheckMemorySize();
        }

        /// <summary>A list of these entries in which the entries flagged in <paramref name="keys"/> are keys (null: none is). The array is not kept.</summary>
        public LSLList(object[] members, bool[] keys)
            : this(members)
        {
            if (keys != null && keys.Length == members.Length && Array.IndexOf(keys, true) >= 0)
            {
                bool[] marks = new bool[members.Length];
                for (int i = 0; i < marks.Length; i++)
                {
                    marks[i] = keys[i] || IsKey(i);
                }
                _keys = marks;
            }
        }

        private LSLList(List<object> members, int memorySize, bool[] keys)
            : this(members, memorySize)
        {
            if (keys != null && Array.IndexOf(keys, true) >= 0)
            {
                bool[] marks = new bool[members.Count];
                for (int i = 0; i < marks.Length; i++)
                {
                    marks[i] = keys[i] || IsKey(i);
                }
                _keys = marks;
            }
        }

        private void CheckMemorySize()
        {
            //TODO: this sucks, refactor it should reference max memory from somewhere else
            const int MAX_MEMORY = 0x20000;
            if (_memorySize > MAX_MEMORY)
            {
                throw new CheckException("Out of memory");
            }
        }

        public LSLList(LSLList other)
        {
            _members = other._members;
            _membersArray = other._membersArray;
            _memorySize = other._memorySize;
            _keys = other._keys;
        }

        public LSLList(object member)
        {
            _members = new List<object>(1);
            _members.Add(member);
            ResolveKeyValues();
            SetMembersArray();
            CalcMemSize();
        }

        public LSLList(object[] members)
        {
            _members = new List<object>(members.Length);
            _members.AddRange(members);
            _membersArray = members;
            if (ResolveKeyValues())
            {
                // An entry changed: the array the caller gave is not this list's.
                SetMembersArray();
            }
            CalcMemSize();
        }

        /// <summary>True when the entry at <paramref name="index"/> is a key (the list's own mark: see the class summary).</summary>
        public bool IsKey(int index)
        {
            return _keys != null && index >= 0 && index < _keys.Length && _keys[index];
        }

        /// <summary>True when any entry is a key.</summary>
        public bool HasKeys
        {
            get { return _keys != null; }
        }

        /// <summary>
        /// This list with the entry at <paramref name="index"/> marked as a key (a negative index counts from the end: -1 is the last entry); the same list when there is no such entry. What the
        /// <c>list.key</c> instruction does to the list a key was just put in.
        /// </summary>
        public LSLList WithKey(int index)
        {
            if (index < 0)
            {
                index = _members.Count + index;
            }
            if (index < 0 || index >= _members.Count || IsKey(index))
            {
                return this;
            }

            LSLList result = new LSLList(this);
            result._keys = _keys == null ? new bool[_members.Count] : (bool[])_keys.Clone();
            result._keys[index] = true;
            return result;
        }

        /// <summary>A copy of the key marks, one per entry, or null when no entry is a key: for a function that builds a list by moving entries about and hands the marks on with <see cref="LSLList(object[], bool[])"/>.</summary>
        public bool[] KeyMarks()
        {
            return _keys == null ? null : (bool[])_keys.Clone();
        }

        /// <summary>The list of this one's entries at these positions, in this order (a position may repeat), each with its key mark; a position outside the list is skipped.</summary>
        public LSLList Select(IEnumerable<int> positions)
        {
            List<object> picked = new List<object>();
            List<bool> marks = new List<bool>();
            foreach (int position in positions)
            {
                if (position >= 0 && position < _members.Count)
                {
                    picked.Add(_members[position]);
                    marks.Add(IsKey(position));
                }
            }
            return new LSLList(picked.ToArray(), marks.ToArray());
        }

        /// <summary>The key marks of this list's entries <paramref name="start"/> to <paramref name="start"/> + <paramref name="count"/> - 1, null when none is a key.</summary>
        internal bool[] KeysOf(int start, int count)
        {
            if (_keys == null || count <= 0)
            {
                return null;
            }
            bool[] part = new bool[count];
            bool any = false;
            for (int i = 0; i < count; i++)
            {
                part[i] = _keys[start + i];
                any |= part[i];
            }
            return any ? part : null;
        }

        /// <summary>The marks of a list made of this one's entries followed by another's, null when none is a key.</summary>
        private static bool[] JoinKeys(LSLList first, LSLList second)
        {
            if (first._keys == null && second._keys == null)
            {
                return null;
            }
            bool[] joined = new bool[first.Length + second.Length];
            if (first._keys != null)
            {
                Array.Copy(first._keys, 0, joined, 0, first.Length);
            }
            if (second._keys != null)
            {
                Array.Copy(second._keys, 0, joined, first.Length, second.Length);
            }
            return joined;
        }

        /// <summary>The marks of <paramref name="keys"/> (an entry each for <paramref name="count"/> entries, or null) with one more entry in front (<paramref name="first"/>) or behind, null when none is a key.</summary>
        private static bool[] WithOne(bool isKey, bool[] keys, int count, bool first)
        {
            if (!isKey && keys == null)
            {
                return null;
            }
            bool[] joined = new bool[count + 1];
            if (keys != null)
            {
                Array.Copy(keys, 0, joined, first ? 1 : 0, count);
            }
            joined[first ? 0 : count] = isKey;
            return joined;
        }

        /// <summary>Replaces each <see cref="LSLKeyValue"/> among <see cref="_members"/> by its text and marks the entry as a key. Returns whether any was there.</summary>
        private bool ResolveKeyValues()
        {
            bool any = false;
            for (int i = 0; i < _members.Count; i++)
            {
                if (_members[i] is LSLKeyValue key)
                {
                    if (!any)
                    {
                        // Never change the caller's own list.
                        _members = new List<object>(_members);
                        _keys = new bool[_members.Count];
                        any = true;
                    }
                    _keys[i] = true;
                    _members[i] = key.Value;
                }
            }
            return any;
        }

        private void CalcMemSize()
        {
            _memorySize = Util.MemoryCalc.CalcSizeOf(_members);
            CheckMemorySize();
        }

        private void MembersInit(List<object> members)
        {
            _members = members;
            ResolveKeyValues();
            SetMembersArray();
        }

        /// <summary>
        /// Prepends the given list to this list
        /// </summary>
        /// <param name="list"></param>
        /// <returns></returns>
        public LSLList Prepend(LSLList list)
        {
            List<object> newList = new List<object>(list.Members);
            newList.AddRange(_members);

            return new LSLList(newList, this._memorySize + list._memorySize, JoinKeys(list, this));
        }

        /// <summary>
        /// Appends the given list to this list
        /// </summary>
        /// <param name="list"></param>
        /// <returns></returns>
        public LSLList Append(LSLList list)
        {
            List<object> newList = new List<object>(_members);
            newList.AddRange(list.Members);

            return new LSLList(newList, this._memorySize + list._memorySize, JoinKeys(this, list));
        }

        /// <summary>
        /// Same as append
        /// </summary>
        /// <param name="l"></param>
        /// <param name="r"></param>
        /// <returns></returns>
        public static LSLList operator +(LSLList l, LSLList r)
        {
            return l.Append(r);
        }

        /// <summary>
        /// Prepends the given object to this list
        /// </summary>
        /// <param name="obj"></param>
        /// <returns>The new list with the object prepended</returns>
        public LSLList Prepend(object obj)
        {
            if (obj is LSLList)
            {
                return this.Prepend((LSLList)obj);
            }
            else
            {
                bool isKey = obj is LSLKeyValue;
                if (isKey)
                {
                    obj = ((LSLKeyValue)obj).Value;
                }
                List<object> newList = new List<object>(_members.Count + 1);
                newList.Add(obj);
                newList.AddRange(_members);

                return new LSLList(newList, _memorySize + Util.MemoryCalc.CalcSizeOf(obj), WithOne(isKey, _keys, _members.Count, true));
            }
        }

        /// <summary>
        /// Appends the given object onto this list
        /// </summary>
        /// <param name="obj"></param>
        /// <returns>The new list with the object appended</returns>
        public LSLList Append(object obj)
        {
            if (obj is LSLList)
            {
                return this.Append((LSLList)obj);
            }
            else
            {
                bool isKey = obj is LSLKeyValue;
                if (isKey)
                {
                    obj = ((LSLKeyValue)obj).Value;
                }
                List<object> newList = new List<object>(_members.Count + 1);
                newList.AddRange(_members);
                newList.Add(obj);

                return new LSLList(newList, _memorySize + Util.MemoryCalc.CalcSizeOf(obj), WithOne(isKey, _keys, _members.Count, false));
            }
        }

        public override string ToString()
        {
            StringBuilder str = new StringBuilder("[");

            for (int i = 0; i < _members.Count; ++i)
            {
                if (i != 0) str.Append(",");
                str.Append(_members[i]);
            }

            str.Append("]");

            return str.ToString();
        }

        public LSLList GetSublist(int start, int end)
        {
            object[] ret;

            // Take care of neg start or end's
            // NOTE that either index may still be negative after
            // adding the length, so we must take additional
            // measures to protect against this. Note also that
            // after normalisation the negative indices are no
            // longer relative to the end of the list.

            if (start < 0)
            {
                start = _members.Count + start;
            }

            if (end < 0)
            {
                end = _members.Count + end;
            }

            // The conventional case is start <= end
            // NOTE that the case of an empty list is
            // dealt with by the initial test. Start
            // less than end is taken to be the most
            // common case.

            if (start <= end)
            {

                // Start sublist beyond length
                // Also deals with start AND end still negative
                if (start >= _members.Count || end < 0)
                {
                    return new LSLList();
                }

                // Sublist extends beyond the end of the supplied list
                if (end >= _members.Count)
                {
                    end = _members.Count - 1;
                }

                // Sublist still starts before the beginning of the list
                if (start < 0)
                {
                    start = 0;
                }

                ret = new object[end - start + 1];
                _members.CopyTo(start, ret, 0, end - start + 1);
                
                return new LSLList(ret, KeysOf(start, end - start + 1));

            }

            // Deal with the segmented case: 0->end + start->EOL

            else
            {

                LSLList result = null;

                // If end is negative, then prefix list is empty
                if (end < 0)
                {
                    result = new LSLList();
                    // If start is still negative, then the whole of
                    // the existing list is returned. This case is
                    // only admitted if end is also still negative.
                    if (start < 0)
                    {
                        return this;
                    }

                }
                else
                {
                    result = GetSublist(0, end);
                }

                // If start is outside of list, then just return
                // the prefix, whatever it is.
                if (start >= _members.Count)
                {
                    return result;
                }

                return result + GetSublist(start, Data.Length);

            }
        }

        public Vector3 GetVector3Item(int index)
        {
            if (index >= _members.Count || index < 0)
            {
                return Vector3.Zero;
            }

            if (_members[index] is Vector3)
            {
                return (Vector3)_members[index];
            }
            else if (_members[index] is string)
            {
                Vector3 ret;
                if (Vector3.TryParse((string)_members[index], out ret))
                {
                    return ret;
                }
            }
            
            return Vector3.Zero;
        }

        public Quaternion GetQuaternionItem(int index)
        {
            if (index >= _members.Count || index < 0)
            {
                return Quaternion.Identity;
            }

            if (_members[index] is Quaternion)
            {
                return (Quaternion)_members[index];
            }
            else if (_members[index] is string)
            {
                Quaternion ret;
                if (Quaternion.TryParse((string)_members[index], out ret))
                {
                    return ret;
                }
            }

            return Quaternion.Identity;
        }

        public float GetLSLFloatItem(int index)
        {
            if (index >= _members.Count || index < 0)
            {
                return 0.0f;
            }

            if (_members[index] is float)
            {
                return (float)_members[index];
            }
            else if (_members[index] is int)
            {
                return (float)(int)_members[index];
            }
            else if (_members[index] is string)
            {
                return Util.Encoding.CastToFloat((string)_members[index]);
            }
            
            return 0.0f;
        }

        public int GetLSLIntegerItem(int index)
        {
            if (index >= _members.Count || index < 0)
            {
                return 0;
            }

            if (_members[index] is int)
            {
                return (int)_members[index];
            }
            else if (_members[index] is float)
            {
                return (int)(float)_members[index];
            }
            else if (_members[index] is string)
            {
                return Util.Encoding.CastToInt((string)_members[index]);
            }
            
            return 0;
        }

        public string GetLSLStringItem(int index)
        {
            if (index >= _members.Count || index < 0)
            {
                return string.Empty;
            }

            if (_members[index] is string)
            {
                return (string)_members[index];
            }
            else if (_members[index] is float)
            {
                return Util.Encoding.FloatToStringWith6FractionalDigits((float)_members[index]);
            }
            else if (_members[index] is Vector3)
            {
                return Util.Encoding.Vector3ToStringWith6FractionalDigits((Vector3)_members[index]);
            }
            else if (_members[index] is Quaternion)
            {
                return Util.Encoding.QuaternionToStringWith6FractionalDigits((Quaternion)_members[index]);
            }
            else
            {
                return _members[index].ToString();
            }
        }

        private static float QuatMag(Quaternion q)
        {
            return (float)Math.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
        }

        private static int compare(object left, object right, int ascending)
        {
            if (!left.GetType().Equals(right.GetType()))
            {
                // unequal types are always "equal" for comparison purposes.
                // this way, the bubble sort will never swap them, and we'll
                // get that feathered effect we're looking for
                return 0;
            }

            int ret = 0;

            if (left is string)
            {
                string l = (string)left;
                string r = (string)right;
                ret = String.CompareOrdinal(l, r);
            }
            else if (left is int)
            {
                int l = (int)left;
                int r = (int)right;
                ret = Math.Sign(l - r);
            }
            else if (left is float)
            {
                float l = (float)left;
                float r = (float)right;
                ret = Math.Sign(l - r);
            }
            else if (left is Vector3)
            {
                Vector3 l = (Vector3)left;
                Vector3 r = (Vector3)right;
                ret = Math.Sign(Vector3.Mag(l) - Vector3.Mag(r));
            }
            else if (left is Quaternion)
            {
                Quaternion l = (Quaternion)left;
                Quaternion r = (Quaternion)right;
                ret = Math.Sign(QuatMag(l) - QuatMag(r));
            }

            if (ascending == 0)
            {
                ret = 0 - ret;
            }

            return ret;
        }

        class HomogeneousComparer : IComparer
        {
            public HomogeneousComparer()
            {
            }

            public int Compare(object lhs, object rhs)
            {
                return compare(lhs, rhs, 1);
            }
        }

        public LSLList Sort(int stride, int ascending)
        {
            if (Data.Length == 0)
                return new LSLList(); // Don't even bother

            object[] ret = new object[Data.Length];
            Array.Copy(Data, 0, ret, 0, Data.Length);
            // The key marks travel with their entries.
            bool[] retKeys = _keys == null ? null : (bool[])_keys.Clone();

            if (stride <= 0)
            {
                stride = 1;
            }

            // we can optimize here in the case where stride == 1 and the list
            // consists of homogeneous types

            if (stride == 1)
            {
                bool homogeneous = true;
                int index;
                for (index = 1; index < Data.Length; index++)
                {
                    if (!Data[0].GetType().Equals(Data[index].GetType()))
                    {
                        homogeneous = false;
                        break;
                    }
                }

                if (homogeneous)
                {
                    if (retKeys != null)
                    {
                        Array.Sort(ret, retKeys, new HomogeneousComparer());
                    }
                    else
                    {
                        Array.Sort(ret, new HomogeneousComparer());
                    }
                    if (ascending == 0)
                    {
                        Array.Reverse(ret);
                        if (retKeys != null)
                        {
                            Array.Reverse(retKeys);
                        }
                    }
                    return new LSLList(ret, retKeys);
                }
            }

            // Because of the desired type specific feathered sorting behavior
            // requried by the spec, we MUST use a non-optimized bubble sort here.
            // Anything else will give you the incorrect behavior.

            // begin bubble sort...
            int i;
            int j;
            int k;
            int n = Data.Length;

            for (i = 0; i < (n - stride); i += stride)
            {
                for (j = i + stride; j < n; j += stride)
                {
                    if (compare(ret[i], ret[j], ascending) > 0)
                    {
                        for (k = 0; k < stride; k++)
                        {
                            object tmp = ret[i + k];
                            ret[i + k] = ret[j + k];
                            ret[j + k] = tmp;
                            if (retKeys != null)
                            {
                                bool tmpKey = retKeys[i + k];
                                retKeys[i + k] = retKeys[j + k];
                                retKeys[j + k] = tmpKey;
                            }
                        }
                    }
                }
            }

            // end bubble sort

            return new LSLList(ret, retKeys);
        }

        public static LSLList ToFloatList(LSLList src)
        {
            List<object> ret = new List<object>();
            float entry = 0;
            for (int i = 0; i < src.Data.Length; i++)
            {
                if (float.TryParse(src.Data[i].ToString(), out entry))
                {
                    ret.Add(entry);
                }
            }
            return new LSLList(ret, ret.Count * Util.MemoryCalc.CalcSizeOf(entry));
        }

        public class AlphaCompare : IComparer
        {
            int IComparer.Compare(object x, object y)
            {
                return string.CompareOrdinal(x.ToString(), y.ToString());
            }
        }

        public class NumericComparer : IComparer
        {
            int IComparer.Compare(object x, object y)
            {
                float a;
                float b;
                if (!float.TryParse(x.ToString(), out a))
                {
                    a = 0.0f;
                }
                if (!float.TryParse(y.ToString(), out b))
                {
                    b = 0.0f;
                }
                if (a < b)
                {
                    return -1;
                }
                else if (a == b)
                {
                    return 0;
                }
                else
                {
                    return 1;
                }
            }
        }

        public float Sum()
        {
            float sum = 0;
            float entry;
            for (int i = 0; i < Data.Length; i++)
            {
                if (float.TryParse(Data[i].ToString(), out entry))
                {
                    sum = sum + entry;
                }
            }
            return sum;
        }

        public float SumSqrs()
        {
            float sum = 0;
            float entry;
            for (int i = 0; i < Data.Length; i++)
            {
                if (float.TryParse(Data[i].ToString(), out entry))
                {
                    sum = sum + (float)Math.Pow(entry, 2);
                }
            }
            return sum;
        }

        public float Min()
        {
            float minimum = float.PositiveInfinity;
            float entry;
            for (int i = 0; i < Data.Length; i++)
            {
                if (float.TryParse(Data[i].ToString(), out entry))
                {
                    if (entry < minimum) minimum = entry;
                }
            }
            return minimum;
        }

        public float Max()
        {
            float maximum = float.NegativeInfinity;
            float entry;
            for (int i = 0; i < Data.Length; i++)
            {
                if (float.TryParse(Data[i].ToString(), out entry))
                {
                    if (entry > maximum) maximum = entry;
                }
            }
            return maximum;
        }

        public float Range()
        {
            return (this.Max() / this.Min());
        }

        public int NumericLength()
        {
            int count = 0;
            float entry;
            for (int i = 0; i < Data.Length; i++)
            {
                if (float.TryParse(Data[i].ToString(), out entry))
                {
                    count++;
                }
            }
            return count;
        }

        public float Mean()
        {
            return (this.Sum() / this.NumericLength());
        }

        public void NumericSort()
        {
            IComparer Numeric = new NumericComparer();
            Array.Sort(Data, Numeric);
            _keys = null; // sorted in place: the entries moved, and the marks did not
        }

        public void AlphaSort()
        {
            IComparer Alpha = new AlphaCompare();
            Array.Sort(Data, Alpha);
            _keys = null; // sorted in place: the entries moved, and the marks did not
        }

        public float Median()
        {
            return Qi(0.5f);
        }

        public float GeometricMean()
        {
            float ret = 1.0f;
            LSLList nums = ToFloatList(this);
            for (int i = 0; i < nums.Data.Length; i++)
            {
                ret *= (float)nums.Data[i];
            }
            return (float)Math.Exp(Math.Log(ret) / (float)nums.Data.Length);
        }

        public float HarmonicMean()
        {
            float ret = 0.0f;
            LSLList nums = ToFloatList(this);
            for (int i = 0; i < nums.Data.Length; i++)
            {
                ret += 1.0f / (float)nums.Data[i];
            }
            return ((float)nums.Data.Length / ret);
        }

        public float Variance()
        {
            float s = 0;
            LSLList num = ToFloatList(this);
            for (int i = 0; i < num.Data.Length; i++)
            {
                s += (float)Math.Pow((float)num.Data[i], 2);
            }
            return (s - num.Data.Length * (float)Math.Pow(num.Mean(), 2)) / (num.Data.Length - 1);
        }

        public float StdDev()
        {
            return (float)Math.Sqrt(this.Variance());
        }

        public float Qi(float i)
        {
            LSLList j = this;
            j.NumericSort();

            if (Math.Ceiling(this.Length * i) == this.Length * i)
            {
                return (float)((float)j.Data[(int)(this.Length * i - 1)] + (float)j.Data[(int)(this.Length * i)]) / 2;
            }
            else
            {
                return (float)j.Data[((int)(Math.Ceiling(this.Length * i))) - 1];
            }
        }

        public VarType GetItemType(int index)
        {
            if (index >= _members.Count || index < 0)
            {
                return VarType.Void;
            }

            return RuntimeMirror.VarTypeFromRuntimeType(_members[index].GetType());
        }

        public LSLList DeleteSublist(int start, int end)
        {
            // Not an easy one
            // If start <= end, remove that part
            // if either is negative, count from the end of the array
            // if the resulting start > end, remove all BUT that part

            object[] ret;

            if (start < 0)
                start = Data.Length + start;

            if (start < 0)
                start = 0;

            if (end < 0)
                end = Data.Length + end;
            if (end < 0)
                end = 0;

            if (start > end)
            {
                if (end >= Data.Length)
                    return new LSLList(new Object[0]);

                if (start >= Data.Length)
                    start = Data.Length - 1;

                return GetSublist(end, start);
            }

            // start >= 0 && end >= 0 here
            if (start >= Data.Length)
            {
                ret = new Object[Data.Length];
                Array.Copy(Data, 0, ret, 0, Data.Length);

                return new LSLList(ret, _keys);
            }

            if (end >= Data.Length)
                end = Data.Length - 1;

            // now, this makes the math easier
            int remove = end + 1 - start;

            ret = new Object[Data.Length - remove];
            if (ret.Length == 0)
                return new LSLList(ret);

            int src;
            int dest = 0;
            bool[] keptKeys = _keys == null ? null : new bool[ret.Length];

            for (src = 0; src < Data.Length; src++)
            {
                if (src < start || src > end)
                {
                    if (keptKeys != null)
                        keptKeys[dest] = _keys[src];
                    ret[dest++] = Data[src];
                }
            }

            return new LSLList(ret, keptKeys);
        }

        #region IEquatable<LSLList> Members

        public bool Equals(LSLList other)
        {
            if (other.Length != this.Length)
            {
                return false;
            }

            for (int i = 0; i < _members.Count; i++)
            {
                if (!this.Members[i].Equals(other.Members[i]))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object obj)
        {
            LSLList other = obj as LSLList;
            if (other == null)
            {
                return false;
            }

            return this.Equals(other);
        }

        public override int GetHashCode()
        {
            // Equal lists have equal lengths, which is all a hash has to respect.
            return Length;
        }

        #endregion
    }
}
