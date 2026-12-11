/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Reflection;
using log4net;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Console;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.Framework;
using Halcyon.Grid.UserServer.Modules;

namespace Halcyon.Grid.UserServer
{
    public class UserServerCommandModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected CommandConsole m_console;
        protected UserConfig m_cfg;

        protected UserDataBaseService m_userDataBaseService;
        protected UserLoginService m_loginService;

        protected IGridServiceCore m_core;

        public UserServerCommandModule()
        {
        }

        public void Initialize(IGridServiceCore core)
        {
            m_core = core;
        }

        public void PostInitialize()
        {
            UserConfig cfg;
            if (m_core.TryGet<UserConfig>(out cfg))
            {
                m_cfg = cfg;
            }

            UserDataBaseService userDBservice;
            if (m_core.TryGet<UserDataBaseService>(out userDBservice))
            {
                m_userDataBaseService = userDBservice;
            }

            UserLoginService loginService;
            if (m_core.TryGet<UserLoginService>(out loginService))
            {
                m_loginService = loginService;
            }

            CommandConsole console;
            if ((m_core.TryGet<CommandConsole>(out console)) && (m_cfg != null)
                && (m_userDataBaseService != null) && (m_loginService != null))
            {
                RegisterConsoleCommands(console);
            }
        }

        public void RegisterHandlers(BaseHttpServer httpServer)
        {

        }

        private void RegisterConsoleCommands(CommandConsole console)
        {
            m_console = console;
            m_console.Commands.AddCommand("userserver", false, "create user",
                    "create user [<first> [<last> [<pass> [<x> <y> [<email> [<uuid>]]]]]]",
                    "Create a new user account (with no last name, a single-name account: the last name is Resident, which viewers hide)", RunCommand);

            m_console.Commands.AddCommand("userserver", false, "ensure user",
                    "ensure user <first> <last> <pass> <x> <y> <email> [<uuid>]",
                    "Create the user account if no account has that name; leave an existing one as it is (for start-up command files)", RunCommand);

            m_console.Commands.AddCommand("userserver", false, "ensure test-data",
                    "ensure test-data <first> <last> <friend first> <friend last>",
                    "TEST GRIDS ONLY (the accounts must be the test grid's own, Test User and Test Friend at their fixed ids; others are refused): make the two accounts friends with full rights, put both in the group \"Halcyon Testers\" (the first founds it) and give each a \"Test Kit\" inventory folder; whatever is there already is left as it is (for start-up command files; handoff brief 59)", RunCommand);

            m_console.Commands.AddCommand("userserver", false, "reset user password",
                    "reset user password [<first> [<last> [<new password>]]]",
                    "Reset a user's password", RunCommand);

            m_console.Commands.AddCommand("userserver", false, "show password-stats",
                    "show password-stats",
                    "Show how many accounts have an Argon2id password hash, how many only the legacy one, and how many are blocked", RunCommand);

            m_console.Commands.AddCommand("userserver", false, "login level",
                    "login level <level>",
                    "Set the minimum user level to log in", HandleLoginCommand);

            m_console.Commands.AddCommand("userserver", false, "login reset",
                    "login reset",
                    "Reset the login level to allow all users",
                    HandleLoginCommand);

            m_console.Commands.AddCommand("userserver", false, "login text",
                    "login text <text>",
                    "Set the text users will see on login", HandleLoginCommand);

            m_console.Commands.AddCommand("userserver", false, "logoff-user",
                    "logoff-user <first> <last> <message>",
                    "Log off a named user", RunCommand);

            m_console.Commands.AddCommand("default", false, "default regions",
                                          "default regions [<filename>]",
                                          "Show or set the default region locations via a file of locations", HandleDefault);
            m_console.Commands.AddCommand("default", false, "default logins",
                                          "default logins [<filename>]",
                                          "Show or set the initial region locations for new users via a file of locations", HandleDefault);

        }

        #region Console Command Handlers
        public void do_create(string[] args)
        {
            switch (args[0])
            {
                case "user":
                    CreateUser(args);
                    break;
            }
        }

