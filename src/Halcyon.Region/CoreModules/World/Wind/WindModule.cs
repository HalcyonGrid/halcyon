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
using System.Reflection;
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

using Halcyon.Region.CoreModules.World.Wind;

namespace Halcyon.Region.CoreModules
{
    public class WindModule : IWindModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private uint m_frame = 0;
        private int m_frameUpdateRate = 150;
        //private Random m_rndnums = new Random(Environment.TickCount);
        private Scene m_scene = null;
        private bool m_ready = false;

        private bool m_enabled = false;

        private IWindModelPlugin m_activeWindPlugin = null;
        private const string m_dWindPluginName = "ZephyrWind";
        private Dictionary<string, IWindModelPlugin> m_availableWindPlugins = new Dictionary<string, IWindModelPlugin>();

        // Simplified windSpeeds based on the fact that the client protocal tracks at a resolution of 16m and that
        // only one matrix is provide for all elevations.
        // A last z-position is maintained to aid in reuse.
        private Vector2[] windSpeeds = new Vector2[16 * 16];
        private Vector3 windZpos = new Vector3(-1f,-1f,-1000.0f);

        #region IRegion Methods

        public void Initialize(Scene scene, IConfigSource config)
        {
            IConfig windConfig = config.Configs["Wind"];
            string desiredWindPlugin = m_dWindPluginName;

            if (windConfig != null)
            {
                m_enabled = windConfig.GetBoolean("enabled", true);

                m_frameUpdateRate = windConfig.GetInt("wind_update_rate", 150);

                // Determine which wind model plugin is desired
                if (windConfig.Contains("wind_plugin"))
                {
                    desiredWindPlugin = windConfig.GetString("wind_plugin");
                }
            }

            if (m_enabled)
            {
                m_log.InfoFormat("[WIND] Enabled with an update rate of {0} frames.", m_frameUpdateRate);

                m_scene = scene;
                m_frame = 0;

                // Register all the Wind Model Plug-ins
                foreach (IWindModelPlugin windPlugin in new IWindModelPlugin[] { new Halcyon.Region.CoreModules.World.Wind.Plugins.ConfigurableWind(), new Halcyon.Region.CoreModules.World.Wind.Plugins.SimpleRandomWind(), new Halcyon.Region.CoreModules.World.Wind.Plugins.ZephyrWind() })
                {
                    m_log.InfoFormat("[WIND] Found Plugin: {0}", windPlugin.Name);
                    m_availableWindPlugins.Add(windPlugin.Name, windPlugin);
                }

                // Check for desired plugin
                if (m_availableWindPlugins.ContainsKey(desiredWindPlugin))
                {
                    m_activeWindPlugin = m_availableWindPlugins[desiredWindPlugin];

                    m_log.InfoFormat("[WIND] {0} plugin found, initializing.", desiredWindPlugin);

                    if (windConfig != null)
                    {
                        m_activeWindPlugin.Initialize();
                        m_activeWindPlugin.WindConfig(m_scene, windConfig);
                    }
                } 


                // if the plug-in wasn't found, default to no wind.
                if (m_activeWindPlugin == null)
                {
                    m_log.ErrorFormat("[WIND] Could not find specified wind plug-in: {0}", desiredWindPlugin);
                    m_log.ErrorFormat("[WIND] Defaulting to no wind.");
                }

                // Register event handlers for when Avatars enter the region, and frame ticks
                m_scene.EventManager.OnFrame += WindUpdate;
                m_scene.EventManager.OnMakeRootAgent += OnAgentEnteredRegion;

                // Register the wind module 
                m_scene.RegisterModuleInterface<IWindModule>(this);

                // Generate initial wind values
                GenWindPos();

                // Mark Module Ready for duty
                m_ready = true;

            }

        }

        public void PostInitialize()
        {
        }

        public void Close()
        {
            if (m_enabled)
            {
                m_ready = false;

                // REVIEW: If a region module is closed, is there a possibility that it'll re-open/initialize ??
                m_activeWindPlugin = null;
                foreach (IWindModelPlugin windPlugin in m_availableWindPlugins.Values)
                {
                    windPlugin.Dispose();
                }

                m_availableWindPlugins.Clear();

                //  Remove our hooks
                m_scene.EventManager.OnFrame -= WindUpdate;
                m_scene.EventManager.OnMakeRootAgent -= OnAgentEnteredRegion;
            }
        }

        public string Name
        {
            get { return "WindModule"; }
        }

        public bool IsSharedModule
        {
            get { return false; }
        }


        #endregion

        #region IWindModule Methods

