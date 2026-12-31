using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Halcyon.Admin
{
    /// <summary>
    /// Where the API is and what proves who is asking. Secrets (a token, a password) never come from an option's value, except <c>--token</c>, which warns; they come from a
    /// file, the environment or a prompt that does not echo. Nothing here prints, logs or puts one in an exception message.
    /// </summary>
    internal sealed class Credentials
    {
        /// <summary>What a token looks like: the base64url characters the API issues (64 of them). A value that does not is refused before it is put in a header.</summary>
        private static readonly Regex TokenShape = new Regex("^[A-Za-z0-9_-]{16,256}\\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>Whether <paramref name="text"/> has the shape of a token the API issues. Held to what the tool will send, and to what it will print or write: a token the server hands back is checked the same way.</summary>
        public static bool IsToken(string text) => text != null && TokenShape.IsMatch(text);

        public const string DefaultUrl = "http://127.0.0.1:9701";
        public const string UrlVariable = "HALCYON_ADMIN_URL";
        public const string UrlsVariable = "HALCYON_ADMIN_URLS";
        public const string TokenVariable = "HALCYON_ADMIN_TOKEN";
        public const string TokenFileVariable = "HALCYON_ADMIN_TOKEN_FILE";

        private const int MaxFileBytes = 4096;

        private readonly CliEnvironment m_env;
        private readonly ParsedCommandLine m_line;
        private readonly System.Threading.CancellationToken m_cancel;
        private Uri m_baseUri;
        private string m_token;

        public Credentials(CliEnvironment env, ParsedCommandLine line, System.Threading.CancellationToken cancel = default)
        {
            m_cancel = cancel;
            m_env = env;
            m_line = line;
        }

        /// <summary>The API's base address: <c>--url</c>, else HALCYON_ADMIN_URL, else the default listen address of the API. No credentials, query or fragment in it.</summary>
        /// <param name="address">Another address to check in place of <c>--url</c> (the definitions' server, for <c>--keep-stopped</c>), or null.</param>
        public Uri BaseUri(string address = null)
        {
            if (address == null && m_baseUri != null)
                return m_baseUri;

            string text = address ?? m_line.Value("url");
            if (string.IsNullOrWhiteSpace(text))
                text = m_env.GetVariable(UrlVariable);
            if (string.IsNullOrWhiteSpace(text))
                text = DefaultUrl;

            if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host))
                throw new UsageException("The URL is not an http or https address (give --url, or set " + UrlVariable + ").");
            if (!string.IsNullOrEmpty(uri.UserInfo))
                throw new UsageException("The URL carries a user name or password. Put credentials in the token, not the address.");
            if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new UsageException("The URL must be an address only: no query and no fragment.");

            if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
            {
                m_env.Error.WriteLine("halcyon-admin: warning: " + Text.Clean(uri.Host, 100) + " is reached over plain http, so the token crosses the network in the clear. Use https, or a private network.");
            }

            if (address == null)
                m_baseUri = uri;
            return uri;
        }

        /// <summary>The token to send, from <c>--token-file</c>, <c>--token</c>, HALCYON_ADMIN_TOKEN, HALCYON_ADMIN_TOKEN_FILE or a prompt, in that order.</summary>
        public string Token()
        {
            if (m_token != null)
                return m_token;

            string file = m_line.Value("token-file");
            string inline = m_line.Value("token");
            if (file != null && inline != null)
                throw new UsageException("Give --token-file or --token, not both.");

            string token;
            if (file != null)
            {
                token = ReadSecretFile(file, "the token file", refuseOthers: true);
            }
            else if (inline != null)
            {
                m_env.Error.WriteLine("halcyon-admin: warning: a token on the command line is visible to other users in the process list and may be kept in your shell history. Prefer " + TokenVariable + " or --token-file.");
                token = inline;
            }
            else if (!string.IsNullOrEmpty(m_env.GetVariable(TokenVariable)))
            {
                token = m_env.GetVariable(TokenVariable);
            }
            else if (!string.IsNullOrEmpty(m_env.GetVariable(TokenFileVariable)))
            {
                token = ReadSecretFile(m_env.GetVariable(TokenFileVariable), TokenFileVariable, refuseOthers: true);
            }
            else
            {
                token = m_env.ReadSecret("Token: ", m_cancel);
                if (token == null)
                    throw new UsageException("No token. Set " + TokenVariable + ", give --token-file, or get one with halcyon-admin login.");
            }

            token = token.Trim();
            if (!IsToken(token))
                throw new UsageException("The token does not look like a token (it is 16 to 256 letters, digits, - and _).");
            m_token = token;
            return token;
        }

        /// <summary>
        /// A password for <paramref name="param"/>: from the variable <c>--NAME-env</c> names, the file <c>--NAME-file</c> names (<c>-</c> is standard input), or the terminal
        /// without echo (twice, when a password is being chosen).
        /// </summary>
        public string Secret(ParamSpec param)
        {
            string envOption = param.OptionName + "-env";
            string fileOption = param.OptionName + "-file";
            string variable = m_line.Value(envOption);
            string file = m_line.Value(fileOption);
            if (variable != null && file != null)
                throw new UsageException("Give --" + envOption + " or --" + fileOption + ", not both.");

            string secret;
            if (variable != null)
            {
                secret = m_env.GetVariable(variable);
                if (string.IsNullOrEmpty(secret))
                    throw new UsageException("The environment variable " + Text.Clean(variable, 60) + " is not set, or is empty.");
            }
            else if (file != null)
            {
                secret = file == "-" ? ReadStandardInput() : ReadSecretFile(file, "the " + param.Name + " file", trimAll: false);
            }
            else
            {
                secret = m_env.ReadSecret(Capitalise(param.Name) + ": ", m_cancel);
                if (secret == null)
                    throw new UsageException("There is no terminal to ask for the " + param.Name + " at. Give --" + envOption + " or --" + fileOption + ".");
                if (param.Confirm && !string.Equals(secret, m_env.ReadSecret("Again: ", m_cancel), StringComparison.Ordinal))
                    throw new UsageException("The two entries differ; nothing was sent.");
            }

            if (secret.Length == 0)
                throw new UsageException("The " + param.Name + " is empty.");
            return secret;
        }

        private string ReadStandardInput()
        {
            string line = m_env.In.ReadLine();
            return line ?? string.Empty;
        }

        /// <summary>Reads a small file that holds a secret. A token file holds the token and surrounding white space; a password file holds the password and one line break.</summary>
        private string ReadSecretFile(string path, string what, bool trimAll = true, bool refuseOthers = false)
        {
            if (path == "-")
                return ReadStandardInput();

            FileInfo info;
            try
            {
                info = new FileInfo(path);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                throw new UsageException("The path of " + what + " is not usable.");
            }

            if (!info.Exists)
                throw new UsageException("There is no file at the path given for " + what + ".");
            if (info.Length > MaxFileBytes)
                throw new UsageException(Capitalise(what) + " is larger than " + MaxFileBytes + " bytes; it should hold one secret.");

            if (m_env.HasUnixPermissions && !OperatingSystem.IsWindows())
            {
                UnixFileMode mode = File.GetUnixFileMode(path);
                const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
                if ((mode & Others) != 0)
                {
                    string problem = what + ": it can be read or changed by other users; make it yours alone (chmod 600).";
                    if (refuseOthers)
                        throw new UsageException("Refusing to use " + problem);
                    m_env.Error.WriteLine("halcyon-admin: warning: " + problem);
                }
            }

            string text;
            try
            {
                text = File.ReadAllText(path, new UTF8Encoding(false));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new UsageException("Could not read " + what + ": " + Text.Clean(e.GetType().Name, 60) + ".");
            }

            if (trimAll)
                return text.Trim();
            if (text.EndsWith("\r\n", StringComparison.Ordinal))
                return text.Substring(0, text.Length - 2);
            if (text.EndsWith("\n", StringComparison.Ordinal))
                return text.Substring(0, text.Length - 1);
            return text;
        }

        private static string Capitalise(string text)
        {
            return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
        }
    }
}