        /// <summary>
        /// "ensure user": the same as "create user", but an account that already exists is not an error. It lets a
        /// start-up command file make a known account on every start (the Compose grids' test account).
        /// </summary>
        protected void do_ensure(string[] args)
        {
            if (args.Length > 0 && args[0] == "user")
                CreateUser(args, existingIsFine: true);
            else if (args.Length == 5 && args[0] == "test-data")
                EnsureTestData(args[1], args[2], args[3], args[4]);
            else if (args.Length > 0 && args[0] == "test-data")
                m_log.Error("[TEST DATA]: Usage: ensure test-data <first> <last> <friend first> <friend last>");
        }

        /// <summary>
        /// "ensure test-data": what a test grid comes with besides its accounts (<see cref="Halcyon.Data.TestGridData"/>): the friendship, the group and the
        /// Test Kit of each account. An account that does not exist is a warning, not a stop, so a start-up file may name accounts before they are made;
        /// accounts that do not have the test accounts' ids (<see cref="Halcyon.Data.TestGridData.TestUserId"/>, <see cref="Halcyon.Data.TestGridData.TestFriendId"/>)
        /// are refused, with nothing made; each part runs on its own (<see cref="Halcyon.Data.TestGridData.Run"/>).
        /// </summary>
        protected void EnsureTestData(string firstName, string lastName, string friendFirstName, string friendLastName)
        {
            Halcyon.Data.IInventoryStorage storage = ProviderRegistry.Instance.Get<Halcyon.Data.InventoryProviders>().GetProvider();
            LibraryRootFolder library = new LibraryRootFolder(m_cfg.LibraryXmlfile, m_cfg.LibraryName);
            Halcyon.Data.TestGridData.Run(m_userDataBaseService, m_cfg.DatabaseConnect, storage, library, firstName, lastName, friendFirstName, friendLastName,
                Halcyon.Data.TestGridData.TestUserId, Halcyon.Data.TestGridData.TestFriendId);
        }

        /// <summary>
        /// Execute switch for some of the reset commands
        /// </summary>
        /// <param name="args"></param>
        protected void Reset(string[] args)
        {
            if (args.Length == 0)
                return;

            switch (args[0])
            {
                case "user":

                    switch (args[1])
                    {
                        case "password":
                            ResetUserPassword(args);
                            break;
                    }

                    break;
            }
        }

        /// <summary>The line `show password-stats` prints: the state of the migration to Argon2id (ADR 0021).</summary>
        public static string DescribePasswordStats(UserProfileManager users)
        {
            Halcyon.Security.PasswordStats stats = users.GetPasswordStats();
            return stats == null ? "The password statistics could not be read from the user database." : stats.ToString() + ".";
        }