        /// <summary>
        /// Retrieve the x/y/z wind speed at the given region coordinate.
        /// </summary>
        /// <param name="x">-255...255</param>
        /// <param name="y">-255...255</param>
        /// <param name="z">-255...255</param>
        public Vector3 WindSpeed(int x, int y, int z)
        {
            if (m_activeWindPlugin != null)
            {
                return m_activeWindPlugin.WindSpeed(x, y, z);
            }
            else
            {
                return new Vector3(0.0f, 0.0f, 0.0f);
            }
        }

        /// <summary>
        /// Set the wind speed at the given X,Y,Z region coordinate.
        /// </summary>
        /// <param name="plugin"></param>
        /// <param name="param"></param>
        /// <param name="value"></param>
        public void WindSet(int type, Vector3 loc, Vector3 speed)
        {
            if (m_activeWindPlugin != null)
            {
                m_activeWindPlugin.WindSet(type, loc, speed);
            }
        }

        public void WindParamSet(string plugin, string param, float value)
        {
            if (m_availableWindPlugins.ContainsKey(plugin))
            {
                IWindModelPlugin windPlugin = m_availableWindPlugins[plugin];
                windPlugin.WindParamSet(param, value);
                m_log.InfoFormat("[WIND] {0} set to {1}", param, value);
            }
            else
            {
                throw new Exception(String.Format("Could not find plugin {0}", plugin));
            }

        }

        public float WindParamGet(string plugin, string param)
        {
            if (m_availableWindPlugins.ContainsKey(plugin))
            {
                IWindModelPlugin windPlugin = m_availableWindPlugins[plugin];
                return windPlugin.WindParamGet(param);
            }
            else
            {
                throw new Exception(String.Format("Could not find plugin {0}", plugin));
            }
        }

        public string WindActiveModelPluginName
        {
            get 
            {
                if (m_activeWindPlugin != null)
                {
                    return m_activeWindPlugin.Name;
                }
                else
                {
                    return String.Empty;
                }
            }
        }

        public IReadOnlyCollection<string> WindParamNames
        {
            get
            {
                return m_activeWindPlugin != null ? (IReadOnlyCollection<string>)new List<string>(m_activeWindPlugin.WindParams().Keys) : new string[0];
            }
        }

        #endregion

        /// <summary>
        /// Called on each frame update.  Updates the wind model and clients as necessary.
        /// </summary>
        public void WindUpdate()
        {
            if (((m_frame++ % m_frameUpdateRate) != 0) || !m_ready)
            {
                return;
            }

            GenWindPos();

            SendWindAllClients();
        }

        public void OnAgentEnteredRegion(ScenePresence avatar)
        {
            Vector3 apos;

            if (m_ready)
            {
                if (avatar.HasSafePosition(out apos))
                {
                    // Quantize the position to a 16 x 16 x 3 meter box. This reduces
                    // the number of calls into the wind plugin when the avatar density
                    // is high.
                    apos = apos.WithX((((int)apos.X) / 16) * 16);
                    apos = apos.WithY((((int)apos.Y) / 16) * 16);
                    apos = apos.WithZ((((int)apos.Z) / 3) * 3);
                    if (m_activeWindPlugin != null && apos != windZpos)
                    {
                        // Ask wind plugin to generate a LL wind array for the specified position
                        windSpeeds = m_activeWindPlugin.WindLLClientArray(apos);
                        windZpos = apos;
                    }

                    avatar.ControllingClient.SendWindData(windSpeeds);
                }
            }            
        }

        private void SendWindAllClients()
        {
            Vector3 apos;

            if (m_ready)
            {
                List<ScenePresence> avatars = m_scene.GetAvatars();

                if (avatars.Count > 0)
                {
                    // Ask wind plugin to generate a LL wind array for each z-position
                    foreach (ScenePresence avatar in avatars)
                    {
                        if (!(avatar.IsChildAgent || avatar.IsDeleted || avatar.IsInTransit))
                        {
                            if (avatar.HasSafePosition(out apos))
                            {
                                // Quantize the position to a 16 x 16 x 3 meter box. This reduces
                                // the number of calls into the wind plugin when the avatar density
                                // is high.
                                apos = apos.WithX((((int)apos.X) / 16) * 16);
                                apos = apos.WithY((((int)apos.Y) / 16) * 16);
                                apos = apos.WithZ((((int)apos.Z) / 3) * 3);
                                if (apos != windZpos)
                                {
                                    windSpeeds = m_activeWindPlugin.WindLLClientArray(apos);
                                    windZpos = apos;
                                }

                                avatar.ControllingClient.SendWindData(windSpeeds);
                            }
                        }
                    }
                }
            }
        }
        /// <summary>
        /// Calculate the sun's orbital position and its velocity.
        /// </summary>

        private void GenWindPos()
        {
            if (m_activeWindPlugin != null)
            {
                // Tell Wind Plugin to update it's wind data
                m_activeWindPlugin.WindUpdate(m_frame);
            }
        }
    }
}
