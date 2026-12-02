using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using Halcyon.Framework.Serialization;

namespace Halcyon.Region.CoreModules.World.Archiver
{
    /// <summary>What a finished save wrote: the objects, and the assets found and not found (an asset the store did not have is left out of the archive).</summary>
    public sealed record ArchiveSaveResult(int Objects, int AssetsFound, int AssetsMissing);

    /// <summary>
    /// What a load did. <see cref="Failed"/>: the archive could not be read or applied and, if it failed while reading, the region was not changed (if it failed applying the terrain or settings after the point of no return the objects were not replaced but the terrain or settings may be) (the log has the exception). Otherwise the objects the archive
    /// held, the objects that went into the region, and the assets restored and refused. <see cref="ObjectsSkippedNoCopy"/>: the objects left out because their contents hold an item without the
    /// copy permission (a load that reassigns owners puts them in); <see cref="ObjectsAlreadyExisted"/>: the objects the region already held, left out. An object a filtered load or an unreadable
    /// group left out is in neither.
    /// </summary>
    public sealed record ArchiveLoadResult(int ObjectsInArchive, int ObjectsLoaded, int AssetsRestored, int AssetsFailed, bool Failed, int ObjectsSkippedNoCopy = 0, int ObjectsAlreadyExisted = 0);

    /// <summary>One creator an archive's assets name, and how many assets.</summary>
    public sealed record ArchiveCreator(Guid Id, int Assets);

    /// <summary>What a scan of an archive found: the objects, parts and inventory items it looked at, and the creators of the assets they use, most assets first, at most <see cref="MaxCreators"/>.</summary>
    public sealed record ArchiveScanResult(int Objects, int Parts, int Items, IReadOnlyList<ArchiveCreator> Creators)
    {
        public const int MaxCreators = 1000;
    }

    /// <summary>What an archive holds, counted without loading it (the dry run of a load).</summary>
    public sealed record ArchiveContents(int Objects, int Assets, bool HasTerrain, bool HasSettings);

    /// <summary>What an archive may make the process read: the file's size and the bytes of all its entries together (a gzip bomb), and the bytes of one entry.</summary>
    public sealed record ArchiveLimits(long MaxArchiveBytes, long MaxEntryBytes)
    {
        /// <summary>2 GiB in all and 256 MiB an entry: the defaults of <c>[AdminApi] content_max_archive_mb</c> and <c>content_max_entry_mb</c>, and what the console's commands use.</summary>
        public static readonly ArchiveLimits Default = new ArchiveLimits(2048L * 1024 * 1024, 256L * 1024 * 1024);

        /// <summary>True when the file is larger than <see cref="MaxArchiveBytes"/>.</summary>
        public bool Exceeds(long fileBytes)
        {
            return fileBytes > MaxArchiveBytes;
        }
    }

    /// <summary>The archive, or an entry of it, is larger than the limits (<see cref="ArchiveLimits"/>).</summary>
    public sealed class ArchiveTooLargeException : Exception
    {
        public ArchiveTooLargeException()
            : base("The archive is larger than the limit.")
        {
        }
    }

    /// <summary>The archive could not be read as an archive (the log has the exception; its message is not passed on, it may name a path).</summary>
    public sealed class ArchiveReadFailedException : Exception
    {
        public ArchiveReadFailedException()
            : base("The archive could not be read.")
        {
        }
    }

    /// <summary>A load failed on an error in the archive. Before the point of no return (while reading) the region was not changed; after it (applying the terrain and settings) it may be partly changed: the caller knows which from whether it let the load commit.</summary>
    public sealed class ArchiveLoadFailedException : Exception
    {
        public ArchiveLoadFailedException()
            : base("The archive could not be loaded.")
        {
        }
    }

    /// <summary>Counts what is in an archive without loading any of it.</summary>
    public static class ArchiveInspector
    {
        public static ArchiveContents Inspect(string path, CancellationToken cancel, ArchiveLimits limits)
        {
            if (limits.Exceeds(new FileInfo(path).Length))
                throw new ArchiveTooLargeException();

            int objects = 0;
            int assets = 0;
            bool terrain = false;
            bool settings = false;

            try
            {
                using (Stream stream = new GZipStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), CompressionMode.Decompress))
                {
                    TarArchiveReader archive = new TarArchiveReader(stream) { MaxEntryBytes = limits.MaxEntryBytes, MaxTotalBytes = limits.MaxArchiveBytes };
                    TarArchiveReader.TarEntryType entryType;
                    string filePath;
                    byte[] data;
                    while ((data = archive.ReadEntry(out filePath, out entryType)) != null)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (entryType == TarArchiveReader.TarEntryType.TYPE_DIRECTORY)
                            continue;

                        if (filePath.StartsWith(ArchiveConstants.OBJECTS_PATH, StringComparison.Ordinal))
                            objects++;
                        else if (filePath.StartsWith(ArchiveConstants.ASSETS_PATH, StringComparison.Ordinal))
                            assets++;
                        else if (filePath.StartsWith(ArchiveConstants.TERRAINS_PATH, StringComparison.Ordinal))
                            terrain = true;
                        else if (filePath.StartsWith(ArchiveConstants.SETTINGS_PATH, StringComparison.Ordinal))
                            settings = true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (TarLimitExceededException)
            {
                throw new ArchiveTooLargeException();
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is NullReferenceException || e is ArgumentException)
            {
                throw new ArchiveReadFailedException();
            }

            return new ArchiveContents(objects, assets, terrain, settings);
        }
    }
}
