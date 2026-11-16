using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Configuration;

namespace Halcyon.Security
{
    /// <summary>
    /// Counters with a time window, where a login throttle keeps its attempts. Two implementations: <see cref="MemoryThrottleCounters"/>
    /// (this process) and the admin API's token store (a RESP server every process shares, ADR 0019), which the hosts plug in
    /// when they have one.
    /// </summary>
    public interface IThrottleCounters
    {
        /// <summary>Counts one attempt against a key; the count lapses <paramref name="window"/> after the key's first attempt.</summary>
        Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window);

        /// <summary>A key's count in its current window; 0 when none.</summary>
        Task<long> GetAsync(string key);

        /// <summary>Forgets a key's count.</summary>
        Task ResetAsync(string key);
    }

    /// <summary>Throttle counters in this process, under one lock, bounded: expired keys are swept when the table grows.</summary>
    public sealed class MemoryThrottleCounters : IThrottleCounters
    {
        /// <summary>When the table holds this many keys, expired ones are swept before a new one is added.</summary>
        public const int SweepAbove = 10000;

        private readonly object m_lock = new object();
        private readonly Dictionary<string, (long Count, DateTimeOffset Deadline)> m_counters = new Dictionary<string, (long, DateTimeOffset)>(StringComparer.Ordinal);
        private readonly TimeProvider m_clock;

        public MemoryThrottleCounters()
            : this(TimeProvider.System)
        {
        }

        public MemoryThrottleCounters(TimeProvider clock)
        {
            m_clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        public Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window)
        {
            if (String.IsNullOrEmpty(key))
                throw new ArgumentException("A throttle key is required.", nameof(key));
            if (window <= TimeSpan.Zero)
                throw new ArgumentException("A throttle window must be positive.", nameof(window));

            lock (m_lock)
            {
                DateTimeOffset now = m_clock.GetUtcNow();
                if (!m_counters.TryGetValue(key, out (long Count, DateTimeOffset Deadline) counter) || counter.Deadline <= now)
                {
                    if (m_counters.Count >= SweepAbove)
                    {
                        foreach (string stale in m_counters.Where(p => p.Value.Deadline <= now).Select(p => p.Key).ToList())
                            m_counters.Remove(stale);
                    }
                    counter = (0, now + window);
                }

                counter = (counter.Count + 1, counter.Deadline);
                m_counters[key] = counter;
                return Task.FromResult((counter.Count, counter.Deadline - now));
            }
        }

        public Task<long> GetAsync(string key)
        {
            lock (m_lock)
            {
                if (key == null || !m_counters.TryGetValue(key, out (long Count, DateTimeOffset Deadline) counter) || counter.Deadline <= m_clock.GetUtcNow())
                    return Task.FromResult(0L);
                return Task.FromResult(counter.Count);
            }
        }

        public Task ResetAsync(string key)
        {
            lock (m_lock)
                m_counters.Remove(key ?? String.Empty);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// How much a throttle allows in its window: attempts per account name (forgotten when its owner logs in), and failed
    /// attempts per remote address (a successful login from an address costs it nothing, so a household, an event or a reverse
    /// proxy that all viewers come through is not locked out by logging in).
    /// </summary>
    public sealed record ThrottleLimits(int PerName, int PerAddress, TimeSpan Window)
    {
        /// <summary>The admin API's login: few people, and a wrong guess matters more.</summary>
        public static readonly ThrottleLimits AdminApi = new ThrottleLimits(10, 30, TimeSpan.FromMinutes(15));

        /// <summary>Viewer logins: generous.</summary>
        public static readonly ThrottleLimits Viewer = new ThrottleLimits(20, 120, TimeSpan.FromMinutes(15));
    }

    /// <summary>What a throttle decided about one attempt.</summary>
    public readonly record struct ThrottleDecision(bool Allowed, TimeSpan RetryAfter)
    {
        public static readonly ThrottleDecision Allow = new ThrottleDecision(true, TimeSpan.Zero);
    }

    /// <summary>
    /// Limits login attempts by account name and by remote address (ADR 0019 point 6; ADR 0021 point 9 extends it to viewers).
    /// An attempt is counted against its name <b>before</b> the password is checked, so attempts made at once cannot pass the
    /// limit together; a success forgets the name's count. An address counts only its <b>failures</b>
    /// (<see cref="FailedAsync"/>), and is checked first: an address over its limit adds no counter for a name, which bounds
    /// how many keys one address can make in a window. (Failures that race each other can pass the address limit by as many
    /// as run at once; the name's limit is the strict one.) A name's key is a hash of the name as the user table compares it (trimmed, spaces
    /// collapsed, case folded), so no name is kept in the counters and <c>Admin</c> and <c>admin </c> are one counter. An IPv6
    /// address counts by its /64, which one subscriber usually holds whole.
    /// </summary>
    public sealed class LoginThrottle
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private readonly IThrottleCounters m_counters;
        private readonly string m_purpose;

        /// <param name="purpose">Keeps one throttle's counters apart from another's (<c>admin</c>, <c>viewer</c>).</param>
        public LoginThrottle(IThrottleCounters counters, ThrottleLimits limits, string purpose)
        {
            m_counters = counters ?? throw new ArgumentNullException(nameof(counters));
            Limits = limits ?? throw new ArgumentNullException(nameof(limits));
            if (String.IsNullOrEmpty(purpose) || purpose.Any(c => !(c >= 'a' && c <= 'z')))
                throw new ArgumentException("A purpose is a lower-case word.", nameof(purpose));
            m_purpose = purpose;
        }

        public ThrottleLimits Limits { get; }

        /// <summary>Counts one attempt to log in as <paramref name="name"/> from <paramref name="address"/>, and says whether it may go ahead.</summary>
        /// <exception cref="Exception">Whatever the counters throw (the token store down): the caller decides whether to fail open or closed.</exception>
        public async Task<ThrottleDecision> AttemptAsync(string name, IPAddress address)
        {
            // The address's failures so far; its window's end is not known from here, so a refusal says the whole window.
            if (await m_counters.GetAsync(AddressKey(address)) >= Limits.PerAddress)
                return new ThrottleDecision(false, Limits.Window);

            (long Count, TimeSpan RetryAfter) byName = await m_counters.IncrementAsync(NameKey(name), Limits.Window);
            if (byName.Count > Limits.PerName)
                return new ThrottleDecision(false, byName.RetryAfter);

            return ThrottleDecision.Allow;
        }

        /// <summary>The attempt failed (any reason): count it against the address.</summary>
        public async Task FailedAsync(IPAddress address)
        {
            await m_counters.IncrementAsync(AddressKey(address), Limits.Window);
        }

        /// <summary>The account logged in: forget the attempts against its name (not the address's failures).</summary>
        public Task SucceededAsync(string name)
        {
            return m_counters.ResetAsync(NameKey(name));
        }

        /// <summary>A name as the user table compares it: trimmed, runs of white space as one space, case folded.</summary>
        public static string CanonicalName(string name)
        {
            string[] parts = (name ?? String.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            return String.Join(" ", parts).ToLowerInvariant();
        }

        internal string NameKey(string name)
        {
            byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(m_purpose + "\0" + CanonicalName(name)));
            return m_purpose + ":name:" + Convert.ToHexStringLower(digest, 0, 16);
        }

        internal string AddressKey(IPAddress address)
        {
            return m_purpose + ":address:" + AddressPart(address);
        }

        /// <summary>An IPv4 address whole (an IPv4-mapped IPv6 one as IPv4); an IPv6 address by its first 64 bits.</summary>
        public static string AddressPart(IPAddress address)
        {
            if (address == null)
                return "unknown";
            if (address.IsIPv4MappedToIPv6)
                address = address.MapToIPv4();
            if (address.AddressFamily != AddressFamily.InterNetworkV6)
                return address.ToString();

            byte[] bytes = address.GetAddressBytes();
            for (int i = 8; i < 16; i++)
                bytes[i] = 0;
            return new IPAddress(bytes).ToString() + "/64";
        }

        // ---- the viewer login's throttle, one per process (ADR 0021 point 9) ----

        private static volatile LoginThrottle s_viewer;

        /// <summary>The viewer login's throttle, or null when <c>[Security] throttle_viewer_logins</c> is false.</summary>
        public static LoginThrottle Viewer
        {
            get { return s_viewer; }
        }

        /// <summary>Whether <c>[Security] throttle_viewer_logins</c> (default true) is on.</summary>
        public static bool ViewerThrottleEnabled(IConfig security)
        {
            return security == null || security.GetBoolean("throttle_viewer_logins", true);
        }

        /// <summary>
        /// Sets the viewer throttle from the <c>[Security]</c> section, counting in <paramref name="counters"/> (this process's
        /// memory at start-up; the admin API's shared store once a host has one). Off: <see cref="Viewer"/> is null.
        /// </summary>
        public static void ConfigureViewer(IConfig security, IThrottleCounters counters)
        {
            if (!ViewerThrottleEnabled(security))
            {
                if (s_viewer != null || counters != null)
                    m_log.Info("[LOGIN]: Viewer logins are not throttled ([Security] throttle_viewer_logins = false).");
                s_viewer = null;
                return;
            }

            s_viewer = new LoginThrottle(counters ?? new MemoryThrottleCounters(), ThrottleLimits.Viewer, "viewer");
        }
    }
}
