using System;
using System.Net;
using Halcyon.Framework.Names;
using Halcyon.Security;
using LibreMetaverse;

namespace Halcyon.Framework.Communications
{
    /// <summary>How a creation of an account came out: one word per way it can end, never a cause (ADR 0051 decision 3.1).</summary>
    public enum AccountCreationOutcome
    {
        /// <summary>The account exists (its starting inventory may still be pending: <see cref="AccountCreationResult.InventoryCreated"/>).</summary>
        Created,
        BadFirstName,
        /// <summary>The last name is not a name, or it is the single-name placeholder in other letters.</summary>
        BadLastName,
        BadPassword,
        BadEmail,
        BadStartRegion,
        /// <summary>An account with that name exists already.</summary>
        NameInUse,
        /// <summary>The name is a look-alike of another account's or matches a reserved pattern (with no override), at the check or at the claim that is the backstop for a race.</summary>
        NameUnavailable,
        /// <summary>The login gate had no slot for the hash (see <see cref="AccountCreationResult.GateRefusal"/>).</summary>
        Busy,
        /// <summary>The store failed; the log says so, with no name.</summary>
        Failed,
    }

    /// <summary>What a path asks the one function to make (ADR 0051 decision 3.1).</summary>
    public sealed class AccountCreationRequest
    {
        public string FirstName { get; init; }

        /// <summary>Null or empty: a single-name account.</summary>
        public string LastName { get; init; }

        public string Password { get; init; }

        /// <summary>Null or empty: none.</summary>
        public string Email { get; init; }

        /// <summary>Null: <see cref="AccountRules.DefaultStartRegion"/>.</summary>
        public uint? RegionX { get; init; }

        public uint? RegionY { get; init; }

        /// <summary>The account's id; <see cref="UUID.Zero"/> makes a random one.</summary>
        public UUID Id { get; init; } = UUID.Zero;

        /// <summary>Only a caller that holds the override (<c>names:override</c>, or the operator's own console) sets this.</summary>
        public bool AllowReservedName { get; init; }

        /// <summary>The operator's own console takes the password, the email and the start region as it is given; the names are held to the rule all the same.</summary>
        public bool Lenient { get; init; }

        /// <summary>The gate that bounds the hashes in flight; null takes none (the console).</summary>
        public LoginGate Gate { get; init; }

        /// <summary>The address the gate counts the slot against; null counts none.</summary>
        public IPAddress Address { get; init; }
    }

    /// <summary>What the one function made, or why it did not.</summary>
    public sealed class AccountCreationResult
    {
        public AccountCreationOutcome Outcome { get; init; }

        public UUID Id { get; init; } = UUID.Zero;

        /// <summary>The first name as stored (NFC), when there was one to check.</summary>
        public string FirstName { get; init; }

        /// <summary>The last name as stored (NFC; <see cref="AccountRules.SingleNameLastName"/> for a single-name account).</summary>
        public string LastName { get; init; }

        /// <summary>False when the account exists but its starting inventory could not be made: its first login makes it.</summary>
        public bool InventoryCreated { get; init; } = true;

        /// <summary>True when the account's name matches a reserved pattern and was made because the caller held the override.</summary>
        public bool ReservedNameOverridden { get; init; }

        /// <summary>With <see cref="AccountCreationOutcome.Busy"/>: whether the whole gate was full or only the address's share.</summary>
        public GateRefusal GateRefusal { get; init; }

        /// <summary>
        /// With <see cref="AccountCreationOutcome.Failed"/>: whether the account's row may exist all the same (the failure came while it was being stored, or the store could not be asked afterwards). A caller that spent
        /// something on the attempt (a single-use code) gives it back only when this is false. False for every other outcome: nothing was stored.
        /// </summary>
        public bool AccountMayExist { get; init; }

        public bool Created
        {
            get { return Outcome == AccountCreationOutcome.Created; }
        }
    }

