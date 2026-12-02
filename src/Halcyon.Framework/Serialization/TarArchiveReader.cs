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
using System.IO;
using System.Reflection;
using System.Text;
using log4net;

namespace Halcyon.Framework.Serialization
{
    /// <summary>An entry, or the entries together, are larger than the limits set on the reader (a hostile or mistaken archive must not make the process read without bound).</summary>
    public sealed class TarLimitExceededException : IOException
    {
        public TarLimitExceededException()
            : base("The archive is larger than the limit.")
        {
        }
    }

    /// <summary>
    /// Temporary code to do the bare minimum required to read a tar archive for our purposes
    /// </summary>
    public class TarArchiveReader
    {
        //private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public enum TarEntryType
        {
            TYPE_UNKNOWN = 0,
            TYPE_NORMAL_FILE = 1,
            TYPE_HARD_LINK = 2,
            TYPE_SYMBOLIC_LINK = 3,
            TYPE_CHAR_SPECIAL = 4,
            TYPE_BLOCK_SPECIAL = 5,
            TYPE_DIRECTORY = 6,
            TYPE_FIFO = 7,
            TYPE_CONTIGUOUS_FILE = 8,
        }

        protected static ASCIIEncoding m_asciiEncoding = new ASCIIEncoding();

        /// <summary>The longest entry name, in UTF-8 bytes, the reader takes (a GNU long-name entry): a longer one is <see cref="TarLimitExceededException"/>. The writer refuses a name over it, so no archive it writes is one the reader refuses.</summary>
        public const int MaxEntryNameBytes = 4096;

        /// <summary>The names and the text of entries: UTF-8, so that a name with an accent, a script or an emoji in it is not written as question marks (brief 62).</summary>
        protected static readonly UTF8Encoding m_utf8Encoding = new UTF8Encoding(false);

        /// <summary>
        /// Binary reader for the underlying stream
        /// </summary>
        protected BinaryReader m_br;

        private long m_total;

        /// <summary>The most bytes one entry may hold (the size its header declares): more is <see cref="TarLimitExceededException"/> before anything is allocated. Default: no limit.</summary>
        public long MaxEntryBytes { get; set; } = long.MaxValue;

        /// <summary>
        /// For a caller that wants only the start of some entries: given an entry's path, the most bytes of it to <b>keep</b> (0 for none). The rest of the entry is read and thrown away in chunks, so it is
        /// never held, and the reader is left at the next header. <see cref="ReadEntry"/> still returns a non-null array (empty for 0), because null is the end of the archive; a caller that gets
        /// as many bytes as it asked to keep knows the entry may be longer. <see cref="MaxEntryBytes"/> and <see cref="MaxTotalBytes"/> still count the whole entry. Default: keep all.
        /// </summary>
        public System.Func<string, int> RetainLimit { get; set; }

        /// <summary>The most bytes the entries may hold together (what a gzip bomb makes the reader produce). Default: no limit.</summary>
        public long MaxTotalBytes { get; set; } = long.MaxValue;

        /// <summary>
        /// Used to trim off null chars
        /// </summary>
        protected char[] m_nullCharArray = new char[] { '\0' };

        /// <summary>
        /// Generate a tar reader which reads from the given stream.
        /// </summary>
        /// <param name="s"></param>
        public TarArchiveReader(Stream s)
        {
            m_br = new BinaryReader(s);
        }

        /// <summary>
        /// Read the next entry in the tar file.
        /// </summary>
        /// <param name="filePath"></param>
        /// <returns>the data for the entry.  Returns null if there are no more entries</returns>
        public byte[] ReadEntry(out string filePath, out TarEntryType entryType)
        {
            filePath = String.Empty;
            entryType = TarEntryType.TYPE_UNKNOWN;
            TarHeader header = ReadHeader();

            if (null == header)
                return null;

            entryType = header.EntryType;
            filePath = header.FilePath;
            if (header.FileSize < 0 || header.FileSize > MaxEntryBytes || (m_total += header.FileSize) > MaxTotalBytes)
                throw new TarLimitExceededException();
            int keep = RetainLimit == null ? int.MaxValue : System.Math.Max(0, RetainLimit(filePath));
            return ReadData(header.FileSize, keep);
        }

