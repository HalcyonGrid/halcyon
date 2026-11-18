using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using log4net;

namespace Halcyon.AdminApi.Content
{
    /// <summary>One regular file in the content folder: its name (never a path), its size and its modified time.</summary>
    public sealed record ContentFileEntry(string Name, long Size, DateTimeOffset Modified);

    /// <summary>The answer of <c>GET /v1/process/content</c>: the folder's regular files by name, and whether the list was cut at <see cref="ContentFolder.MaxListed"/>.</summary>
    public sealed record ContentList(IReadOnlyList<ContentFileEntry> Files, bool Truncated);

    public enum ContentStatus
    {
        Ok,

        /// <summary>The name is not one the rules allow, or it is not a regular file with content (a directory, a device, a pipe, an empty file): <c>400 invalid_file_name</c>.</summary>
        InvalidName,

        /// <summary>No such file: <c>404 file_not_found</c>.</summary>
        NotFound,

        /// <summary>A save target that exists and the request did not say <c>overwrite</c>: <c>409 file_exists</c>.</summary>
        Exists,
    }

    /// <summary>The outcome of resolving a name: a status and, for <see cref="ContentStatus.Ok"/>, the full path (never shown to a caller).</summary>
    public sealed record ContentResolution(ContentStatus Status, string FullPath);

    /// <summary>
    /// The one folder a typed content route reads or writes (ADR 0037 decision 8; <c>[AdminApi] content_directory</c>). The administrator puts a file there, or collects one, by their own means; the API
    /// moves no file bytes. A request names a file (<see cref="ContentFileName"/>); this class turns the name into a full path, checks that the result is directly inside the folder, and says what is there
    /// (a missing file, a name that is not a regular file). **Symbolic links in the folder are followed**: only someone with the server's disk can make one, and that person can already reach what it points
    /// at; an API caller cannot create one. A save writes a temporary file in the folder (<see cref="TemporaryPrefix"/>) and <see cref="Publish"/> renames it, so a failed or cancelled save leaves nothing
    /// under the name; a temporary file is never listed and a leftover one is removed at start-up. Answers name files, never the folder's absolute path.
    /// </summary>
    public sealed class ContentFolder
    {
        /// <summary>A temporary file's name begins with this. No name <see cref="ContentFileName"/> accepts starts with a dot, so no request can name one.</summary>
        public const string TemporaryPrefix = ".partial-";

        /// <summary>The listing's cap: more files than this are not listed, and the answer says so.</summary>
        public const int MaxListed = 1000;

        private static readonly ILog m_log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private readonly string m_root;

