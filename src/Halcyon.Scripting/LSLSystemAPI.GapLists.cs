// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using LibreMetaverse;
using LSL_List = Halcyon.Phlox.Types.LSLList;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The list functions of the LSL gap check (docs/lsl-coverage.md): <c>llList2ListSlice</c>, <c>llListFindStrided</c>, <c>llListFindListNext</c> and <c>llListSortStrided</c>. Every index is
    /// a <c>long</c> while it is worked out and every loop starts at the first position that can matter, so a hostile <c>start</c>, <c>end</c>, <c>stride</c> or <c>instance</c> (the extreme integers)
    /// costs no more than a list's own length.
    /// </summary>
    public partial class LSLSystemAPI
    {
        public LSL_List llList2ListSlice(LSL_List src, int start_index, int end_index, int stride, int slice_index)
        {
            int length = src.Length;
            if (stride == 0)
                return new LSL_List();   // Second Life (beta grid, case slice-0-m1-0-0): the empty list; a negative stride was not measured and is read as 1
            if (stride < 1)
                stride = 1;
            long slice = slice_index < 0 ? (long)slice_index + stride : slice_index;
            if (length == 0 || slice < 0 || slice >= stride)
                return new LSL_List();

            long from = start_index < 0 ? (long)start_index + length : start_index;
            long to = end_index < 0 ? (long)end_index + length : end_index;
            List<int> result = new List<int>();
            if (from <= to)
                TakeSlices(result, length, from, to, stride, slice);
            else
            {
                // start after end: everything except the entries between them (an end before the list's first entry leaves only the part from start).
                if (to >= 0)
                    TakeSlices(result, length, 0, to, stride, slice);
                TakeSlices(result, length, from, length - 1, stride, slice);
            }
            return src.Select(result);
        }

        /// <summary>
        /// One entry of each stride, the strides counted from <paramref name="from"/>; the entry must lie in [from, to] (Second Life, beta grid, case slice-0-3-3-1: with an end of 3 the stride that
        /// starts at 3 does not give its entry 4) and in the list.
        /// </summary>
        private static void TakeSlices(List<int> result, int length, long from, long to, int stride, long slice)
        {
            long first = from;
            if (from + slice < 0)
                first = from + ((-(from + slice) + stride - 1) / stride) * stride;
            for (long p = first; p + slice <= to && p + slice < length; p += stride)
                result.Add((int)(p + slice));
        }

        public int llListFindStrided(LSL_List src, LSL_List test, int start_index, int end_index, int stride)
        {
            int length = src.Length;
            if (stride < 1)
                stride = 1;

            long from = start_index < 0 ? (long)start_index + length : start_index;
            if (from < 0)
                return -1;   // Second Life (beta grid, case findstrided-start-m20): a start before the list finds nothing
            long to = end_index < 0 ? (long)end_index + length : end_index;
            if (to >= length)
                to = length - 1;
            if (test.Length == 0)
                return from <= to ? (int)from : -1;   // an empty test matches where the range starts (case findstrided-empty-test: start 3 gives 3); in an empty list there is no range
            long first = from;

            // A match lies wholly inside the range, and starts on a position of the stride.
            for (long p = first; p + test.Length - 1 <= to; p += stride)
            {
                if (MatchesAt(src, test, (int)p))
                    return (int)p;
            }
            return -1;
        }

        private static bool MatchesAt(LSL_List src, LSL_List test, int at)
        {
            for (int j = 0; j < test.Length; j++)
            {
                if (!src.Data[at + j].Equals(test.Data[j]))
                    return false;
            }
            return true;
        }

        public int llListFindListNext(LSL_List src, LSL_List test, int instance)
        {
            if (src.Length == 0)
                return -1;   // Second Life (beta grid, case findnext-empty-both): nothing matches in an empty list, not even an empty test
            if (test.Length == 0)
            {
                // An empty test list matches everywhere, so the instance is the index, no further than the end of the list (case findnext-empty-test-9: instance 9 of three gives 3).
                if (instance >= 0)
                    return Math.Min(instance, src.Length);
                long fromEnd = (long)src.Length + instance;
                return fromEnd >= 0 ? (int)fromEnd : -1;
            }
            if (test.Length > src.Length)
                return -1;

            int last = src.Length - test.Length;
            if (instance >= 0)
            {
                long skip = instance;
                for (int i = 0; i <= last; i++)
                {
                    if (MatchesAt(src, test, i) && skip-- == 0)
                        return i;
                }
            }
            else
            {
                long skip = -(long)instance - 1;
                for (int i = last; i >= 0; i--)
                {
                    if (MatchesAt(src, test, i) && skip-- == 0)
                        return i;
                }
            }
            return -1;
        }

        public LSL_List llListSortStrided(LSL_List src, int stride, int stride_index, int ascending)
        {
            if (stride < 1)
                stride = 1;
            int length = src.Length;
            if (length == 0)
                return new LSL_List();
            if (length % stride != 0)
                return src;
            long key = stride_index < 0 ? (long)stride_index + stride : stride_index;
            if (key < 0 || key >= stride)
                return new LSL_List();
            int keyColumn = (int)key;
            int records = length / stride;
            bool up = ascending == 1;   // exactly 1 ascends; 0, 2, -1 and the rest descend (Second Life, beta grid, cases sortstrided-asc-2 and sortstrided-asc-m1)

            // The wiki's sort never swaps keys of different types, so each key keeps the type of its place, and the entries of one type are sorted among the places of that type: the same shape as
            // llListSort's. The old exchange sort (quadratic, and no list limit was safe against it) did exactly that; this does it for each type at once, in O(n log n), and keeps records with equal
            // keys in their order (the exchange sort did not). Rotations, and any key that is not a string, integer, float or vector, are never out of order: they stay where they are.
            List<int>[] places = new List<int>[KeyKinds];
            for (int r = 0; r < records; r++)
            {
                int kind = KeyKindOf(src.Data[r * stride + keyColumn]);
                if (kind >= 0)
                    (places[kind] ??= new List<int>()).Add(r);
            }

            object[] sorted = (object[])src.Data.Clone();
            bool[] sourceKeys = src.KeyMarks();
            bool[] sortedKeys = sourceKeys == null ? null : (bool[])sourceKeys.Clone();
            for (int kind = 0; kind < KeyKinds; kind++)
            {
                List<int> slots = places[kind];
                if (slots == null || slots.Count < 2)
                    continue;
                object[] keys = new object[slots.Count];
                for (int i = 0; i < keys.Length; i++)
                    keys[i] = src.Data[slots[i] * stride + keyColumn];
                int[] order = new int[keys.Length];
                for (int i = 0; i < order.Length; i++)
                    order[i] = i;

                // The record number breaks a tie, so that the order is total and equal keys stay in order, ascending or descending.
                int kindOfThese = kind;
                Array.Sort(order, (a, b) =>
                {
                    int c = CompareKeys(kindOfThese, keys[a], keys[b]);
                    return c != 0 ? (up ? c : -c) : a.CompareTo(b);
                });

                for (int i = 0; i < order.Length; i++)
                {
                    Array.Copy(src.Data, slots[order[i]] * stride, sorted, slots[i] * stride, stride);
                    if (sourceKeys != null)
                        Array.Copy(sourceKeys, slots[order[i]] * stride, sortedKeys, slots[i] * stride, stride);
                }
            }
            return new LSL_List(sorted, sortedKeys);
        }

        private const int KeyKinds = 4;

        /// <summary>0 string, 1 integer, 2 float, 3 vector; -1 for what is never out of order (a rotation, or anything else).</summary>
        private static int KeyKindOf(object key)
        {
            if (key is string)
                return 0;
            if (key is int)
                return 1;
            if (key is float)
                return 2;
            if (key is LSL_Vector)
                return 3;
            return -1;
        }

        /// <summary>Strings by code unit (ordinal), numbers as numbers (no overflow), vectors by magnitude; the two keys are of the kind given.</summary>
        private static int CompareKeys(int kind, object left, object right)
        {
            switch (kind)
            {
                case 0:
                    return Math.Sign(string.CompareOrdinal((string)left, (string)right));
                case 1:
                    return ((int)left).CompareTo((int)right);
                case 2:
                    return ((float)left).CompareTo((float)right);
                default:
                    return Vector3.Mag((LSL_Vector)left).CompareTo(Vector3.Mag((LSL_Vector)right));
            }
        }
    }
}
