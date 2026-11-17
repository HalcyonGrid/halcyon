/*
 * Copyright (c) InWorldz Halcyon Developers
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
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using OpenSim;
using OpenSim.Region.Framework.Interfaces;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// Nothing is discovered at run time: a region module runs only if <see cref="RegionModuleCatalog"/> lists it
    /// (AGENTS.md, rule 1). Without this test a new module that nobody adds to the catalog is silently never loaded,
    /// which is how ObjectCacheModule and a second copy of XmlRpcGroupsMessaging sat in the tree unused.
    /// </summary>
    [TestFixture]
    public class RegionModuleCatalogTests
    {
        /// <summary>
        /// Public classes that implement a region module interface and are deliberately not in the catalog.
        /// Every entry says why. Prefer deleting a module nobody loads to excluding it here.
        /// </summary>
        private static readonly Dictionary<Type, string> NotInTheCatalogOnPurpose = new Dictionary<Type, string>
        {
        };

        private static readonly Type[] ModuleInterfaces =
        {
            typeof(IRegionModule), typeof(ISharedRegionModule), typeof(INonSharedRegionModule),
        };

        private static IEnumerable<Assembly> AssembliesWithModules()
        {
            yield return typeof(OpenSim.Region.Framework.Scenes.Scene).Assembly;   // Halcyon.Region
            yield return typeof(InWorldz.Phlox.Engine.EngineInterface).Assembly;   // Halcyon.Scripting
        }

        private static IEnumerable<Type> CatalogedTypes()
        {
            return RegionModuleCatalog.RegionModules.Select(entry => entry.Type)
                .Concat(RegionModuleCatalog.LegacyRegionModules);
        }

        private static IEnumerable<Type> ModulesInTheAssemblies()
        {
            foreach (Assembly assembly in AssembliesWithModules())
            {
                foreach (Type type in assembly.GetTypes())
                {
                    if ((type.IsPublic || type.IsNestedPublic) && type.IsClass && !type.IsAbstract
                        && ModuleInterfaces.Any(i => i.IsAssignableFrom(type)))
                        yield return type;
                }
            }
        }

        [Test]
        public void EveryRegionModuleIsInTheCatalogOrExcludedWithAReason()
        {
            HashSet<Type> cataloged = new HashSet<Type>(CatalogedTypes());

            string[] missing = ModulesInTheAssemblies()
                .Where(type => !cataloged.Contains(type) && !NotInTheCatalogOnPurpose.ContainsKey(type))
                .Select(type => type.FullName)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            Assert.That(missing, Is.Empty,
                "These classes are region modules that no simulator will load. Add each to RegionModuleCatalog "
                + "(InWorldz/Halcyon/Startup/RegionModuleCatalog.cs), delete it, or list it in NotInTheCatalogOnPurpose with the reason.");
        }

        /// <summary>
        /// The stub groups module, which offered one fake group ("Halcyon Testing") when asked for by name, was deleted when groups
        /// became on by default (brief 38): nothing may bring a second groups implementation back through the catalog by accident.
        /// </summary>
        [Test]
        public void TheStubGroupsModuleIsGone()
        {
            string[] stubs = CatalogedTypes().Concat(ModulesInTheAssemblies())
                .Where(type => type.FullName == "OpenSim.Region.CoreModules.Avatar.Groups.GroupsModule")
                .Select(type => type.FullName)
                .Distinct()
                .ToArray();

            Assert.That(stubs, Is.Empty, "The stub groups module is back; FlexiGroupsModule is the only groups module.");
        }

        /// <summary>
        /// An id is the key an operator writes (<c>[Modules] Setup_&lt;Id&gt;</c>). The four that carried the old product's name were renamed
        /// (ADR 0039) and the old keys warn through <c>ObsoleteSettings</c>: none may come back, and the new ones are the live keys.
        /// (Ids that are full type names follow the namespace rename of stage C.)
        /// </summary>
        [Test]
        public void NoIdCarriesTheOldProductName()
        {
            string[] ids = RegionModuleCatalog.RegionModules.Select(entry => entry.Id).ToArray();

            Assert.That(ids.Where(id => id.StartsWith("InWorldz", StringComparison.OrdinalIgnoreCase)), Is.Empty);
            Assert.That(ids, Does.Contain("PhloxEngine").And.Contain("Thoosa").And.Contain("VivoxVoice").And.Contain("ChatLogModule"));
        }

        [Test]
        public void EveryCatalogEntryIsARegionModule()
        {
            string[] wrong = CatalogedTypes()
                .Where(type => !ModuleInterfaces.Any(i => i.IsAssignableFrom(type)) || type.IsAbstract)
                .Select(type => type.FullName)
                .ToArray();

            Assert.That(wrong, Is.Empty, "A catalog entry that is not a concrete region module can never be loaded.");
        }

        [Test]
        public void NothingIsInTheCatalogTwice()
        {
            string[] duplicates = CatalogedTypes()
                .GroupBy(type => type)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key.FullName)
                .ToArray();

            Assert.That(duplicates, Is.Empty);
        }

        [Test]
        public void ExcludedModulesAreStillRegionModulesNotInTheCatalog()
        {
            // An exclusion that outlives its class, or that has since been cataloged, is clutter that hides the next real gap.
            HashSet<Type> cataloged = new HashSet<Type>(CatalogedTypes());
            HashSet<Type> found = new HashSet<Type>(ModulesInTheAssemblies());

            foreach (KeyValuePair<Type, string> exclusion in NotInTheCatalogOnPurpose)
            {
                Assert.That(found, Does.Contain(exclusion.Key), exclusion.Key.FullName + " is no longer a public region module; remove the exclusion");
                Assert.That(cataloged, Does.Not.Contain(exclusion.Key), exclusion.Key.FullName + " is in the catalog now; remove the exclusion");
                Assert.That(exclusion.Value, Is.Not.Empty);
            }
        }
    }
}