    /// <summary>
    /// The one function that makes an account (ADR 0051 decision 3.1): the admin API's <c>POST /v1/users</c>, the user server's console (<c>create user</c>, <c>ensure user</c>) and sign-up all call it, so that a name
    /// is held to one rule whatever the way in. In this order, each refusal one <see cref="AccountCreationOutcome"/> and none of them costing a hash: the names composed to NFC and checked (a first name alone is a single-name
    /// account, stored as <c>Resident</c>, with a look-alike of that word refused), the password, the email and the start region (all three as given when <see cref="AccountCreationRequest.Lenient"/>), the name in use, the look-alike
    /// and reserved-name policy (<see cref="UserProfileManager.Names"/>), a slot of the login gate for the Argon2id hash, and then <see cref="UserProfileManager.AddUser(string, string, string, string, uint, uint, UUID, bool, out bool, out NameVerdict)"/>, whose
    /// claim of the name's skeleton keys is the backstop for two creations at once. It is synchronous (a caller on a request thread runs it on a thread of its own), logs the type of a failure and no name or password, and
    /// never decides who may ask: the override of a reserved name is the caller's to check.
    /// </summary>
    public static class AccountCreation
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Makes the account, or says in one word why not. Never throws for a refusal or for a store that fails (<see cref="AccountCreationOutcome.Failed"/>).</summary>
        public static AccountCreationResult Create(UserProfileManager users, AccountCreationRequest request)
        {
            if (users == null)
                throw new ArgumentNullException(nameof(users));
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            AccountCreationResult badName = NormaliseNames(request.FirstName, request.LastName, out string firstName, out string lastName);
            if (badName != null)
                return badName;

            uint regionX = request.RegionX ?? AccountRules.DefaultStartRegion;
            uint regionY = request.RegionY ?? AccountRules.DefaultStartRegion;
            if (!request.Lenient)
            {
                if (!AccountRules.IsValidPassword(request.Password))
                    return Refused(AccountCreationOutcome.BadPassword, firstName, lastName);
                if (!AccountRules.IsValidEmail(request.Email))
                    return Refused(AccountCreationOutcome.BadEmail, firstName, lastName);
                if (regionX > AccountRules.MaxRegionCoordinate || regionY > AccountRules.MaxRegionCoordinate)
                    return Refused(AccountCreationOutcome.BadStartRegion, firstName, lastName);
            }

            string password = request.Password ?? string.Empty;
            string email = request.Email ?? string.Empty;
            UUID id = request.Id == UUID.Zero ? UUID.Random() : request.Id;

            // The look-alike policy: an explicit check first, before the Argon2id hash is paid for. A name that matches a reserved pattern may be made by a caller that holds the override and asks for
            // it; a look-alike of another account's name never. One outcome for both refusals: nothing says which rule, which pattern or which account it was.
            AccountCreationResult unavailable = CheckAvailability(users, firstName, lastName, request.AllowReservedName, out bool overridden);
            if (unavailable != null)
                return unavailable;

            // The Argon2id hash is the cost: past the gate's bound the request is refused at once, as a login is.
            IDisposable slot = null;
            GateRefusal gateRefusal = GateRefusal.None;
            if (request.Gate != null)
            {
                slot = request.Gate.TryEnter(request.Address, out gateRefusal);
                if (slot == null)
                    return new AccountCreationResult { Outcome = AccountCreationOutcome.Busy, FirstName = firstName, LastName = lastName, GateRefusal = gateRefusal };
            }

            UUID made;
            bool inventoryCreated = true;
            NameVerdict refusal = NameVerdict.Allowed;
            try
            {
                made = users.AddUser(firstName, lastName, password, email, regionX, regionY, id, overridden, out inventoryCreated, out refusal);
            }
            catch (Exception e)
            {
                // The type only: a message may quote a statement. The account row may exist without its inventory; the name is then taken until an operator deals with it.
                m_log.ErrorFormat("[ACCOUNTS]: Creating an account failed ({0}); the log of the user data layer says more. The account may exist without its starting inventory.", e.GetType().Name);
                return new AccountCreationResult { Outcome = AccountCreationOutcome.Failed, FirstName = firstName, LastName = lastName, AccountMayExist = RowMayExist(users, id) };
            }
            finally
            {
                slot?.Dispose();
            }

            if (made == UUID.Zero && refusal != NameVerdict.Allowed)
            {
                // The check above passed and the claim lost a race with another creation of a look-alike.
                return Refused(AccountCreationOutcome.NameUnavailable, firstName, lastName);
            }

            if (made == UUID.Zero)
            {
                // AddUser refuses a name in use and also answers zero for a failed insert: which one it was is told by whether the name exists now.
                bool taken;
                try
                {
                    taken = users.ReadUserProfile(firstName, lastName, false) != null;
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[ACCOUNTS]: Reading back a new account failed ({0}).", e.GetType().Name);
                    taken = false;
                }
                return Refused(taken ? AccountCreationOutcome.NameInUse : AccountCreationOutcome.Failed, firstName, lastName);
            }

            return new AccountCreationResult
            {
                Outcome = AccountCreationOutcome.Created,
                Id = made,
                FirstName = firstName,
                LastName = lastName,
                InventoryCreated = inventoryCreated,
                ReservedNameOverridden = overridden,
            };
        }

