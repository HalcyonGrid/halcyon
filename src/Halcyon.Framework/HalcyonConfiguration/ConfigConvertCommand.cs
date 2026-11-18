using System;
using System.IO;
using System.Text;

namespace Halcyon.Configuration
{
    /// <summary>
    /// <c>Halcyon --convert-config &lt;file&gt;...</c> (ADR 0016 decision 6): converts INI configuration files, region
    /// definitions in XML and <c>mysql_connection.ini</c> to TOML, writing <c>&lt;name&gt;.toml</c> beside each input. It never
    /// edits an input and never overwrites an existing output.
    /// </summary>
    public static class ConfigConvertCommand
    {
        public const string Switch = "--convert-config";

        /// <summary>True when the command line asks for a conversion (as <c>--convert-config</c> or <c>-convert-config</c>, first).</summary>
        public static bool IsRequested(string[] args)
        {
            return args != null && args.Length > 0
                && (string.Equals(args[0], Switch, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(args[0], "-convert-config", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Converts the files named after the switch. Returns 0 if every one was converted, 1 if any was not.</summary>
        public static int Run(string[] args, TextWriter output)
        {
            if (args.Length < 2)
            {
                output.WriteLine("Usage: Halcyon --convert-config <file>...");
                output.WriteLine("  Converts Halcyon.ini and other INI files, region definitions in XML and mysql_connection.ini to TOML.");
                output.WriteLine("  Writes <name>.toml beside each file; never edits the input and never overwrites an existing .toml.");
                return 1;
            }

            int failures = 0;
            for (int i = 1; i < args.Length; i++)
            {
                if (!ConvertFile(args[i], output))
                    failures++;
            }

            output.WriteLine(failures == 0 ? "Done." : failures + " file(s) were not converted.");
            return failures == 0 ? 0 : 1;
        }

        private static bool ConvertFile(string path, TextWriter output)
        {
            if (!File.Exists(path))
            {
                output.WriteLine(path + ": no such file");
                return false;
            }

            string target = Path.ChangeExtension(path, ".toml");
            if (File.Exists(target))
            {
                output.WriteLine(path + ": " + target + " already exists; it is not overwritten. Move it away to convert again.");
                return false;
            }

            byte[] bytes = File.ReadAllBytes(path);
            string text;
            Encoding encoding;
            bool hasBom;
            using (StreamReader reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), true))
            {
                text = reader.ReadToEnd();
                encoding = reader.CurrentEncoding;
            }
            byte[] preamble = encoding.GetPreamble();
            hasBom = preamble.Length > 0 && bytes.Length >= preamble.Length && StartsWith(bytes, preamble);
            // A BOM is kept: a file that had one still has one.
            Encoding writer = encoding is UTF8Encoding ? new UTF8Encoding(hasBom) : encoding;

            string extension = Path.GetExtension(path).ToLowerInvariant();
            string name = Path.GetFileName(path);
            ConversionResult result;
            if (extension == ".ini" && string.Equals(name, "mysql_connection.ini", StringComparison.OrdinalIgnoreCase))
                result = ConfigConverter.ConvertMySqlConnection(text, path);
            else if (extension == ".ini")
                result = ConfigConverter.ConvertIni(text, path);
            else if (extension == ".xml")
                result = ConfigConverter.ConvertRegionXml(text, path);
            else
            {
                output.WriteLine(path + ": not a file this tool converts (.ini, or a region definition .xml)");
                return false;
            }

            foreach (string note in result.Notes)
                output.WriteLine("  " + path + ": " + note);

            if (!result.Success)
            {
                foreach (string error in result.Errors)
                    output.WriteLine("  " + error);
                output.WriteLine(path + ": NOT converted; nothing was written.");
                return false;
            }

            using (FileStream stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
            {
                byte[] body = writer.GetBytes(result.Toml);
                if (hasBom)
                    stream.Write(writer.GetPreamble(), 0, writer.GetPreamble().Length);
                stream.Write(body, 0, body.Length);
            }

            output.WriteLine(path + " -> " + target + ": " + result.Summary());
            return true;
        }

        private static bool StartsWith(byte[] bytes, byte[] prefix)
        {
            for (int i = 0; i < prefix.Length; i++)
            {
                if (bytes[i] != prefix[i])
                    return false;
            }
            return true;
        }
    }
}