        /// <summary>
        /// Read the next 512 byte chunk of data as a tar header.
        /// </summary>
        /// <returns>A tar header struct.  null if we have reached the end of the archive.</returns>
        protected TarHeader ReadHeader()
        {
            byte[] header = m_br.ReadBytes(512);

            // If we've reached the end of the archive we'll be in null block territory, which means
            // the next byte will be 0
            if (header.Length < 1 || header[0] == 0)
                return null;

            TarHeader tarHeader = new TarHeader();

            // If we're looking at a GNU tar long link then extract the long name and pull up the next header
            if (header[156] == (byte)'L')
            {
                int longNameLength = ConvertOctalBytesToDecimal(header, 124, 11);
                if (longNameLength < 0 || longNameLength > MaxEntryNameBytes)
                    throw new TarLimitExceededException();
                tarHeader.FilePath = m_utf8Encoding.GetString(ReadData(longNameLength)).TrimEnd('\0');
                //m_log.DebugFormat("[TAR ARCHIVE READER]: Got long file name {0}", tarHeader.FilePath);
                header = m_br.ReadBytes(512);
            }
            else
            {
                tarHeader.FilePath = m_utf8Encoding.GetString(header, 0, 100);
                tarHeader.FilePath = tarHeader.FilePath.Trim(m_nullCharArray);
                //m_log.DebugFormat("[TAR ARCHIVE READER]: Got short file name {0}", tarHeader.FilePath);
            }

            tarHeader.FileSize = ConvertOctalBytesToDecimal(header, 124, 11);

            switch (header[156])
            {
                case 0:
                    tarHeader.EntryType = TarEntryType.TYPE_NORMAL_FILE;
                    break;
                case (byte)'0':
                    tarHeader.EntryType = TarEntryType.TYPE_NORMAL_FILE;
                break;
                case (byte)'1':
                    tarHeader.EntryType = TarEntryType.TYPE_HARD_LINK;
                break;
                case (byte)'2':
                    tarHeader.EntryType = TarEntryType.TYPE_SYMBOLIC_LINK;
                break;
                case (byte)'3':
                    tarHeader.EntryType = TarEntryType.TYPE_CHAR_SPECIAL;
                break;
                case (byte)'4':
                    tarHeader.EntryType = TarEntryType.TYPE_BLOCK_SPECIAL;
                break;
                case (byte)'5':
                    tarHeader.EntryType = TarEntryType.TYPE_DIRECTORY;
                break;
                case (byte)'6':
                    tarHeader.EntryType = TarEntryType.TYPE_FIFO;
                break;
                case (byte)'7':
                    tarHeader.EntryType = TarEntryType.TYPE_CONTIGUOUS_FILE;
                break;
            }

            return tarHeader;
        }

        /// <summary>
        /// Read data following a header
        /// </summary>
        /// <param name="fileSize"></param>
        /// <returns></returns>
        protected byte[] ReadData(int fileSize)
        {
            return ReadData(fileSize, int.MaxValue);
        }

        /// <summary>Reads an entry's data, keeping at most <paramref name="keep"/> bytes of it and discarding the rest (and the padding of its last block) a chunk at a time.</summary>
        protected byte[] ReadData(int fileSize, int keep)
        {
            int take = System.Math.Min(fileSize, keep);
            byte[] data = m_br.ReadBytes(take);

            //m_log.DebugFormat("[TAR ARCHIVE READER]: fileSize {0}", fileSize);

            // What was not kept, and the rest of the empty padding in the 512 byte block
            long skip = fileSize - take;
            if (fileSize % 512 != 0)
                skip += 512 - (fileSize % 512);

            while (skip > 0)
            {
                int chunk = (int)System.Math.Min(skip, 8192);
                if (m_br.ReadBytes(chunk).Length == 0)
                    break;   // the stream ended: the next header read finds nothing
                skip -= chunk;
            }

            return data;
        }

        public void Close()
        {
            m_br.Close();
        }

        /// <summary>
        /// Convert octal bytes to a decimal representation
        /// </summary>
        /// <param name="bytes"></param>
        /// <returns></returns>
        public static int ConvertOctalBytesToDecimal(byte[] bytes, int startIndex, int count)
        {
            string oString = m_asciiEncoding.GetString(bytes, startIndex, count);

            int d = 0;

            foreach (char c in oString)
            {
                d <<= 3;
                d |= c - '0';
            }

            return d;
        }
    }

    public class TarHeader
    {
        public string FilePath;
        public int FileSize;
        public TarArchiveReader.TarEntryType EntryType;
    }
}
