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
        /// <summary>The most records <c>llListSortStrided</c> sorts: its sort is quadratic, as the wiki says Second Life's is, and a list's length is a script's to choose.</summary>
        internal const int ListSortStridedMaxRecords = 10000;

        public LSL_List llList2ListSlice(LSL_List src, int start_index, int end_index, int stride, int slice_index)
        {
            int length = src.Length;
            if (stride < 1)
                stride = 1;
            long slice = slice_index < 0 ? (long)slice_index + stride : slice_index;
            if (length == 0 || slice < 0 || slice >= stride)
                return new LSL_List();

            long from = start_index < 0 ? (long)start_index + length : start_index;
            long to = end_index < 0 ? (long)end_index + length : end_index;
            List<object> result = new List<object>();
            if (from <= to)
                TakeSlices(result, src.Data, from, to, stride, slice);
            else
            {
                // start after end: everything except the entries between them (an end before the list's first entry leaves only the part from start).
                if (to >= 0)
                    TakeSlices(result, src.Data, 0, to, stride, slice);
                TakeSlices(result, src.Data, from, length - 1, stride, slice);
            }
            return new LSL_List(result.ToArray());
        }

        /// <summary>One entry of each stride that starts in [from, to], the strides counted from <paramref name="from"/>; an entry that is not in the list is left out.</summary>
        private static void TakeSlices(List<object> result, object[] data, long from, long to, int stride, long slice)
        {
            long first = from;
            if (from + slice < 0)
                first = from + ((-(from + slice) + stride - 1) / stride) * stride;
            for (long p = first; p <= to && p + slice < data.Length; p += stride)
                result.Add(data[p + slice]);
        }

        public int llListFindStrided(LSL_List src, LSL_List test, int start_index, int end_index, int stride)
        {
            if (test.Length == 0)
                return 0;
            int length = src.Length;
            if (stride < 1)
                stride = 1;

            long from = start_index < 0 ? (long)start_index + length : start_index;
            long to = end_index < 0 ? (long)end_index + length : end_index;
            if (to >= length)
                to = length - 1;
            long first = from;
            if (from < 0)
                first = from + ((-from + stride - 1) / stride) * stride;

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
            if (test.Length == 0)
            {
                // The wiki: an empty test list matches everywhere, so the instance is the index (and an empty list's is 0).
                if (src.Length == 0)
                    return 0;
                if (instance >= 0)
                    return instance;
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
            if (length / stride > ListSortStridedMaxRecords)
            {
                ScriptShoutError("llListSortStrided: the list is too long to sort");
                return src;
            }

            object[] sorted = (object[])src.Data.Clone();
            bool up = ascending == 1;
            // The wiki's sort is a selection sort that never swaps entries of different types, so that each type ends up in its own run: the same shape as llListSort's.
            for (int i = 0; i < length - stride; i += stride)
            {
                for (int j = i + stride; j < length; j += stride)
                {
                    if (CompareSortKeys(sorted[i + (int)key], sorted[j + (int)key], up) > 0)
                    {
                        for (int k = 0; k < stride; k++)
                        {
                            object t = sorted[i + k];
                            sorted[i + k] = sorted[j + k];
                            sorted[j + k] = t;
                        }
                    }
                }
            }
            return new LSL_List(sorted);
        }

        /// <summary>Strings by code unit (ordinal), numbers as numbers (no overflow), vectors by magnitude; rotations and entries of different types are never out of order.</summary>
        private static int CompareSortKeys(object left, object right, bool ascending)
        {
            int result = 0;
            if (left is string ls && right is string rs)
                result = Math.Sign(string.CompareOrdinal(ls, rs));
            else if (left is int li && right is int ri)
                result = li.CompareTo(ri);
            else if (left is float lf && right is float rf)
                result = lf.CompareTo(rf);
            else if (left is LSL_Vector lv && right is LSL_Vector rv)
                result = Vector3.Mag(lv).CompareTo(Vector3.Mag(rv));
            return ascending ? result : -result;
        }
    }
}