        /// <summary>
        /// Sign-up's way in (ADR 0051 decision 3.2): the same function with nothing a stranger may not ask for. There is no parameter for the override of a reserved name, an email address, a start region or an id, and the
        /// password is held to the rule (never lenient). A new resident gets what <c>POST /v1/users</c> gives with nothing else said: the configured start region, the starting inventory and the default outfit.
        /// </summary>
        /// <param name="gate">Bounds the hashes in flight; null takes none.</param>
        /// <param name="address">The visitor's address, for the gate's share per address; null counts none.</param>
        public static AccountCreationResult CreateForSignUp(UserProfileManager users, string firstName, string lastName, string password, LoginGate gate, IPAddress address)
        {
            return Create(users, new AccountCreationRequest { FirstName = firstName, LastName = lastName, Password = password, Gate = gate, Address = address });
        }

        /// <summary>
        /// Whether a name could be taken now, by the same rules as <see cref="Create"/> and without making anything (an application asks it, ADR 0051 decision 6.1): <see cref="AccountCreationOutcome.Created"/> means the name is
        /// free and fine, with <see cref="AccountCreationResult.FirstName"/> and <see cref="AccountCreationResult.LastName"/> as they would be stored; any other outcome is the refusal. Never the override of a reserved name.
        /// It records nothing (the claim of the name's skeleton keys is made by the creation), costs no hash, and so is no promise: the creation checks again.
        /// </summary>
        public static AccountCreationResult CheckNameForSignUp(UserProfileManager users, string firstName, string lastName)
        {
            if (users == null)
                throw new ArgumentNullException(nameof(users));

            AccountCreationResult badName = NormaliseNames(firstName, lastName, out string first, out string last);
            if (badName != null)
                return badName;
            AccountCreationResult unavailable = CheckAvailability(users, first, last, false, out _);
            return unavailable ?? new AccountCreationResult { Outcome = AccountCreationOutcome.Created, FirstName = first, LastName = last };
        }

