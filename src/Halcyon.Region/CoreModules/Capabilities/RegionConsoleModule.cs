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
 *     * Neither the name of the OpenSimulator Project nor the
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
using System.Reflection;
using Halcyon.Configuration;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Halcyon.Framework;
using Halcyon.Framework.Console;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using log4net;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.CoreModules.Capabilities
{
    public class RegionConsoleModule : INonSharedRegionModule, IRegionConsole
    {
        //private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly Commands m_commands = new Commands();
        private Scene m_scene;

        public ICommands Commands
        {
            get { return m_commands; }
        }

        public void Initialize(IConfigSource source)
        {
            m_commands.AddCommand("Help", false, "help", "help [<item>]",
                                  "Display help on a particular command or on a list of commands in a category", Help);
        }

        public void AddRegion(Scene s)
        {
            m_scene = s;
            m_scene.RegisterModuleInterface<IRegionConsole>(this);
        }

        public void RemoveRegion(Scene s)
        {
            m_scene.EventManager.OnRegisterCaps -= RegisterCaps;
            m_scene = null;
        }

        public void RegionLoaded(Scene s)
        {
            m_scene.EventManager.OnRegisterCaps += RegisterCaps;
        }

        public void Close()
        {
        }

        public string Name
        {
            get { return "RegionConsoleModule"; }
        }

        public Type ReplaceableInterface
        {
            get { return null; }
        }

        public void SendConsoleOutput(UUID agentID, string message)
        {
            Scene scene = m_scene;
            if (scene == null)
                return; // the region is gone
            OSD osd = OSD.FromString(message);
            IEventQueue eq = scene.RequestModuleInterface<IEventQueue>();
            if (eq != null)
                eq.Enqueue(EventQueueHelper.BuildEvent("SimConsoleResponse", osd), agentID);
        }

        public bool RunCommand(string command, UUID invokerID)
        {
            string[] parts = Parser.Parse(command);
            Array.Resize(ref parts, parts.Length + 1);
            parts[parts.Length - 1] = invokerID.ToString();

            if (m_commands.Resolve(parts).Length == 0)
                return false;

            return true;
        }

        public void AddCommand(string module, bool shared, string command, string help, string longhelp,
                               CommandDelegate fn)
        {
            m_commands.AddCommand(module, shared, command, help, longhelp, fn);
        }

        public void PostInitialize()
        {
        }

        public void RegisterCaps(UUID agentID, Caps caps)
        {
            if (!m_scene.RegionInfo.EstateSettings.IsEstateManager(agentID))
                return;

            UUID capID = UUID.Random();

            //            m_log.DebugFormat("[REGION CONSOLE]: /CAPS/{0} in region {1}", capID, m_scene.RegionInfo.RegionName);
            caps.RegisterHandler(
                "SimConsoleAsync",
                new ConsoleHandler("/CAPS/" + capID + "/", "SimConsoleAsync", agentID, this, m_scene));
        }

        private void Help(string module, string[] cmd)
        {
            var agentID = new UUID(cmd[cmd.Length - 1]);
            Array.Resize(ref cmd, cmd.Length - 1);

            List<string> help = Commands.GetHelp(cmd);

            string reply = String.Empty;

            foreach (string s in help)
            {
                reply += s + "\n";
            }

            SendConsoleOutput(agentID, reply);
        }
    }

    /// <summary>
    /// The viewer's region console (the <c>SimConsoleAsync</c> capability of an estate manager). It answers <c>help</c> and
    /// nothing else. There is no remote console (brief 43 stage 5): it used to hand every line to the process's console
    /// once a god-level estate manager sent <c>set console on</c>, which ran any console command (<c>config save</c>,
    /// <c>command-script</c>, <c>quit</c>...) with no admin API scope, audit line or rate limit. A line is run only against
    /// this module's own command table, which holds <c>help</c>; the process's console is never reached.
    /// </summary>
    public class ConsoleHandler : BaseStreamHandler
    {
        /// <summary>The most bytes of a console line the handler reads.</summary>
        internal const int MaxLineBytes = 16 * 1024;

        private readonly UUID m_agentID;
        private readonly RegionConsoleModule m_consoleModule;

        public ConsoleHandler(string path, string name, UUID agentID, RegionConsoleModule module, Scene scene)
            : base("POST", path, name, agentID.ToString())
        {
            m_agentID = agentID;
            m_consoleModule = module;
        }

        public override byte[] Handle(string path, Stream request, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            // One line of help is a short string: a body over the bound is not read.
            if (!RestStreamHandler.TryReadBounded(request, httpRequest?.ContentLength ?? -1, MaxLineBytes, out string message))
            {
                httpResponse.StatusCode = 413;
                return new byte[0];
            }

            OSD osd = OSDParser.DeserializeLLSDXml(message);

            if (!m_consoleModule.RunCommand(osd.AsString().Trim(), m_agentID))
                m_consoleModule.SendConsoleOutput(m_agentID, "Unknown command");

            return new byte[0];
        }
    }
}
