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
        /// Where compiled scripts are stored locally, in a directory per compiler-output version (<see cref="CompilerOutputVersion"/>): a script compiled by an earlier compiler is not found and is
        /// compiled again. Under the working directory, or under HALCYON_DATA_DIR (the writable volume of a container) when that is set.
        /// </summary>
        public static readonly string COMPILE_CACHE_DIR = CompileCacheDirFor(System.IO.Path.Combine(Halcyon.Framework.Util.dataDir(), "ScriptEngines/Phlox/cache"), CompilerOutputVersion);

        /// <summary>
        /// The version of what the Phlox compiler emits (ADR 0047 point 3). Bump it by one in the same commit as any change that makes the compiler produce different output for the same script
        /// (the code, the constant pool, the event table, the global count), and update the golden hash in <c>PhloxCompilerStampTests</c>: that test fails when the output changed and this was not
        /// bumped. The version is part of the compile cache's key (<see cref="CompileCacheDirFor"/>) and of every saved script state, and a state of another version is not used: the script
        /// starts as a new one. A state with no version (0) was saved by a build before the stamp and counts as version 1.
        /// </summary>
        public const int CompilerOutputVersion = 1;

        /// <summary>The compile cache directory for compiler-output version <paramref name="version"/>: under <paramref name="cacheRoot"/>, in a directory of its own, so that an entry made by another compiler is never found.</summary>
        internal static string CompileCacheDirFor(string cacheRoot, int version)
        {
            return System.IO.Path.Combine(cacheRoot, "v" + version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Where the states for each script in each item are stored. This is stored under the itemid /states/{itemid}.state
        /// </summary>
        public static readonly string STATE_SAVE_DIR = System.IO.Path.Combine(Halcyon.Framework.Util.dataDir(), "ScriptEngines/Phlox/states");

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
