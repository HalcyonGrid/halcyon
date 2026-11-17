/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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
using System.Linq;
using Halcyon.AdminApi.Tokens;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>One row of the login scope table: who it applies to, and what they get.</summary>
    public sealed record ScopeRule(string Who, IReadOnlyList<string> Grants);

    /// <summary>
    /// The scopes of ADR 0019 point 7, and what a password login is given (<see cref="LoginTable"/>, also in
    /// <c>docs/admin-api.md</c>). A route names the one scope it needs (<see cref="AccessRules"/>); nothing is allowed by default.
    /// </summary>
    public static class Scopes
    {
        public const string ConsoleExecute = "console:execute";
        public const string ConsoleRead = "console:read";
        public const string RegionsRead = "regions:read";
        public const string RegionsWrite = "regions:write";
        public const string UsersRead = "users:read";
        public const string UsersWrite = "users:write";
        public const string TokensAdmin = "tokens:admin";

        /// <summary>What a region process uses to read its own definition (ADR 0020). Never from a login and never in a service token made here.</summary>
        public const string RegionSelf = "region:self";

        public static readonly IReadOnlyList<string> All = new[]
        {
            ConsoleExecute, ConsoleRead, RegionsRead, RegionsWrite, UsersRead, UsersWrite, TokensAdmin, RegionSelf,
        };

        /// <summary>The god level from which a login gets every administrative scope.</summary>
        public const int AdministratorGodLevel = 250;

        /// <summary>Everything an administrator may do.</summary>
        public static readonly IReadOnlyList<string> Administrator = new[]
        {
            ConsoleExecute, ConsoleRead, RegionsRead, RegionsWrite, UsersRead, UsersWrite, TokensAdmin,
        };

        /// <summary>
        /// Looking, not changing: what a login below <see cref="AdministratorGodLevel"/> gets when an operator lets it in. Not
        /// <see cref="ConsoleRead"/>: the console shows what an operator at the terminal sees, which is for administrators
        /// whatever <c>admin_min_god_level</c> says (review of brief 10 stage 4, F1).
        /// </summary>
        public static readonly IReadOnlyList<string> Observer = new[] { RegionsRead, UsersRead };

        /// <summary>The scopes a service token may be given (by someone who holds each of them).</summary>
        public static readonly IReadOnlyList<string> Grantable = Administrator;

        /// <summary>
        /// What a password login (<c>POST /v1/auth/login</c>) is given, read top to bottom; the first row that applies wins. The
        /// account must have at least <c>[AdminApi] admin_min_god_level</c> (default 250) to log in at all.
        /// </summary>
        public static readonly IReadOnlyList<ScopeRule> LoginTable = new[]
        {
            new ScopeRule("god level below admin_min_god_level", Array.Empty<string>()),
            new ScopeRule("god level " + AdministratorGodLevel + " or more", Administrator),
            new ScopeRule("god level from admin_min_god_level to " + (AdministratorGodLevel - 1) + " (only when the minimum is set below " + AdministratorGodLevel + ")", Observer),
        };

        /// <summary>
        /// The scopes a login with this god level is given (<see cref="LoginTable"/>). Estate roles add none: being an estate owner
        /// or manager is a right over that estate, not over the grid, so the roles travel in the token
        /// (<see cref="PrincipalDocument.EstateRoles"/>) for a route that acts on one estate to check, and give no global scope.
        /// </summary>
        public static IReadOnlyList<string> ForLogin(int godLevel, int minGodLevel, IReadOnlyCollection<EstateRole> estateRoles)
        {
            if (godLevel < minGodLevel)
                return LoginTable[0].Grants;
            if (godLevel >= AdministratorGodLevel)
                return LoginTable[1].Grants;
            return LoginTable[2].Grants;
        }

        public static bool IsKnown(string scope)
        {
            return All.Contains(scope, StringComparer.Ordinal);
        }
    }
}
