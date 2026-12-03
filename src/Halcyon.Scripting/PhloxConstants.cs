/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Halcyon.Scripting
{
    internal class PhloxConstants
    {
        /// <summary>
        /// The directory the compiled scripts are cached in (<see cref="CompileCacheDirFor"/> makes a directory per compiler-output version under it). Under the working directory, or under
        /// HALCYON_DATA_DIR (the writable volume of a container) when that is set. Operators must not clear it before an upgrade: the compiled programs in it are what the saved states of scripts run on.
        /// </summary>
        public static readonly string COMPILE_CACHE_ROOT = System.IO.Path.Combine(Halcyon.Framework.Util.dataDir(), "ScriptEngines", "Phlox", "cache");

        /// <summary>
        /// Where compiled scripts of the current compiler are stored locally (<c>v&lt;N&gt;</c> under <see cref="COMPILE_CACHE_ROOT"/>, N being <see cref="CompilerOutputVersion"/>). The programs of an
        /// older compiler stay in their own directories, where the scripts saved on them find them (<see cref="CompileCacheDirFor"/>, <see cref="LegacyCompileCacheDirFor"/>).
        /// </summary>
        public static readonly string COMPILE_CACHE_DIR = CompileCacheDirFor(COMPILE_CACHE_ROOT, CompilerOutputVersion);

        /// <summary>
        /// The version of what the Phlox compiler emits (ADR 0047 point 3). Bump it by one in the same commit as any change that makes the compiler produce different output for the same script
        /// (the code, the constant pool, the event table, the global count), and update the golden hash in <c>PhloxCompilerOutputGoldenTests</c>: that test fails when the output changed and this was not
        /// bumped. The version is part of the compile cache's key (<see cref="CompileCacheDirFor"/>) and of every saved script state: the version of the program the script runs, not of the compiler
        /// that is current (<see cref="CompilerOutputVersionOf"/>). A bump does not drop saved states: a state saved on version N goes on running on the compiled program of version N while that program
        /// is in the cache (ADR 0047, amendment 2026-11-24). That is why the VM must execute every version from <see cref="OldestSupportedCompilerOutputVersion"/> to this one (the instruction set only
        /// grows), and why a compiler change whose output the VM cannot run the way it ran the old one is a major-version event that raises <see cref="OldestSupportedCompilerOutputVersion"/>.
        /// A state with no version (0) was saved by a build before the stamp and counts as version 1.
        /// </summary>
        public const int CompilerOutputVersion = 2;

        /// <summary>
        /// The oldest compiler-output version this build still runs: the VM executes the compiled programs of every version from this one to <see cref="CompilerOutputVersion"/>
        /// (<c>CompiledV1Programs</c> in the Phlox tests holds it to that). Version 1 is what a 0.9.x install holds. Raised only in a major version, by a change the VM cannot run for old programs;
        /// a saved state older than this is dropped and its script starts as a new one.
        /// </summary>
        public const int OldestSupportedCompilerOutputVersion = 1;

        /// <summary>The version of the compiled program a script runs. A program the script loader did not load (a test's, which never says) is the current compiler's.</summary>
        internal static int CompilerOutputVersionOf(Halcyon.Phlox.VM.CompiledScript script)
        {
            return script == null || script.CompilerOutputVersion == 0 ? CompilerOutputVersion : script.CompilerOutputVersion;
        }

        /// <summary>The compile cache directory for compiler-output version <paramref name="version"/>: under <paramref name="cacheRoot"/>, in a directory of its own, so that an entry made by another compiler is never found as the program of a script of this one.</summary>
        internal static string CompileCacheDirFor(string cacheRoot, int version)
        {
            return System.IO.Path.Combine(cacheRoot, "v" + version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// The cache directory of a build from before the cache was keyed by version: the cache root itself, the programs in <c>&lt;prefix&gt;/&lt;asset&gt;.plx</c> directly under it. What is in it was
        /// compiled by the compiler that became version 1 and is the same file format as a version-1 directory (the compiler, the byte compiler and the serialisation did not change between).
        /// </summary>
        internal static string LegacyCompileCacheDirFor(string cacheRoot)
        {
            return cacheRoot;
        }

        /// <summary>
        /// Where the states for each script in each item are stored. This is stored under the itemid /states/{itemid}.state
        /// </summary>
        public static readonly string STATE_SAVE_DIR = System.IO.Path.Combine(Halcyon.Framework.Util.dataDir(), "ScriptEngines", "Phlox", "states");

        /// <summary>
        /// How many characters of an item or asset id are used to create subfolders for cached scripts
        /// </summary>
        public const int CACHE_PREFIX_LEN = 3;

        /// <summary>
        /// The file extension for a compiled script
        /// </summary>
        public const string COMPILED_SCRIPT_EXTENSION = ".plx";

        /// <summary>
        /// The file extension for saved state data
        /// </summary>
        public const string STATE_DATA_EXTENSION = ".state";
    }
}
