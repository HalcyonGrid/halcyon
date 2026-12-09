using System;
using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.Framework.Communications.Services;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>[Terms]</c> as the user server reads it (ADR 0051 decisions 2 and 8, brief 123 item C2): where the terms are asked (<c>require</c>, any of <c>signup</c> and <c>login</c>; empty is off, which is the default), the
    /// version in force while there is no <c>terms_version</c> row of <c>gridsettings</c> (<c>version</c>), and the grid's own text for a <c>tos</c> answer (<c>login_message</c>). An unknown word or a version outside the rule
    /// stops the start and names the key, never what was typed. That <c>require</c> needs a version is checked where the version is known (<see cref="AccountTerms"/>), because the row may supply it.
    /// </summary>
    public sealed class TermsSettings
    {
        public const string SectionName = "Terms";

        /// <summary>The most characters of <c>login_message</c>.</summary>
        public const int MaximumLoginMessage = 2000;

        /// <summary>Where the terms are asked, normalised (<see cref="TermsRules.NormaliseRequire"/>): empty means they are not.</summary>
        public IReadOnlyList<string> Require { get; private set; } = Array.Empty<string>();

        /// <summary>The configured version, or null.</summary>
        public string Version { get; private set; }

        /// <summary>The operator's own message for a <c>tos</c> answer, or null for the terms page's address.</summary>
        public string LoginMessage { get; private set; }

        /// <exception cref="InvalidOperationException">A word or a value is not acceptable; the message names the key and quotes nothing.</exception>
        public static TermsSettings From(IConfigSource source)
        {
            IConfig config = source?.Configs[SectionName];

            // A TOML array arrives as its elements joined with commas; a string may be written the same way (the environment's spelling).
            string text = config?.Get("require") ?? String.Empty;
            string[] words = text.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string problem = TermsRules.RequireProblem(words);
            if (problem != null)
                throw new InvalidOperationException("[Terms] require: " + problem + ". Fix it or remove it; the terms are not asked while it is empty.");

            string version = config?.Get("version");
            if (!String.IsNullOrWhiteSpace(version) && TermsRules.VersionProblem(version.Trim()) is string versionProblem)
                throw new InvalidOperationException("[Terms] version: " + versionProblem + ".");

            string message = config?.Get("login_message");
            if (!String.IsNullOrEmpty(message))
            {
                if (message.Length > MaximumLoginMessage)
                    throw new InvalidOperationException("[Terms] login_message is longer than " + MaximumLoginMessage + " characters.");
                foreach (char c in message)
                {
                    if (Char.IsControl(c) && c != '\n' && c != '\t')
                        throw new InvalidOperationException("[Terms] login_message has a control character.");
                }
            }

            return new TermsSettings
            {
                Require = TermsRules.NormaliseRequire(words),
                Version = String.IsNullOrWhiteSpace(version) ? null : version.Trim(),
                LoginMessage = String.IsNullOrEmpty(message) ? null : message,
            };
        }
    }
}
