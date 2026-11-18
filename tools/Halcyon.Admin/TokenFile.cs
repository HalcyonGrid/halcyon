using System;
using System.IO;
using System.Text;

namespace Halcyon.Admin
{
    /// <summary>
    /// Where a token that was just issued goes when it is not printed: a file only its owner can read (mode 0600 on a system that keeps modes), created before the request is sent
    /// (so a path that cannot be written is found before a token exists that nobody can keep) and filled when the answer arrives. The file is written next to its final name and moved
    /// into place; an existing file is replaced only with <c>--force</c>.
    /// </summary>
    internal sealed class TokenFile : IDisposable
    {
        private readonly string m_path;
        private readonly string m_temporary;
        private readonly bool m_force;
        private bool m_done;

        private TokenFile(string path, string temporary, bool force)
        {
            m_path = path;
            m_temporary = temporary;
            m_force = force;
        }

        public string Path => m_path;

        /// <summary>Checks that <paramref name="path"/> can be written and reserves it with an empty file only the user can read.</summary>
        public static TokenFile Reserve(string path, bool force)
        {
            string full;
            try
            {
                full = System.IO.Path.GetFullPath(path);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                throw new UsageException("The path given to --token-out is not usable.");
            }

            string directory = System.IO.Path.GetDirectoryName(full);
            if (directory == null || !Directory.Exists(directory))
                throw new UsageException("The folder of the path given to --token-out does not exist.");
            if (Directory.Exists(full))
                throw new UsageException("The path given to --token-out is a folder.");
            if (File.Exists(full) && !force)
                throw new UsageException("There is a file at the path given to --token-out already. Give --force to replace it (a token that file holds is not revoked by that).");

            string temporary = System.IO.Path.Combine(directory, "." + System.IO.Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                FileStreamOptions options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                if (!OperatingSystem.IsWindows())
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (new FileStream(temporary, options))
                {
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new UsageException("Cannot create a file at the path given to --token-out (" + Text.Clean(e.GetType().Name, 60) + ").");
            }

            return new TokenFile(full, temporary, force);
        }

        /// <summary>Writes the token and moves the file to its name.</summary>
        public void Complete(string token)
        {
            File.WriteAllText(m_temporary, token + "\n", new UTF8Encoding(false));
            File.Move(m_temporary, m_path, overwrite: m_force);
            m_done = true;
        }

        /// <summary>Removes the reserved file if the request failed or the token was never written.</summary>
        public void Dispose()
        {
            if (m_done)
                return;
            try
            {
                File.Delete(m_temporary);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // A stray empty file, named for what it is: nothing secret is in it.
            }
        }
    }
}
