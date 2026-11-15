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
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The capability names the seed capability returns, compared with the committed list (capability-names.txt).
    /// A viewer asks for the names it knows and gets a URL for each the region has registered, so the set is part of
    /// what Halcyon tells viewers it can do (docs/viewer-support.md). Adding or removing a name is deliberate: this
    /// test fails, and the change is made by running it with HALCYON_UPDATE_CAPABILITIES=1, which rewrites the file,
    /// and committing the file with the change and the matching row of docs/viewer-support.md.
    ///
    /// The list is for the test world's configuration (Aperture on, mesh enabled, the sample's modules). A name that a
    /// configuration switch adds, such as GetTexture and GetMesh with Aperture, is in it for that reason.
    /// </summary>
    [TestFixture]
    public class CapabilityCanaryTests
    {
        private const string FileName = "capability-names.txt";

        /// <summary>Names that neither Firestorm's OpenSim build nor Linden Lab's viewer has requested for years (checked in their
        /// llviewerregion.cpp, handoff brief 14 item 4). Removed in brief 14; they stay out.</summary>
        private static readonly string[] RetiredNames =
        {
            "WebFetchInventoryDescendents", "FetchInventory", "FetchInventoryDescendents", "FetchLib", "FetchLibDescendents",
            "UpdateScriptAgentInventory", "UpdateScriptTaskInventory", "ObjectAdd", "NewFileAgentInventoryVariablePrice",
        };

        [Test]
        public async Task NoRetiredCapabilityNameIsOffered()
        {
            ViewerAccount account = await ViewerWorld.Current.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(ViewerWorld.Current, account))
            {
                IDictionary<string, Uri> offered = await viewer.Capabilities(RetiredNames);
                Assert.That(offered.Keys.Intersect(RetiredNames), Is.Empty);
            }
        }

        [Test]
        public async Task TheSeedCapabilityOffersExactlyTheCommittedNames()
        {
            ViewerAccount account = await ViewerWorld.Current.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(ViewerWorld.Current, account))
            {
                string[] offered = (await viewer.Capabilities()).Keys.OrderBy(n => n, StringComparer.Ordinal).ToArray();

                string update = Environment.GetEnvironmentVariable("HALCYON_UPDATE_CAPABILITIES");
                if (update == "1")
                {
                    string source = Path.Combine(HalcyonDatabase.RepositoryRoot, "tests", "Halcyon.ViewerTests", FileName);
                    File.WriteAllText(source, string.Join("\n", offered) + "\n");
                    Assert.Inconclusive("Rewrote " + source + " with " + offered.Length + " names; commit it.");
                }

                string[] committed = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, FileName))
                    .Where(line => line.Trim().Length > 0 && !line.StartsWith("#"))
                    .OrderBy(n => n, StringComparer.Ordinal).ToArray();

                string[] added = offered.Except(committed).ToArray();
                string[] removed = committed.Except(offered).ToArray();
                Assert.That(added.Concat(removed), Is.Empty,
                    "The capabilities the region offers changed.\nAdded: " + string.Join(", ", added) + "\nRemoved: " + string.Join(", ", removed) +
                    "\nIf that is deliberate, run with HALCYON_UPDATE_CAPABILITIES=1 to rewrite tests/Halcyon.ViewerTests/" + FileName +
                    ", update docs/viewer-support.md, and commit both.");
            }
        }
    }
}
