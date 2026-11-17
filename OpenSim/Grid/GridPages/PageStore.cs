using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using log4net;

namespace Halcyon.GridPages
{
    /// <summary>The names of the pages: a fixed allow-list. A request never names a file, so no path can be walked.</summary>
    public static class PageNames
    {
        public const string Splash = "splash";
        public const string Terms = "terms";
        public const string About = "about";
        public const string Help = "help";
        public const string Destinations = "destinations";
        public const string StatusMessage = "status-message";

        public static readonly IReadOnlyList<string> All = new[] { Splash, Terms, About, Help, Destinations, StatusMessage };

        private static readonly HashSet<string> Known = new HashSet<string>(All, StringComparer.Ordinal);

        /// <summary>Exactly one of the names, in lower case; anything else (a path, a file name, another case) is not a page.</summary>
        public static bool IsPage(string name)
        {
            return name != null && Known.Contains(name);
        }
    }

    /// <summary>
    /// One page as served: its body, a short hash of the body (<c>version</c>, so a later brief can record "accepted version X"), where it came from
    /// (<c>file</c> or <c>default</c>), when the file last changed (null for a built-in page), and whether the body is the built-in layout (which carries
    /// the restrictive policy) or a document the operator wrote whole.
    /// </summary>
    public sealed record PageContent(string Name, string Body, string Version, DateTimeOffset? UpdatedAt, string Source, bool IsBuiltInLayout);

