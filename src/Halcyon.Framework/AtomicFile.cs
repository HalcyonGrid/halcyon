using System;
using System.IO;

namespace Halcyon.Framework
{
    /// <summary>
    /// A file that is written whole or not at all: the writer makes a temporary file in the same directory (<see cref="TemporaryPathFor"/>), and <see cref="Publish"/> renames it over the name when the
    /// write has finished. A failed or cancelled write leaves nothing under the name (and, with the writer's <see cref="Discard"/>, nothing at all), and a reader never sees half a file. The temporary
    /// file's name starts with <see cref="TemporaryPrefix"/> and keeps the real name's extension at its end, so a writer that chooses its format by extension still sees the right one.
    /// </summary>
    public static class AtomicFile
    {
        /// <summary>A temporary file's name begins with this: a leftover is recognised by it and removed at start-up (the admin API's content folder does).</summary>
        public const string TemporaryPrefix = ".partial-";

        /// <summary>A path for the temporary file of a write to <paramref name="finalPath"/>: in the same directory (so the rename is one atomic step on the same volume), unique.</summary>
        public static string TemporaryPathFor(string finalPath)
        {
            string full = Path.GetFullPath(finalPath);
            return Path.Combine(Path.GetDirectoryName(full), TemporaryPrefix + Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(full));
        }

        /// <summary>
        /// Moves a finished temporary file to its name. Without <paramref name="overwrite"/> an existing file is never replaced (<see cref="IOException"/>); with it the file is replaced as a whole (a
        /// symbolic link at the name is replaced, never written through). The temporary file is removed when it could not be moved.
        /// </summary>
        public static void Publish(string temporaryPath, string finalPath, bool overwrite)
        {
            try
            {
                File.Move(temporaryPath, finalPath, overwrite);
            }
            catch
            {
                Discard(temporaryPath);
                throw;
            }
        }

        /// <summary>Removes a temporary file; never throws (a file that is not there, or cannot be removed now, is left to the start-up clean-up).</summary>
        public static void Discard(string temporaryPath)
        {
            try
            {
                if (temporaryPath != null && File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