        /// <summary>Creates the folder when it is missing and removes the temporary files an earlier run left.</summary>
        public ContentFolder(string directory)
        {
            m_root = Path.GetFullPath(directory);
            Directory.CreateDirectory(m_root);

            foreach (string file in Directory.EnumerateFiles(m_root, TemporaryPrefix + "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException e)
                {
                    m_log.WarnFormat("[ADMIN API]: Could not remove a leftover temporary file from the content folder ({0}).", e.GetType().Name);
                }
                catch (UnauthorizedAccessException e)
                {
                    m_log.WarnFormat("[ADMIN API]: Could not remove a leftover temporary file from the content folder ({0}).", e.GetType().Name);
                }
            }
        }

        /// <summary>The folder's regular files with content, by name, at most <see cref="MaxListed"/>. A name the rules refuse, a temporary file, a directory, an empty file and anything that is not a regular file is not listed.</summary>
        public ContentList List()
        {
            List<ContentFileEntry> files = new List<ContentFileEntry>();
            bool truncated = false;

            foreach (string path in Directory.EnumerateFiles(m_root, "*", SearchOption.TopDirectoryOnly).OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal))
            {
                string name = Path.GetFileName(path);
                if (ContentFileName.Problem(name) != null)
                    continue;

                FileInfo info = new FileInfo(path);
                if (!IsRegular(info))
                    continue;

                if (files.Count >= MaxListed)
                {
                    truncated = true;
                    break;
                }

                files.Add(new ContentFileEntry(name, info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
            }

            return new ContentList(files, truncated);
        }

        /// <summary>
        /// A file to read (load or scan): the name must be valid (<see cref="ContentStatus.InvalidName"/>), the file must exist (<see cref="ContentStatus.NotFound"/>) and be a regular file with content
        /// (<see cref="ContentStatus.InvalidName"/> for a directory, a device, a pipe or an empty file: a name that is not a regular file is a bad name, not a missing one).
        /// </summary>
        public ContentResolution ResolveExisting(string name)
        {
            ContentResolution inside = Inside(name);
            if (inside.Status != ContentStatus.Ok)
                return inside;

            if (Directory.Exists(inside.FullPath))
                return new ContentResolution(ContentStatus.InvalidName, null);
            FileInfo info = new FileInfo(inside.FullPath);
            if (!info.Exists)
                return new ContentResolution(ContentStatus.NotFound, null);
            if (!IsRegular(info))
                return new ContentResolution(ContentStatus.InvalidName, null);
            return inside;
        }

        /// <summary>
        /// The target of a save: a valid name; never a directory; a file that exists is <see cref="ContentStatus.Exists"/> unless <paramref name="overwrite"/>. Nothing is created or changed.
        /// </summary>
        public ContentResolution ResolveTarget(string name, bool overwrite)
        {
            ContentResolution inside = Inside(name);
            if (inside.Status != ContentStatus.Ok)
                return inside;

            if (Directory.Exists(inside.FullPath))
                return new ContentResolution(ContentStatus.InvalidName, null);
            if (!overwrite && (File.Exists(inside.FullPath) || new FileInfo(inside.FullPath).LinkTarget != null))
                return new ContentResolution(ContentStatus.Exists, null);
            return inside;
        }

        /// <summary>A path for a save's temporary file: in the folder, named so that the loaders' choice by extension still sees the real one.</summary>
        public string TemporaryPathFor(string name)
        {
            return Path.Combine(m_root, TemporaryPrefix + Guid.NewGuid().ToString("N") + "-" + name);
        }

        /// <summary>
        /// Moves a finished temporary file to its name. Without <paramref name="overwrite"/> an existing file is never replaced (<see cref="IOException"/>: two saves to one name, one wins); with it the
        /// file is replaced as a whole (a symbolic link at the name is replaced, never written through). The temporary file is removed when it could not be moved.
        /// </summary>
        public void Publish(string temporaryPath, string targetPath, bool overwrite)
        {
            try
            {
                File.Move(temporaryPath, targetPath, overwrite);
            }
            catch
            {
                Discard(temporaryPath);
                throw;
            }
        }

        /// <summary>Removes a temporary file; never throws.</summary>
        public static void Discard(string temporaryPath)
        {
            try
            {
                if (temporaryPath != null && File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException e)
            {
                m_log.WarnFormat("[ADMIN API]: Could not remove a temporary file from the content folder ({0}).", e.GetType().Name);
            }
            catch (UnauthorizedAccessException e)
            {
                m_log.WarnFormat("[ADMIN API]: Could not remove a temporary file from the content folder ({0}).", e.GetType().Name);
            }
        }

        private ContentResolution Inside(string name)
        {
            if (ContentFileName.Problem(name) != null)
                return new ContentResolution(ContentStatus.InvalidName, null);

            string full = Path.GetFullPath(Path.Combine(m_root, name));
            // The second guard: whatever the rules let through, the result is directly inside the folder.
            if (!String.Equals(Path.GetDirectoryName(full), m_root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.Ordinal)
                || !String.Equals(Path.GetFileName(full), name, StringComparison.Ordinal))
                return new ContentResolution(ContentStatus.InvalidName, null);
            return new ContentResolution(ContentStatus.Ok, full);
        }

        // A directory, a device, a pipe and an empty file are not archives or terrains. The size is the test for the special files: a device, a pipe and a socket report none, and a file is never opened to find
        // out (opening a pipe for reading blocks).
        private static bool IsRegular(FileInfo info)
        {
            return info.Exists && (info.Attributes & (FileAttributes.Directory | FileAttributes.Device)) == 0 && info.Length > 0;
        }
    }
}
