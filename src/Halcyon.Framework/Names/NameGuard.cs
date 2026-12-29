using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Data.MySQL;

namespace Halcyon.Framework.Names
{
    /// <summary>
    /// <c>[NamePolicy] Confusables</c> and the grid's own name, which a reserved pattern protects: the settings of a <see cref="NameGuard"/>.
    /// </summary>
    public sealed class NamePolicySettings
    {
        public const string SectionName = "NamePolicy";

        /// <summary><c>off</c>, <c>warn</c> or <c>refuse</c> (the default): what a name that looks like another, or matches a reserved pattern, does.</summary>
        public ConfusablesMode Mode { get; init; } = ConfusablesMode.Refuse;

        /// <summary>The grid's name (<c>[GridInfo] gridname</c>): the pattern <c>*&lt;name&gt;*</c> is reserved in addition to the stored list. Empty: none.</summary>
        public string GridName { get; init; } = string.Empty;

        /// <summary>Reads the three words. Anything else is <see cref="ConfusablesMode.Refuse"/> and false: a typo does not turn the check off.</summary>
        public static bool Parse(string text, out ConfusablesMode mode)
        {
            mode = ConfusablesMode.Refuse;
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "off":
                    mode = ConfusablesMode.Off;
                    return true;
                case "warn":
                    mode = ConfusablesMode.Warn;
                    return true;
                case "refuse":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Reads <c>[NamePolicy] Confusables</c> and <c>[GridInfo] gridname</c>; a value that is not one of the three words is logged and means refuse.</summary>
        public static NamePolicySettings From(IConfigSource source)
        {
            IConfig policy = source?.Configs[SectionName];
            string text = policy?.GetString("Confusables", "refuse") ?? "refuse";   // no section, no policy: the default, not a wrong value
            if (!Parse(text, out ConfusablesMode mode))
            {
                log4net.LogManager.GetLogger(typeof(NamePolicySettings)).WarnFormat("[NAMES]: [NamePolicy] Confusables must be off, warn or refuse; it is read as refuse");
            }

            string gridName = source?.Configs["GridInfo"]?.GetString("gridname", string.Empty)?.Trim() ?? string.Empty;
            WarnAboutAShortGridName(gridName, mode);
            return new NamePolicySettings { Mode = mode, GridName = gridName };
        }

        /// <summary>A grid name shorter than this is warned about: it is reserved as <c>*name*</c>, so it refuses every name that contains it.</summary>
        public const int ShortGridNameLength = 5;

        private static int s_shortGridNameWarned;

        /// <summary>
        /// The grid's name is reserved as the pattern <c>*&lt;name&gt;*</c>, so a short one refuses every name that contains it (the grid name "Ark" refuses Clark and Parker). One warning, once in the process, when the
        /// name (without any star) is shorter than <see cref="ShortGridNameLength"/> characters and the policy is not off. Returns whether it warned. The name itself is not in the line.
        /// </summary>
        internal static bool WarnAboutAShortGridName(string gridName, ConfusablesMode mode)
        {
            string name = (gridName ?? string.Empty).Replace("*", string.Empty, StringComparison.Ordinal).Trim();
            if (mode == ConfusablesMode.Off || name.Length == 0 || TextLimits.CodePointCount(name) >= ShortGridNameLength)
                return false;
            if (System.Threading.Interlocked.Exchange(ref s_shortGridNameWarned, 1) != 0)
                return false;

            log4net.LogManager.GetLogger(typeof(NamePolicySettings)).WarnFormat("[NAMES]: [GridInfo] gridname is only {0} characters long. The grid's name is reserved as *name*, so every name, group, region and estate that contains it is refused (a three-letter grid name refuses every name with those letters inside it); " +
                "use a name of at least {1} characters, or accept that", TextLimits.CodePointCount(name), ShortGridNameLength);
            return true;
        }

        /// <summary>For a test: lets the once-only warning be seen again.</summary>
        internal static void ResetShortGridNameWarning()
        {
            System.Threading.Interlocked.Exchange(ref s_shortGridNameWarned, 0);
        }
    }

