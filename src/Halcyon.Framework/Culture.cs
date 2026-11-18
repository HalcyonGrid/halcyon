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
using System.Globalization;
using System.Threading;

namespace Halcyon.Framework
{
    public class Culture
    {
        private static readonly CultureInfo m_cultureInfo = new CultureInfo("en-US", true);

        public static NumberFormatInfo NumberFormatInfo
        {
            get { return m_cultureInfo.NumberFormat; }
        }

        public static IFormatProvider FormatProvider
        {
            get { return m_cultureInfo; }
        }

        public static void SetCurrentCulture()
        {
            Thread.CurrentThread.CurrentCulture = m_cultureInfo;
        }

        /// <summary>
        /// Makes the same culture the default for every thread that does not set its own, including
        /// thread-pool and other worker threads created after this call. SetCurrentCulture only
        /// covers the calling thread; without this call a worker thread takes the operating system's
        /// culture, and code that parses or formats numbers with the current culture (script
        /// compilation, for one) misbehaves on a server running, say, a French or German locale.
        /// Call it once at start-up, before other threads start.
        /// </summary>
        public static void SetDefaultCulture()
        {
            CultureInfo.DefaultThreadCurrentCulture = m_cultureInfo;
            CultureInfo.DefaultThreadCurrentUICulture = m_cultureInfo;
            SetCurrentCulture();
        }
    }
}
