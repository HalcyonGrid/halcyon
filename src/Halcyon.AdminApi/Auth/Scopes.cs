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
using Halcyon.Security;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// The scopes of ADR 0019 point 7 and ADR 0036, as the routes name them, and the built-in role templates (<see cref="BuiltInTemplates"/>,
    /// also in <c>docs/admin-api.md</c>). The values are <see cref="AdminScopes"/>', in the framework, because <c>hc-database</c> applies a
    /// template without this assembly. A route names the one scope it needs (<see cref="AccessRules"/>); nothing is allowed by default.
    /// An account holds the scopes it was granted and a login gets exactly those: god level plays no part.
    /// </summary>
    public static class Scopes
    {
        /// <summary>Logging in with a password. Checked at login, never in a token (so <c>whoami</c> does not list it and no service token can hold it).</summary>
        public const string AuthLogin = AdminScopes.AuthLogin;

        public const string RegionsRead = AdminScopes.RegionsRead;
        public const string RegionsWrite = AdminScopes.RegionsWrite;
        public const string UsersRead = AdminScopes.UsersRead;
        public const string UsersWrite = AdminScopes.UsersWrite;
        public const string TokensAdmin = AdminScopes.TokensAdmin;
        public const string AccessRead = AdminScopes.AccessRead;
        public const string AccessWrite = AdminScopes.AccessWrite;
        public const string ImRead = AdminScopes.ImRead;
        public const string ImWrite = AdminScopes.ImWrite;
        public const string AnnounceWrite = AdminScopes.AnnounceWrite;
        public const string ProcessControl = AdminScopes.ProcessControl;
        public const string DiagnosticsRead = AdminScopes.DiagnosticsRead;
        public const string DiagnosticsWrite = AdminScopes.DiagnosticsWrite;
        public const string JobsRead = AdminScopes.JobsRead;
        public const string RegionsControl = AdminScopes.RegionsControl;
        public const string SessionsWrite = AdminScopes.SessionsWrite;
        public const string ModerationWrite = AdminScopes.ModerationWrite;
        public const string GridWrite = AdminScopes.GridWrite;
        public const string ContentRead = AdminScopes.ContentRead;
        public const string ContentWrite = AdminScopes.ContentWrite;
        public const string EstatesRead = AdminScopes.EstatesRead;
        public const string EstatesWrite = AdminScopes.EstatesWrite;
        public const string NamesRead = AdminScopes.NamesRead;
        public const string NamesWrite = AdminScopes.NamesWrite;
        public const string NamesOverride = AdminScopes.NamesOverride;
        public const string SignUpRead = AdminScopes.SignUpRead;
        public const string SignUpWrite = AdminScopes.SignUpWrite;
        public const string UsersAuthenticate = AdminScopes.UsersAuthenticate;
        public const string GridRead = AdminScopes.GridRead;

        /// <summary>What a region process uses to read its own definition (ADR 0020). Never from a login and never in a service token made here.</summary>
        public const string RegionSelf = AdminScopes.RegionSelf;

        public static readonly IReadOnlyList<string> All = AdminScopes.All;

        /// <summary>The scopes a service token may be given (by someone who holds each of them).</summary>
        public static readonly IReadOnlyList<string> Grantable = AdminScopes.Grantable;

        /// <summary>The scopes an account may hold: <see cref="Grantable"/> and <see cref="AuthLogin"/>.</summary>
        public static readonly IReadOnlyList<string> AccountGrantable = AdminScopes.AccountGrantable;

        /// <summary>The scopes granted one by one: in no template, and <c>last_holder</c> does not guard them (ADR 0052 point 3).</summary>
        public static readonly IReadOnlyList<string> GrantedOneByOne = AdminScopes.GrantedOneByOne;

        /// <summary><c>administrator</c>: every scope an account may hold, as defined when it is applied, less the scopes granted one by one.</summary>
        public static readonly IReadOnlyList<string> Administrator = AdminScopes.Administrator;

        /// <summary><c>observer</c>: logging in and looking, changing nothing.</summary>
        public static readonly IReadOnlyList<string> Observer = AdminScopes.Observer;

        /// <summary>The built-in role templates, in code (they cannot be edited or deleted): the table in <c>docs/admin-api.md</c> says the same.</summary>
        public static readonly IReadOnlyList<RoleTemplate> BuiltInTemplates = AdminScopes.BuiltInTemplates;

        public static bool IsKnown(string scope)
        {
            return AdminScopes.IsKnown(scope);
        }
    }
}