    /// <summary>
    /// The look-alike policy of every name that is chosen: <b>unique by skeleton within its own set</b> (accounts and groups through the Halcyon-owned
    /// <c>name_skeletons</c> table, regions and estates by comparison in memory with the names there are) and <b>not matching a reserved pattern</b> (the operator's list in the database, cached for
    /// <see cref="PatternCacheLife"/> so every process sees an edit without a restart, plus the grid's own name from the configuration), with <c>[NamePolicy] Confusables</c> choosing off, warn or refuse.
    ///
    /// <para>A name has two keys (<see cref="ConfusableSkeleton.Keys"/>); two names are look-alikes when they share one. <b>Accounts and groups</b>: <see cref="Check"/> is the explicit read (is another owner
    /// holding a key) and <see cref="Admit"/> is that check and the claim together; the claim is one statement whose primary key is the backstop for a race, so two look-alikes created at once cannot both
    /// stand. <b>Regions and estates</b>: <see cref="CheckSet"/>. A refusal is only a verdict: callers answer it with one fixed message that says neither the rule nor the pattern nor the name that matched.
    /// Nothing here logs a name, only the set and the id.</para>
    ///
    /// <para>Cost: a check is two skeletons of a short name (static tables, no allocation storm), one indexed read, and the pattern list from memory (one read per five seconds per process); a region or
    /// estate check compares against at most <see cref="MySQLNameStore.MaxSetNames"/> names in memory.</para>
    /// </summary>
    public sealed class NameGuard
    {
        /// <summary>How long a process keeps the pattern list it read: an edit is seen by every process within this, without a restart.</summary>
        public static readonly TimeSpan PatternCacheLife = TimeSpan.FromSeconds(5);

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// The process's guard for the paths that only warn (an estate named after a region the first time it starts; a region registering with the grid server): set once at start-up by the hosting process,
        /// null when the process has none. The paths that refuse are given theirs.
        /// </summary>
        public static NameGuard Shared { get; set; }

        private readonly MySQLNameStore m_store;
        private readonly NamePolicySettings m_settings;
        private readonly TimeProvider m_clock;
        private readonly object m_patternLock = new object();
        private ReservedNamePatterns m_patterns;
        private DateTimeOffset m_patternsRead;

        public NameGuard(MySQLNameStore store, NamePolicySettings settings, TimeProvider clock = null)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            m_settings = settings ?? new NamePolicySettings();
            m_clock = clock ?? TimeProvider.System;
        }

        public ConfusablesMode Mode
        {
            get { return m_settings.Mode; }
        }

        /// <summary>Whether the grid's own name (<c>[GridInfo] gridname</c>) is reserved too: it is a pattern of the configuration, never a stored row.</summary>
        public bool GridNameReserved
        {
            get { return m_settings.GridName.Replace("*", string.Empty, StringComparison.Ordinal).Trim().Length > 0; }
        }

        /// <summary>Whether a verdict is to be answered with a refusal: only in <see cref="ConfusablesMode.Refuse"/>, and only for a name that is not <see cref="NameVerdict.Allowed"/>.</summary>
        public bool Refuses(NameVerdict verdict)
        {
            return m_settings.Mode == ConfusablesMode.Refuse && verdict != NameVerdict.Allowed;
        }

        /// <summary>Whether the name matches a reserved pattern (the stored list, or the grid's name). Off: never. A list never read and unreadable throws, so a failed read is never taken for "nothing is reserved".</summary>
        public bool IsReserved(string name, bool evenWhenOff = false)
        {
            return (evenWhenOff || m_settings.Mode != ConfusablesMode.Off) && Patterns().Matches(name);
        }

        private static bool IsSkeletonSet(NameSet set)
        {
            return set == NameSet.Account || set == NameSet.Group;
        }

        private static bool Fits(string name)
        {
            return name != null && name.Length <= ConfusableSkeleton.MaxInputLength;
        }

        /// <summary>
        /// The explicit check, for an account name (the user name, <see cref="Halcyon.Framework.Communications.AccountRules.CanonicalUserName"/>) or a group name: reserved, or another owner already holds a key
        /// of its skeleton. Records nothing. <paramref name="selfId"/> is the owner that may hold the keys already (its own name).
        /// </summary>
        public NameVerdict Check(NameSet set, string name, string selfId = null, bool allowReserved = false)
        {
            if (!IsSkeletonSet(set))
                throw new ArgumentOutOfRangeException(nameof(set), "Accounts and groups are kept in the table; regions and estates are compared in memory (CheckSet).");
            if (m_settings.Mode == ConfusablesMode.Off)
                return NameVerdict.Allowed;
            if (!Fits(name))
                return NameVerdict.Lookalike;
            if (!allowReserved && IsReserved(name))
                return NameVerdict.Reserved;

            return m_store.IsHeldByAnother(set, ConfusableSkeleton.Keys(name), selfId ?? string.Empty) ? NameVerdict.Lookalike : NameVerdict.Allowed;
        }