        /// <summary>
        /// Whether the account with this id may exist now, after a creation that threw: true when it is found, and true when the store cannot be asked (not knowing is not "no": a single-use code spent on it is not given back).
        /// </summary>
        private static bool RowMayExist(UserProfileManager users, UUID id)
        {
            try
            {
                UserProfileData found = users.LookUpUserProfile(id, true, out bool answered);
                return found != null || !answered;
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>
        /// Whether the names and the password pass the rules that need no read and no hash (the same checks, in the same order, as the first steps of <see cref="CreateForSignUp"/>): <see cref="AccountCreationOutcome.Created"/>
        /// when they do (nothing was made: it is a question), otherwise the refusal. Sign-up asks it before it takes the use of an invitation code, so that a post the rules refuse spends nothing. It says nothing of
        /// whether the name is free: that is a read, and for a code-gated sign-up it is an answer only a valid code buys.
        /// </summary>
        public static AccountCreationResult CheckFormForSignUp(string firstName, string lastName, string password)
        {
            AccountCreationResult badName = NormaliseNames(firstName, lastName, out string first, out string last);
            if (badName != null)
                return badName;
            if (!AccountRules.IsValidPassword(password))
                return Refused(AccountCreationOutcome.BadPassword, first, last);
            return new AccountCreationResult { Outcome = AccountCreationOutcome.Created, FirstName = first, LastName = last };
        }

        /// <summary>
        /// The names of a new account, or of an account that is renamed (ADR 0052 point 5), read by the one rule: composed to NFC, 1 to 32 characters each from the identifier profile, a last name left out or empty the placeholder
        /// <c>Resident</c>, and <c>Resident</c> in other letters refused. <see cref="AccountCreationOutcome.Created"/> when they pass (then <paramref name="firstName"/> and <paramref name="lastName"/> are what is stored), otherwise
        /// <see cref="AccountCreationOutcome.BadFirstName"/> or <see cref="AccountCreationOutcome.BadLastName"/>. Nothing is looked up.
        /// </summary>
        public static AccountCreationOutcome ReadNames(string typedFirst, string typedLast, out string firstName, out string lastName)
        {
            AccountCreationResult bad = NormaliseNames(typedFirst, typedLast, out firstName, out lastName);
            return bad == null ? AccountCreationOutcome.Created : bad.Outcome;
        }

        /// <summary>The names composed to NFC and held to the rules; null when they pass.</summary>
        private static AccountCreationResult NormaliseNames(string typedFirst, string typedLastName, out string firstName, out string lastName)
        {
            lastName = null;

            // Names are stored composed (NFC): a client may send the decomposed spelling. A name is validated after this, never before.
            firstName = AccountRules.NormalizeName(typedFirst);
            if (!AccountRules.IsValidFirstName(firstName))
                return Refused(AccountCreationOutcome.BadFirstName, null, null);

            // A first name alone is a single-name account: the last name is the placeholder Resident, which the viewers hide. A last name that looks like the placeholder (in other letters, or with letters from
            // another script) is refused, so "first resident" cannot pose as the single-name "first". A last name that cannot be composed (an unpaired surrogate) is a bad name, never a single-name account.
            string typedLast = AccountRules.NormalizeName(typedLastName);
            if (typedLast == null && !string.IsNullOrEmpty(typedLastName))
                return Refused(AccountCreationOutcome.BadLastName, firstName, null);
            lastName = AccountRules.StoredLastName(typedLast);
            if (!AccountRules.IsValidName(lastName) || AccountRules.IsResidentLookalike(lastName))
                return Refused(AccountCreationOutcome.BadLastName, firstName, null);

            return null;
        }

        /// <summary>The name in use, and the look-alike and reserved-name policy; null when the name may be taken.</summary>
        private static AccountCreationResult CheckAvailability(UserProfileManager users, string firstName, string lastName, bool allowReservedName, out bool overridden)
        {
            overridden = false;
            try
            {
                string canonical = AccountRules.CanonicalUserName(firstName, lastName);
                if (users.Names != null)
                {
                    // The name in use (whatever its case, accents and width: the column's collation) is its own answer, whatever the policy says of it.
                    // A lookup that could not be made throws (AccountLookupFailedException) and is refused below as a failure: a name that could not be looked up is never free.
                    if (users.ReadUserProfile(firstName, lastName, false) != null)
                        return Refused(AccountCreationOutcome.NameInUse, firstName, lastName);

                    NameVerdict verdict = users.Names.Check(NameSet.Account, canonical);
                    if (verdict == NameVerdict.Reserved && allowReservedName)
                    {
                        overridden = true;
                        verdict = users.Names.Check(NameSet.Account, canonical, null, true);
                    }

                    if (users.Names.Refuses(verdict))
                        return Refused(AccountCreationOutcome.NameUnavailable, firstName, lastName);
                }

                return null;
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[ACCOUNTS]: Checking the name of a new account failed ({0}); the account was not created.", e.GetType().Name);
                return Refused(AccountCreationOutcome.Failed, firstName, lastName);
            }
        }

        private static AccountCreationResult Refused(AccountCreationOutcome outcome, string firstName, string lastName)
        {
            return new AccountCreationResult { Outcome = outcome, FirstName = firstName, LastName = lastName };
        }
    }
}