        /// <summary>
        /// Create a new user
        /// </summary>
        /// <param name="cmdparams">string array with parameters: firstname, lastname, password, locationX, locationY, email, and optionally the UUID the account is to have</param>
        /// <param name="existingIsFine">An account of that name is logged at information level, not as an error</param>
        protected void CreateUser(string[] cmdparams, bool existingIsFine = false)
        {
            string firstName;
            string lastName;
            string password;
            string email;
            uint regX = 1000;
            uint regY = 1000;

            if (cmdparams.Length < 2)
                firstName = MainConsole.Instance.CmdPrompt("First name", "Default");
            else firstName = cmdparams[1];

            // A first name alone is a single-name account: the last name is the placeholder Resident, which the viewers hide (brief 62). Asked for the last name, leaving it empty
            // (the default) is that account.
            if (cmdparams.Length < 3)
                lastName = MainConsole.Instance.CmdPrompt("Last name (empty: a single-name account, last name " + AccountRules.SingleNameLastName + ")", AccountRules.SingleNameLastName);
            else lastName = cmdparams[2];

            lastName = AccountRules.StoredLastName(lastName);
            if (AccountRules.IsResidentLookalike(lastName))
            {
                m_log.ErrorFormat("[USERS]: The last name {0} is the single-name placeholder in other letters; the account was not created", lastName);
                return;
            }

            if (cmdparams.Length < 4)
                password = MainConsole.Instance.PasswdPrompt("Password");
            else password = cmdparams[3];

            if (cmdparams.Length < 5)
                regX = Convert.ToUInt32(MainConsole.Instance.CmdPrompt("Start Region X", regX.ToString()));
            else regX = Convert.ToUInt32(cmdparams[4]);

            if (cmdparams.Length < 6)
                regY = Convert.ToUInt32(MainConsole.Instance.CmdPrompt("Start Region Y", regY.ToString()));
            else regY = Convert.ToUInt32(cmdparams[5]);

            if (cmdparams.Length < 7)
                email = MainConsole.Instance.CmdPrompt("Email", String.Empty);
            else email = cmdparams[6];

            UUID setUuid = UUID.Zero;
            if (cmdparams.Length >= 8 && !UUID.TryParse(cmdparams[7], out setUuid))
            {
                m_log.ErrorFormat("[USERS]: '{0}' is not a UUID; the account was not created", cmdparams[7]);
                return;
            }

            UserProfileData existing = m_userDataBaseService.LookUpUserProfile(firstName, lastName, false, out bool existingAnswered);
            if (existing == null && !existingAnswered)
            {
                // A name that could not be looked up is not a free one.
                m_log.Error("[USERS]: The database did not say whether that name is taken; nothing was created. Try again.");
                return;
            }

            if (null == existing)
            {
                // A new account is held to the account name rule (handoff brief 62, part B): NFC, Unicode letters, marks and digits, no whitespace, no dot in a first name. A name that already exists is left alone
                // (the branches below), as is any account that was made before the rule. The one function that makes an account (ADR 0051 decision 3.1) does the checking and the making, as for the admin API and sign-up;
                // the local console is the operator's own terminal, so it takes the password, the email and the region as given, as it always has, and a name that matches a reserved pattern may be made here (the override
                // the admin API gives to names:override). A look-alike of an account's name may not.
                AccountCreationResult made = AccountCreation.Create(m_userDataBaseService, new AccountCreationRequest
                {
                    FirstName = firstName,
                    LastName = lastName,
                    Password = password,
                    Email = email,
                    RegionX = regX,
                    RegionY = regY,
                    Id = setUuid,
                    AllowReservedName = true,
                    Lenient = true,
                });

                switch (made.Outcome)
                {
                    case AccountCreationOutcome.BadFirstName:
                    case AccountCreationOutcome.BadLastName:
                        m_log.Error("[USERS]: The first and last name must each be 1 to " + AccountRules.MaxNameLength + " letters, marks and digits of any script, the first with no dot and neither with a space; the account was not created");
                        break;
                    case AccountCreationOutcome.NameUnavailable:
                        m_log.Error("[USERS]: That name looks like another account's name; the account was not created");
                        break;
                    case AccountCreationOutcome.NameInUse:
                        m_log.Error("[USERS]: A user with that name already exists; the account was not created");
                        break;
                }
            }
            else if (existingIsFine)
            {
                m_log.InfoFormat("[USERS]: The user {0} {1} already exists; left as it is", firstName, lastName);
            }
            else
            {
                m_log.ErrorFormat("[USERS]: A user with the name {0} {1} already exists!", firstName, lastName);
            }
        }

        /// <summary>
        /// Reset a user password.
        /// </summary>
        /// <param name="cmdparams"></param>
        private void ResetUserPassword(string[] cmdparams)
        {
            string firstName;
            string lastName;
            string newPassword;

            if (cmdparams.Length < 3)
                firstName = MainConsole.Instance.CmdPrompt("First name");
            else firstName = cmdparams[2];

            if (cmdparams.Length < 4)
                lastName = MainConsole.Instance.CmdPrompt("Last name");
            else lastName = cmdparams[3];

            if (cmdparams.Length < 5)
                newPassword = MainConsole.Instance.PasswdPrompt("New password");
            else newPassword = cmdparams[4];

            m_userDataBaseService.ResetUserPassword(firstName, lastName, newPassword);
        }

        /*
        private void HandleTestCommand(string module, string[] cmd)
        {
            m_log.Info("test command received");
        }
        */

