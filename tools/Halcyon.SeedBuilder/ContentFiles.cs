using System;
using System.IO;
using System.Text;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The readable sources of the world that are not C#: the scripts (<c>scripts/NAME.lsl</c>) and the notecards (<c>NAME.txt</c> under <c>notecards/</c>), in the content directory
    /// (<c>deploy/compose/seed/</c>). Line endings are made <c>\n</c> and the text is UTF-8 without a byte order mark, whatever the file has, so that the same sources give the same archive on every machine.
    /// </summary>
    public sealed class ContentFiles
    {
        private readonly string m_directory;

        public ContentFiles(string directory)
        {
            if (!System.IO.Directory.Exists(directory))
                throw new DirectoryNotFoundException("The seed content directory is not there: " + directory);
            m_directory = directory;
        }

        /// <summary>The content directory itself (the captured objects are read from its <c>captured</c> folder: <see cref="Captured"/>).</summary>
        public string Directory { get { return m_directory; } }

        /// <summary>The text of <c>scripts/<paramref name="name"/>.lsl</c> as the bytes of a script asset.</summary>
        public byte[] Script(string name)
        {
            return Read(Path.Combine("scripts", name + ".lsl"));
        }

        /// <summary>The text of <c>notecards/<paramref name="name"/>.txt</c>.</summary>
        public string Notecard(string name)
        {
            return Encoding.UTF8.GetString(Read(Path.Combine("notecards", name + ".txt")));
        }

        /// <summary>The names of the scripts in the content directory (for the test that compiles every one).</summary>
        public string[] ScriptNames()
        {
            string[] files = System.IO.Directory.GetFiles(Path.Combine(m_directory, "scripts"), "*.lsl");
            string[] names = new string[files.Length];
            for (int i = 0; i < files.Length; i++)
                names[i] = Path.GetFileNameWithoutExtension(files[i]);
            Array.Sort(names, StringComparer.Ordinal);
            return names;
        }

        private byte[] Read(string relative)
        {
            string path = Path.Combine(m_directory, relative);
            if (!File.Exists(path))
                throw new FileNotFoundException("The seed content file is not there: " + relative, path);

            string text = File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n");
            return new UTF8Encoding(false).GetBytes(text);
        }
    }
}
