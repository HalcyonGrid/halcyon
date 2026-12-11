using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using LibreMetaverse;

namespace Halcyon.Testing
{
    /// <summary>
    /// A user data layer for the tests of the one function that makes an account (ADR 0051 decision 3.1): names in <see cref="Taken"/> are accounts that exist, <see cref="UserProfileManager.AddUser(string, string, string, string, uint, uint, UUID, bool, out bool, out NameVerdict)"/>
    /// writes down what it was asked and, like the real one, hashes the password with the layer's own hasher, so a test can count the hashes a refusal cost (none). No database, no inventory.
    /// </summary>
    public sealed class FakeAccountUsers : UserProfileManager
    {
        /// <summary>One call of the layer's creation: what the function asked it for.</summary>
        public sealed record Call(string FirstName, string LastName, string Email, uint RegionX, uint RegionY, UUID Id, bool AllowReservedName);

        /// <summary>The plugin: answers a lookup by name from <see cref="FakeAccountUsers.Taken"/> and nothing else.</summary>
        public class Plugin : DispatchProxy
        {
            public FakeAccountUsers Owner;

            protected override object Invoke(MethodInfo method, object[] args)
            {
                // a database that is away: the strict read throws, and the nullable one says null (what MySQLUserData does)
                if (Owner != null && Owner.LookupsFail && method.Name == "ReadUserByName")
                    throw new System.IO.IOException("the database could not be reached");
                if ((method.Name == "GetUserByName" || method.Name == "ReadUserByName") && Owner != null && !Owner.LookupsFail && Owner.Taken.Contains(Key((string)args[0], (string)args[1])))
                    return new UserProfileData { ID = UUID.Random(), FirstName = (string)args[0], SurName = (string)args[1] };
                return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
            }
        }

        public FakeAccountUsers()
            : base(null)
        {
            IUserDataPlugin plugin = DispatchProxy.Create<IUserDataPlugin, Plugin>();
            ((Plugin)(object)plugin).Owner = this;
            AddPlugin(plugin);
        }

        /// <summary>The accounts that exist, as <c>first last</c> in lower case.</summary>
        public HashSet<string> Taken { get; } = new HashSet<string>(StringComparer.Ordinal);

        public List<Call> Calls { get; } = new List<Call>();

        /// <summary>Every lookup fails, as a database that is away makes it (an account lookup answers no answer, never "there is none").</summary>
        public bool LookupsFail { get; set; }

        /// <summary>Makes the lookups fail from the moment a creation is asked for (the database went away during it).</summary>
        public bool LookupsFailAfterTheCreationIsAsked { get; set; }

        /// <summary>The accounts <see cref="GetUserProfile(UUID, bool)"/> finds by id, for a caller that reads an account's age.</summary>
        public Dictionary<UUID, UserProfileData> Profiles { get; } = new Dictionary<UUID, UserProfileData>();

        public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
        {
            return !LookupsFail && Profiles.TryGetValue(uuid, out UserProfileData profile) ? profile : null;
        }

        public override UserProfileData LookUpUserProfile(UUID uuid, bool forceRefresh, out bool answered)
        {
            answered = !LookupsFail;
            return !LookupsFail && Profiles.TryGetValue(uuid, out UserProfileData profile) ? profile : null;
        }

        /// <summary>What the next creation answers: a lost race (the claim of the name's skeleton failed) when set to a verdict, otherwise it makes the account.</summary>
        public NameVerdict LoseTheRaceWith { get; set; } = NameVerdict.Allowed;

        /// <summary>Makes the creation answer no account and no refusal, as a write that failed does.</summary>
        public bool FailToStore { get; set; }

        /// <summary>With <see cref="FailToStore"/>: the name is another account's by the time the answer is looked at (a creation that lost the race for the name itself).</summary>
        public bool NameAppearsMeanwhile { get; set; }

        /// <summary>Makes the creation throw.</summary>
        public bool Throw { get; set; }

        /// <summary>Makes the creation throw after the account row was stored, as a failure that comes after the insert does: the account exists and the caller is told it failed.</summary>
        public bool ThrowAfterStoring { get; set; }

        /// <summary>Whether the account's inventory is reported as made.</summary>
        public bool InventoryCreated { get; set; } = true;

        public static string Key(string first, string last)
        {
            return first.ToLowerInvariant() + " " + last.ToLowerInvariant();
        }

        public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }

        public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }

        public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }

        public override UUID AddUser(string firstName, string lastName, string password, string email, uint regX, uint regY, UUID uuid, bool allowReservedName, out bool inventoryCreated, out NameVerdict refusal)
        {
            Calls.Add(new Call(firstName, lastName, email, regX, regY, uuid, allowReservedName));
            if (LookupsFailAfterTheCreationIsAsked)
                LookupsFail = true;
            inventoryCreated = false;
            refusal = NameVerdict.Allowed;

            // What the real layer does first and what a refusal must not have cost.
            Passwords.HashNewPassword(password, out _, out _);

            if (Throw)
                throw new InvalidOperationException("the database is away");
            if (LoseTheRaceWith != NameVerdict.Allowed)
            {
                refusal = LoseTheRaceWith;
                return UUID.Zero;
            }
            if (FailToStore)
            {
                if (NameAppearsMeanwhile)
                    Taken.Add(Key(firstName, lastName));
                return UUID.Zero;
            }

            Taken.Add(Key(firstName, lastName));
            Profiles[uuid] = new UserProfileData { ID = uuid, FirstName = firstName, SurName = lastName };
            if (ThrowAfterStoring)
                throw new InvalidOperationException("the database went away after the row was stored");
            inventoryCreated = InventoryCreated;
            return uuid;
        }
    }
}