        /// <summary>
        /// The check and the claim: the name is the owner's from here on if the verdict lets it be created (a refused name is not recorded, and in warn mode a name that is a look-alike is created and
        /// not recorded, since the key is another's). A creation that fails afterwards calls <see cref="Release"/>.
        /// </summary>
        public NameVerdict Admit(NameSet set, string name, string ownerId, bool allowReserved = false)
        {
            return AdmitWith(set, name, ownerId, allowReserved, keys => m_store.TryClaim(set, keys, ownerId));
        }

        /// <summary>
        /// The claim of an account that already holds keys (a rename, ADR 0052 point 5): the check and the claim of <see cref="Admit"/>, except that a key the owner holds already is no clash (an account is no look-alike of its own
        /// old name) and is not claimed again. <paramref name="claimed"/> is the hashes of the keys this call recorded: a refusal or failure afterwards passes them to <see cref="ReleaseKeys"/>, which frees those and
        /// no others, so the old name's keys stay with the account.
        /// </summary>
        public NameVerdict AdmitAdditional(NameSet set, string name, string ownerId, out IReadOnlyList<string> claimed, bool allowReserved = false)
        {
            IReadOnlyList<string> recorded = Array.Empty<string>();
            NameVerdict verdict = AdmitWith(set, name, ownerId, allowReserved, keys =>
            {
                bool ok = m_store.ClaimNew(set, keys, ownerId, out IReadOnlyList<string> fresh);
                recorded = fresh ?? Array.Empty<string>();
                return ok;
            });
            claimed = recorded;
            return verdict;
        }

        private NameVerdict AdmitWith(NameSet set, string name, string ownerId, bool allowReserved, Func<IReadOnlyList<string>, bool> claim)
        {
            if (!IsSkeletonSet(set))
                throw new ArgumentOutOfRangeException(nameof(set), "Accounts and groups are kept in the table; regions and estates are compared in memory (CheckSet).");
            if (m_settings.Mode == ConfusablesMode.Off)
                return NameVerdict.Allowed;

            NameVerdict verdict;
            if (!Fits(name))
                verdict = NameVerdict.Lookalike;
            else if (!allowReserved && IsReserved(name))
                verdict = NameVerdict.Reserved;
            else
                verdict = claim(ConfusableSkeleton.Keys(name)) ? NameVerdict.Allowed : NameVerdict.Lookalike;

            // A reserved name in warn mode is let through: it is claimed like any other, so its look-alikes are still seen.
            if (verdict == NameVerdict.Reserved && m_settings.Mode == ConfusablesMode.Warn && Fits(name))
                claim(ConfusableSkeleton.Keys(name));

            Report(set, verdict, ownerId);
            return verdict;
        }

        /// <summary>Forgets exactly these keys (hashes, as <see cref="AdmitAdditional"/> returned them) of the owner in the set: a rename that did not finish. The owner's other keys stay. Off: nothing was recorded.</summary>
        public void ReleaseKeys(NameSet set, string ownerId, IReadOnlyList<string> claimed)
        {
            if (m_settings.Mode != ConfusablesMode.Off && claimed != null && claimed.Count > 0)
                m_store.ReleaseKeys(set, ownerId, claimed);
        }

        /// <summary>Forgets what the owner holds in the set: a creation that did not finish, a group that is gone. Off: nothing was recorded.</summary>
        public void Release(NameSet set, string ownerId)
        {
            if (m_settings.Mode != ConfusablesMode.Off)
                m_store.Release(set, ownerId);
        }

        /// <summary>
        /// The check for a set that is compared in memory (a region's name against <see cref="MySQLNameStore.RegionNames"/>, an estate's against <see cref="MySQLNameStore.EstateNames"/>), and the same
        /// reserved patterns. <paramref name="selfId"/> is the region or estate being renamed or registered: its own name is not a clash.
        /// </summary>
        public NameVerdict CheckSet(NameSet set, string name, string selfId = null, bool allowReserved = false)
        {
            if (set != NameSet.Region && set != NameSet.Estate)
                throw new ArgumentOutOfRangeException(nameof(set), "Accounts and groups have the table (Check, Admit).");
            if (m_settings.Mode == ConfusablesMode.Off)
                return NameVerdict.Allowed;

            NameVerdict verdict = CheckAgainst(set, name, selfId, set == NameSet.Region ? m_store.RegionNames() : m_store.EstateNames(), allowReserved);
            Report(set, verdict, selfId);
            return verdict;
        }