    /// <summary>
    /// The pages of the grid, from a file in the content folder or else the built-in default (brief 39 decision 3; the database source comes with the
    /// admin API). Content is read at most every <c>cache_seconds</c> per copy, so an edit shows on every copy within that time, and a file that cannot be
    /// read falls back to the default and is named in the log once a minute, never its content.
    /// </summary>
    public sealed class PageStore
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(PageStore));

        /// <summary>The largest file read: a page is text, and a file pointed at by mistake is not read whole.</summary>
        public const int MaximumFileBytes = 1024 * 1024;

        /// <summary>The longest status message, in characters.</summary>
        public const int MaximumMessageCharacters = 1000;

        private readonly GridPagesSettings m_settings;
        private readonly TimeProvider m_time;
        private readonly Func<CancellationToken, Task<IReadOnlyList<string>>> m_registeredRegions;
        private readonly RateLimitedLog m_fileLog;
        private readonly ConcurrentDictionary<string, CacheEntry> m_cache = new ConcurrentDictionary<string, CacheEntry>(StringComparer.Ordinal);

        private sealed record CacheEntry(PageContent Content, DateTimeOffset LoadedAt);

        /// <param name="registeredRegions">The names of the registered regions for the default destination list; <c>null</c> when there is no database, and a result of <c>null</c> when it could not be read.</param>
        public PageStore(GridPagesSettings settings, TimeProvider time, Func<CancellationToken, Task<IReadOnlyList<string>>> registeredRegions)
        {
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_time = time ?? throw new ArgumentNullException(nameof(time));
            m_registeredRegions = registeredRegions;
            m_fileLog = new RateLimitedLog(Log, time);
        }

        /// <summary>The page, or <c>null</c> when <paramref name="name"/> is not exactly one of <see cref="PageNames.All"/>.</summary>
        public async Task<PageContent> GetAsync(string name, CancellationToken cancellation)
        {
            if (!PageNames.IsPage(name))
                return null;

            DateTimeOffset now = m_time.GetUtcNow();
            if (m_settings.CacheSeconds > 0 && m_cache.TryGetValue(name, out CacheEntry entry) && now - entry.LoadedAt < TimeSpan.FromSeconds(m_settings.CacheSeconds))
                return entry.Content;

            PageContent content = await LoadAsync(name, cancellation);
            m_cache[name] = new CacheEntry(content, now);
            return content;
        }

        /// <summary>Every page, in the order of <see cref="PageNames.All"/>.</summary>
        public async Task<IReadOnlyList<PageContent>> ListAsync(CancellationToken cancellation)
        {
            List<PageContent> pages = new List<PageContent>();
            foreach (string name in PageNames.All)
                pages.Add(await GetAsync(name, cancellation));
            return pages;
        }

        /// <summary>At start-up: one warning when the content folder has no <c>terms.html</c>, because the placeholder terms are being served.</summary>
        public void CheckContentFolder()
        {
            string terms = Path.Combine(m_settings.ContentDir, "terms.html");
            if (!File.Exists(terms))
                Log.Warn(GridPagesService.LogTag + " There is no terms.html in " + m_settings.ContentDir + ", so the placeholder terms of service are served. Create terms.html there to publish your own.");
        }

        private async Task<PageContent> LoadAsync(string name, CancellationToken cancellation)
        {
            switch (name)
            {
                case PageNames.StatusMessage:
                    return await LoadStatusMessageAsync(cancellation);
                case PageNames.Destinations:
                    return await LoadDestinationsAsync(cancellation);
                default:
                    return await LoadHtmlAsync(name, cancellation);
            }
        }

        private async Task<PageContent> LoadHtmlAsync(string name, CancellationToken cancellation)
        {
            FileText file = await ReadFileAsync(name + ".html", cancellation);
            if (file != null)
            {
                if (PageLayout.IsFullDocument(file.Text))
                    return Make(name, file.Text.TrimStart('\uFEFF'), file.UpdatedAt, "file", false);

                return Make(name, PageLayout.Wrap(PageDefaults.Title(name, m_settings), file.Text), file.UpdatedAt, "file", true);
            }

            string fragment;
            switch (name)
            {
                case PageNames.Splash: fragment = PageDefaults.Splash(m_settings); break;
                case PageNames.Terms: fragment = PageDefaults.Terms(m_settings); break;
                case PageNames.About: fragment = PageDefaults.About(m_settings); break;
                default: fragment = PageDefaults.Help(m_settings); break;
            }

            return Make(name, PageLayout.Wrap(PageDefaults.Title(name, m_settings), fragment), null, "default", true);
        }

        private async Task<PageContent> LoadStatusMessageAsync(CancellationToken cancellation)
        {
            FileText file = await ReadFileAsync("status-message.txt", cancellation);
            if (file == null)
                return Make(PageNames.StatusMessage, String.Empty, null, "default", false);

            string text = file.Text.Trim('\uFEFF', ' ', '\t', '\r', '\n');
            if (text.Length > MaximumMessageCharacters)
                text = text.Substring(0, MaximumMessageCharacters);
            return Make(PageNames.StatusMessage, text, file.UpdatedAt, "file", false);
        }

        private async Task<PageContent> LoadDestinationsAsync(CancellationToken cancellation)
        {
            string title = PageDefaults.Title(PageNames.Destinations, m_settings);
            FileBytes json = await ReadBytesAsync("destinations.json", cancellation);
            if (json != null)
            {
                IReadOnlyList<Destination> destinations = DestinationsFile.Parse(json.Bytes, out string problem);
                if (destinations != null)
                    return Make(PageNames.Destinations, PageLayout.Wrap(title, PageDefaults.Destinations(destinations)), json.UpdatedAt, "file", true);

                m_fileLog.Warn("destinations.json", GridPagesService.LogTag + " destinations.json " + problem + "; the list of registered regions is shown instead.");
            }

            IReadOnlyList<string> regions = null;
            if (m_registeredRegions != null)
            {
                try
                {
                    regions = await m_registeredRegions(cancellation);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e)
                {
                    // The type only: a database error carries SQL, values and host names.
                    m_fileLog.Warn("registered regions", GridPagesService.LogTag + " The registered regions could not be read (" + e.GetType().Name + ").");
                }
            }

            return Make(PageNames.Destinations, PageLayout.Wrap(title, PageDefaults.Destinations(regions)), null, "default", true);
        }

        private sealed record FileText(string Text, DateTimeOffset UpdatedAt);

        private async Task<FileText> ReadFileAsync(string fileName, CancellationToken cancellation)
        {
            FileBytes bytes = await ReadBytesAsync(fileName, cancellation);
            return bytes == null ? null : new FileText(new UTF8Encoding(false).GetString(bytes.Bytes), bytes.UpdatedAt);
        }

        private sealed record FileBytes(byte[] Bytes, DateTimeOffset UpdatedAt);

        /// <summary>
        /// A file of the content folder, by one of the fixed names in this class (never a request's), at most <see cref="MaximumFileBytes"/>. <c>null</c> when there
        /// is none (normal: nothing is logged) or when it cannot be read or is too large (logged by name, once a minute).
        /// </summary>
        private async Task<FileBytes> ReadBytesAsync(string fileName, CancellationToken cancellation)
        {
            string path = Path.Combine(m_settings.ContentDir, fileName);
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.Asynchronous))
                {
                    long size = stream.CanSeek ? stream.Length : MaximumFileBytes + 1;
                    byte[] buffer = new byte[(int)Math.Min(size, MaximumFileBytes) + 1];
                    int length = 0;
                    int read;
                    while (length < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(length), cancellation)) > 0)
                        length += read;

                    if (length > MaximumFileBytes)
                    {
                        m_fileLog.Warn(fileName, GridPagesService.LogTag + " " + fileName + " is larger than " + MaximumFileBytes + " bytes and is not used; the built-in page is served.");
                        return null;
                    }

                    byte[] bytes = new byte[length];
                    Array.Copy(buffer, bytes, length);
                    return new FileBytes(bytes, new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero));
                }
            }
            catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                m_fileLog.Warn(fileName, GridPagesService.LogTag + " " + fileName + " in " + m_settings.ContentDir + " cannot be read (" + e.GetType().Name + "); the built-in page is served.");
                return null;
            }
        }

        private static PageContent Make(string name, string body, DateTimeOffset? updatedAt, string source, bool builtInLayout)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(body));
            return new PageContent(name, body, Convert.ToHexString(hash, 0, 6).ToLowerInvariant(), updatedAt, source, builtInLayout);
        }
    }

    /// <summary>A log that says each thing at most once a minute, so a page file that stays broken does not fill the log at every reload.</summary>
    internal sealed class RateLimitedLog
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

        private readonly ILog m_log;
        private readonly TimeProvider m_time;
        private readonly Dictionary<string, DateTimeOffset> m_last = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

        public RateLimitedLog(ILog log, TimeProvider time)
        {
            m_log = log;
            m_time = time;
        }

        public void Warn(string key, string message)
        {
            DateTimeOffset now = m_time.GetUtcNow();
            lock (m_last)
            {
                if (m_last.TryGetValue(key, out DateTimeOffset last) && now - last < Interval)
                    return;
                m_last[key] = now;
            }

            m_log.Warn(message);
        }
    }
}
