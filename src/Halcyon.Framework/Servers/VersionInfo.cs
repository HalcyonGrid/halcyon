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

// The version comes from Directory.Build.props: VersionPrefix is Major.Minor.Patch, the whole version, with no revision.

namespace Halcyon
{
    using System;

    public class VersionInfo
    {
        /// <summary>
        /// This is name of the software product (separate from the grid it is running on).
        /// This should not be changed.
        /// </summary>
        public readonly static string SoftwareName = "Halcyon";
        public readonly static string SoftwareChannel = SoftwareName + " Server";

        public readonly static string DefaultGrid = "Halcyon"; // for items not overridden in [GridInfo]

        /// <summary>The login message of a grid that set none: one text for every login path (the response, the service and the user server's file).</summary>
        public const string DefaultWelcomeMessage = "Welcome to Halcyon";

        private static string _version = null;  // Set by VersionPrefix in Directory.Build.props.

        private static void _Initialize()
        {
            if (_version == null)
            {
                Version ver = typeof(VersionInfo).Assembly.GetName().Version;
                _version = String.Format("{0}.{1}.{2}", ver.Major, ver.Minor, ver.Build);
            }
        }

        /// <value>
        /// This is the external interface version.  It is separate from the externally-visible version info, except in one way:
        /// it is the major version of the product (10 for Halcyon 10.x), and it changes with the major version and with nothing else.
        ///
        /// A major version is the one where an operator has to act and where processes of two versions cannot run in one grid
        /// (docs/upgrading.md, "What a version number promises"), so the grid service refuses a region of another major version
        /// with the "interface version" message (GridXmlRpcModule, an exact comparison) before it looks at anything else the region sent.
        /// Within a major version messages between processes change only by addition, so no change inside one raises this number.
        ///
        /// It was 4 from 2015 to the end of the 0.9 line, which is why a region of that line is refused by a grid server of this one.
        /// </value>
        public readonly static int MajorInterfaceVersion = 10;

        /// <summary>The version of this build as the build wrote it: the version, then a prerelease for a build that is not a release ("-dev", "-rc.1"), then the commit (when it was built from a git checkout).</summary>
        public static string BuildVersion
        {
            get
            {
                var attribute = (System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                    typeof(VersionInfo).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
                return String.IsNullOrEmpty(attribute?.InformationalVersion) ? Version : attribute.InformationalVersion;
            }
        }

        /// <summary>
        /// This is the short version, such as "Halcyon 1.2.3".
        /// </summary>
        public static string ShortVersion
        {
            get
            {
                _Initialize();
                return SoftwareName + " " + _version;
            }
        }

        /// <summary>
        /// This is the full version, such as "Halcyon 1.2.3": the same text as <see cref="ShortVersion"/> since the revision was dropped
        /// (it had a trailing "R9999", the days since 2000-01-01). Scripts see it as llGetEnv("long_version"); the key is kept so that it still answers.
        /// </summary>
        public static string FullVersion
        {
            get
            {
                return ShortVersion;
            }
        }

        /// <summary>
        /// This is the version value without the software name, such as "1.2.3": Major.Minor.Patch, which the scripting system reports
        /// as llGetEnv("sim_version") and which the status replies, the metrics and the user agent carry.
        /// </summary>
        public static string Version
        {
            get
            {
                _Initialize();
                return _version;
            }
        }
    }
}