        /// <summary>
        /// <c>login level</c>, <c>login reset</c> and <c>login text</c>: one of the writers of the grid's login settings, which are rows in MySQL that every copy of the user server
        /// reads (handoff brief 35 stage 4), so what is typed on one copy's console is what every copy obeys within the cache life.
        /// </summary>
        private void HandleLoginCommand(string module, string[] cmd)
        {
            string subcommand = cmd[1];
            string failure = null;

            switch (subcommand)
            {
                case "level":
                    // Set the minimal level to allow login
                    // Useful to allow grid update without worrying about users.
                    // or fixing critical issues
                    //
                    if (cmd.Length > 2)
                    {
                        if (!int.TryParse(cmd[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int level))
                        {
                            m_console.Notice("A login level is a whole number from 0: login level <level>");
                            return;
                        }
                        failure = m_loginService.UpdateLoginSettings(level, null);
                        if (failure == null)
                            m_console.Notice("Login level set to " + level + ". Every copy of the user server obeys it within " + m_loginService.Settings.CacheFor.TotalSeconds + " seconds.");
                    }
                    break;
                case "reset":
                    failure = m_loginService.UpdateLoginSettings(0, null);
                    if (failure == null)
                        m_console.Notice("Login level set to 0: every account may log in.");
                    break;
                case "text":
                    if (cmd.Length > 2)
                    {
                        // The whole text, not its first word: the console splits a line at every space.
                        failure = m_loginService.UpdateLoginSettings(null, string.Join(" ", cmd, 2, cmd.Length - 2));
                        if (failure == null)
                            m_console.Notice("Login message set.");
                    }
                    break;
            }

            if (failure != null)
                m_console.Notice(failure);
        }

        private void HandleDefault(string module, string[] cmd)
        {
            List<string> args = new List<string>(cmd);
            args.RemoveAt(0);
            string[] cmdparams = args.ToArray();

            if (cmdparams.Length > 0)
            {
                if (cmdparams[0].ToLowerInvariant() == "regions")
                {
                    UserLoginService loginService;
                    if (m_core.TryGet<UserLoginService>(out loginService))
                    {
                        string filename = cmdparams.Length > 1 ? cmdparams[1] : String.Empty;
                        m_loginService = loginService;
                        string refused = m_loginService.SetDefaultLocationsFromFile(true, filename);
                        if (refused != null)
                            m_console.Notice(refused);
                    }
                }
                if (cmdparams[0].ToLowerInvariant() == "logins")
                {
                    UserLoginService loginService;
                    if (m_core.TryGet<UserLoginService>(out loginService))
                    {
                        string filename = cmdparams.Length > 1 ? cmdparams[1] : String.Empty;
                        m_loginService = loginService;
                        string refused = m_loginService.SetDefaultLocationsFromFile(false, filename);
                        if (refused != null)
                            m_console.Notice(refused);
                    }
                }
            }
        }

        public void RunCommand(string module, string[] cmd)
        {
            List<string> args = new List<string>(cmd);
            string command = cmd[0];

            args.RemoveAt(0);

            string[] cmdparams = args.ToArray();

            switch (command)
            {
                case "create":
                    do_create(cmdparams);
                    break;

                case "ensure":
                    do_ensure(cmdparams);
                    break;

                case "reset":
                    Reset(cmdparams);
                    break;

                case "show":
                    if (cmdparams.Length >= 1 && cmdparams[0] == "password-stats")
                        m_console.Notice(DescribePasswordStats(m_userDataBaseService));
                    break;

                case "logoff-user":
                    if (cmdparams.Length >= 3)
                    {
                        string firstname = cmdparams[0];
                        string lastname = cmdparams[1];
                        string message = String.Empty;

                        for (int i = 2; i < cmdparams.Length; i++)
                            message += " " + cmdparams[i];

                        UserProfileData theUser = null;
                        try
                        {
                            theUser = m_loginService.GetTheUser(firstname, lastname);
                        }
                        catch (Exception)
                        {
                            m_log.Error("[LOGOFF]: Error getting user data from the database.");
                            break;   // not "the user doesn't exist"
                        }

                        // The method the admin API's POST /v1/users/{id}/logoff calls too.
                        switch (m_loginService.LogOffAccount(theUser, message))
                        {
                            case Halcyon.AdminApi.Grid.LogoffResult.UserNotFound:
                                m_log.Info("[LOGOFF]: User doesn't exist in the database");
                                break;
                            case Halcyon.AdminApi.Grid.LogoffResult.NoAgentRecord:
                                m_log.Error("[LOGOFF]: Unable to logoff-user.  User doesn't have an agent record so I can't find the simulator to notify");
                                break;
                            default:
                                m_log.Info("[LOGOFF]: Logging off requested user!");
                                break;
                        }
                    }
                    else
                    {
                        m_log.Error(
                            "[LOGOFF]: Invalid amount of parameters.  logoff-user takes at least three.  Firstname, Lastname, and message");
                    }

                    break;
            }
        }
    }
        #endregion
}
