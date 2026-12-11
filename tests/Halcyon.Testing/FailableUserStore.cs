using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Testing
{
    /// <summary>
    /// A user store that can be made to fail, behaving as <c>MySQLUserData</c> does when its database is away (handoff brief 123 item L3): a <c>Read...</c> call throws, and the nullable <c>Get...</c> call logs and answers
    /// null, which is what every caller of it takes for "no such account". With <see cref="Fail"/> clear it answers from <see cref="Accounts"/> and <see cref="Agents"/>.
    /// </summary>
    public class FailableUserStore : DispatchProxy
    {
        public readonly Dictionary<UUID, UserProfileData> Accounts = new Dictionary<UUID, UserProfileData>();
        public readonly Dictionary<UUID, UserAgentData> Agents = new Dictionary<UUID, UserAgentData>();
        public readonly List<AvatarPickerAvatar> Pickers = new List<AvatarPickerAvatar>();

        /// <summary>Every read fails.</summary>
        public volatile bool Fail;

        /// <summary>Only the reads by an account's id fail; the reads by name succeed (a database that goes away between two reads of one login).</summary>
        public volatile bool FailById;

        /// <summary>Every call, by the interface method's name.</summary>
        public readonly List<string> Calls = new List<string>();

        /// <summary>The accounts stored by <c>AddNewUserProfile</c>; the store fails from the moment it is called (the database went away right after the insert).</summary>
        public volatile bool FailAfterAddingAnAccount;

        public static (IUserDataPlugin Plugin, FailableUserStore Store) Make()
        {
            IUserDataPlugin plugin = Create<IUserDataPlugin, FailableUserStore>();
            return (plugin, (FailableUserStore)(object)plugin);
        }

        private bool ByIdFails => Fail || FailById;

        private UserProfileData ById(UUID id)
        {
            lock (Accounts)
                return Accounts.TryGetValue(id, out UserProfileData found) ? found : null;
        }

        private UserProfileData ByName(string first, string last)
        {
            lock (Accounts)
            {
                foreach (UserProfileData account in Accounts.Values)
                {
                    if (String.Equals(account.FirstName, first, StringComparison.OrdinalIgnoreCase) && String.Equals(account.SurName, last, StringComparison.OrdinalIgnoreCase))
                        return account;
                }
            }
            return null;
        }

        private UserAgentData AgentOf(UUID id)
        {
            lock (Accounts)
                return Agents.TryGetValue(id, out UserAgentData found) ? found : null;
        }

        private static Exception Away()
        {
            return new System.IO.IOException("the database could not be reached");
        }

        protected override object Invoke(MethodInfo method, object[] args)
        {
            lock (Calls)
                Calls.Add(method.Name);

            switch (method.Name)
            {
                // the strict reads: a failure is thrown
                case "ReadUserByUUID":
                    if (ByIdFails)
                        throw Away();
                    return ById((UUID)args[0]);
                case "ReadUserByName":
                    if (Fail)
                        throw Away();
                    return ByName((string)args[0], (string)args[1]);
                case "ReadAgentByUUID":
                    if (ByIdFails)
                        throw Away();
                    return AgentOf((UUID)args[0]);
                case "ReadPickerResults":
                    if (Fail)
                        throw Away();
                    return new List<AvatarPickerAvatar>(Pickers);

                // the nullable reads: a failure is logged by the real one, and the caller sees null
                case "GetUserByUUID":
                    return ByIdFails ? null : ById((UUID)args[0]);
                case "GetUserByName":
                    return Fail ? null : ByName((string)args[0], (string)args[1]);
                case "GetAgentByUUID":
                    return ByIdFails ? null : AgentOf((UUID)args[0]);
                case "GeneratePickerResults":
                    return Fail ? new List<AvatarPickerAvatar>() : new List<AvatarPickerAvatar>(Pickers);

                case "AddNewUserProfile":
                    UserProfileData added = (UserProfileData)args[0];
                    lock (Accounts)
                        Accounts[added.ID] = added;
                    if (FailAfterAddingAnAccount)
                        Fail = true;
                    return null;
            }

            return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
        }
    }
}