        /// <summary>
        /// The check for a path that <b>never refuses</b> (a region definition read at start-up, an estate made the first time its region starts, a region registering with the grid
        /// server): the verdict is logged as a warning (in <c>warn</c> and <c>refuse</c> mode; <c>off</c> checks nothing) and returned, and a failure to check is logged and is no verdict, because refusing a region to
        /// start over its name would be worse than the look-alike. Never throws.
        /// </summary>
        public NameVerdict WarnAboutSet(NameSet set, string name, string selfId)
        {
            if (m_settings.Mode == ConfusablesMode.Off)
                return NameVerdict.Allowed;

            try
            {
                NameVerdict verdict = CheckAgainst(set, name, selfId, set == NameSet.Region ? m_store.RegionNames() : m_store.EstateNames());
                if (verdict != NameVerdict.Allowed)
                {
                    m_log.WarnFormat("[NAMES]: The {0} {1} {2}; it is kept (a region is never refused its name at start-up). halcyon-admin names conflicts --set {0}s lists them.", set.ToString().ToLowerInvariant(), selfId,
                        verdict == NameVerdict.Reserved ? "matches a reserved name pattern" : "looks like another name of the set");
                }

                return verdict;
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[NAMES]: The {0} {1} could not be checked against the other names ({2}); it is kept", set.ToString().ToLowerInvariant(), selfId, e.GetType().Name);
                return NameVerdict.Allowed;
            }
        }

        /// <summary>The comparison itself, over names the caller read: the verdict of <paramref name="name"/> against <paramref name="existing"/> (an entry with the id <paramref name="selfId"/> is the name's own).</summary>
        public NameVerdict CheckAgainst(NameSet set, string name, string selfId, IEnumerable<NamedId> existing, bool allowReserved = false)
        {
            if (m_settings.Mode == ConfusablesMode.Off)
                return NameVerdict.Allowed;
            if (!Fits(name))
                return NameVerdict.Lookalike;
            if (!allowReserved && IsReserved(name))
                return NameVerdict.Reserved;

            // The candidate's keys are taken once, not once for each of up to 20,000 names.
            string[] keys = ConfusableSkeleton.Keys(name);
            foreach (NamedId other in existing ?? Enumerable.Empty<NamedId>())
            {
                if (other.Name == null || (selfId != null && string.Equals(other.Id, selfId, StringComparison.OrdinalIgnoreCase)))
                    continue;
                // A stored name longer than a name may be (a row written by hand) cannot be a clash with a name that was checked and cut.
                if (Fits(other.Name) && ConfusableSkeleton.AreAlike(keys, ConfusableSkeleton.Keys(other.Name)))
                    return NameVerdict.Lookalike;
            }

            return NameVerdict.Allowed;
        }

        private void Report(NameSet set, NameVerdict verdict, string id)
        {
            if (verdict != NameVerdict.Allowed && m_settings.Mode == ConfusablesMode.Warn)
            {
                m_log.WarnFormat("[NAMES]: A new {0} name ({1}) {2}; the name is allowed because [NamePolicy] Confusables is warn", set.ToString().ToLowerInvariant(), id,
                    verdict == NameVerdict.Reserved ? "matches a reserved pattern" : "looks like another name of the set");
            }
        }

        private ReservedNamePatterns Patterns()
        {
            lock (m_patternLock)
            {
                DateTimeOffset now = m_clock.GetUtcNow();
                if (m_patterns != null && now - m_patternsRead < PatternCacheLife)
                    return m_patterns;

                try
                {
                    IEnumerable<string> list = m_store.Patterns().Select(p => p.Pattern);
                    string grid = m_settings.GridName.Replace("*", string.Empty, StringComparison.Ordinal).Trim();
                    if (grid.Length > 0)
                        list = list.Append("*" + grid + "*");
                    m_patterns = ReservedNamePatterns.Compile(list);
                }
                catch (Exception e) when (m_patterns != null)
                {
                    // The database is away: the list read last stays in force, and the next try is a life from now. The exception's type, not its message.
                    m_log.WarnFormat("[NAMES]: The reserved name patterns could not be read ({0}); the list read earlier stays in force", e.GetType().Name);
                }

                m_patternsRead = now;
                return m_patterns;
            }
        }
    }
}
