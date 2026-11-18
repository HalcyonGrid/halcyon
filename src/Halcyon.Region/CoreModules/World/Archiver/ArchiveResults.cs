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
    /// What a load did. <see cref="Failed"/>: the archive could not be read or applied and the region's objects were not replaced (the log has the exception). Otherwise the objects the archive
    /// held, the objects that went into the region, and the assets restored and refused.
    /// </summary>
    public sealed record ArchiveLoadResult(int ObjectsInArchive, int ObjectsLoaded, int AssetsRestored, int AssetsFailed, bool Failed);

    /// <summary>One creator an archive's assets name, and how many assets.</summary>
    public sealed record ArchiveCreator(Guid Id, int Assets);

    /// <summary>What a scan of an archive found: the objects, parts and inventory items it looked at, and the creators of the assets they use, most assets first, at most <see cref="MaxCreators"/>.</summary>
    public sealed record ArchiveScanResult(int Objects, int Parts, int Items, IReadOnlyList<ArchiveCreator> Creators)
    {
        public const int MaxCreators = 1000;
    }

    /// <summary>What an archive holds, counted without loading it (the dry run of a load).</summary>
    public sealed record ArchiveContents(int Objects, int Assets, bool HasTerrain, bool HasSettings);

    /// <summary>The archive could not be read as an archive (the log has the exception; its message is not passed on, it may name a path).</summary>
    public sealed class ArchiveReadFailedException : Exception
    {
        public ArchiveReadFailedException()
            : base("The archive could not be read.")
        {
        }
    }

    /// <summary>A load stopped on an error in the archive, and the region was not changed.</summary>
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
        public static ArchiveContents Inspect(string path, CancellationToken cancel)
        {
            int objects = 0;
            int assets = 0;
            bool terrain = false;
            bool settings = false;

            try
            {
                using (Stream stream = new GZipStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), CompressionMode.Decompress))
                {
                    TarArchiveReader archive = new TarArchiveReader(stream);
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
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is NullReferenceException || e is ArgumentException)
            {
                throw new ArchiveReadFailedException();
            }

            return new ArchiveContents(objects, assets, terrain, settings);
        }
    }
}
