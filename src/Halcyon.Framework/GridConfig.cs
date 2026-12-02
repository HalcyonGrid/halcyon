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

namespace Halcyon.Framework
{
    public class GridConfig:ConfigBase
    {
        public string AllowForcefulBanlines = "TRUE";
        public bool AllowRegionRegistration = true;

        /// <summary><c>allow_insecure_grid_key="true"</c>: start with the literal <c>null</c> as a key anyway (handoff brief 64). Off by default.</summary>
        public bool AllowInsecureGridKey;

        /// <summary>
        /// The check of this server's six keys, each on its own (<c>sim_recv_key</c> is the one a region registers with: it decides who may announce a region; the <c>asset_*</c> and
        /// <c>user_*</c> pairs are handed to every region that registers). A <see cref="GridKeyCheck.Problem"/> means do not start.
        /// </summary>
        public GridKeyCheck CheckGridKeys()
        {
            return GridKeySettings.Check("GridServer_Config.xml", AllowInsecureGridKey, true,
                ("asset_send_key", AssetSendKey), ("asset_recv_key", AssetRecvKey), ("user_send_key", UserSendKey), ("user_recv_key", UserRecvKey),
                ("sim_send_key", SimSendKey), ("sim_recv_key", SimRecvKey));
        }

        /// <summary>
        /// The shared registration switch (the <c>registration_enabled</c> row of <c>gridsettings</c>, so every copy of the grid server agrees and a restart keeps it); null before the grid server has made
        /// it, when <see cref="AllowRegionRegistration"/> (the configuration) is what there is.
        /// </summary>
        public Halcyon.Data.MySQL.RegistrationSetting Registration;

        /// <summary>Whether regions may register now: the shared setting, or the configuration while there is none.</summary>
        public bool RegistrationAllowed
        {
            get { return Registration != null ? Registration.Enabled : AllowRegionRegistration; }
        }
        public string AssetRecvKey = String.Empty;
        public string AssetSendKey = String.Empty;

        public string DatabaseConnect = String.Empty;
        public string DefaultAssetServer = String.Empty;
        public string DefaultUserServer = String.Empty;
        public uint HttpPort = ConfigSettings.DefaultGridServerHttpPort;
        public string SimRecvKey = String.Empty;
        public string SimSendKey = String.Empty;
        public string UserRecvKey = String.Empty;
        public string UserSendKey = String.Empty;

        public GridConfig(string description, string filename)
        {
            m_configMember =
                new ConfigurationMember(filename, description, loadConfigurationOptions, handleIncomingConfiguration, true);
            m_configMember.performConfigurationRetrieve();
        }

        public void loadConfigurationOptions()
        {
            m_configMember.addConfigurationOption("default_asset_server",
                                                ConfigurationOption.ConfigurationTypes.TYPE_STRING_NOT_EMPTY,
                                                "Default Asset Server URI",
                                                "http://127.0.0.1:" + ConfigSettings.DefaultAssetServerHttpPort.ToString() + "/",
                                                false);
            m_configMember.addConfigurationOption("asset_send_key", ConfigurationOption.ConfigurationTypes.TYPE_STRING,
                                                "Key to send to asset server", String.Empty, false);
            m_configMember.addConfigurationOption("asset_recv_key", ConfigurationOption.ConfigurationTypes.TYPE_STRING,
                                                "Key to expect from asset server", String.Empty, false);

            m_configMember.addConfigurationOption("default_user_server",
                                                ConfigurationOption.ConfigurationTypes.TYPE_STRING_NOT_EMPTY,
                                                "Default User Server URI",
                                                "http://127.0.0.1:" + ConfigSettings.DefaultUserServerHttpPort.ToString() + "/", false);
            m_configMember.addConfigurationOption("user_send_key", ConfigurationOption.ConfigurationTypes.TYPE_STRING,
                                                "Key to send to user server", String.Empty, false);
            m_configMember.addConfigurationOption("user_recv_key", ConfigurationOption.ConfigurationTypes.TYPE_STRING,
                                                "Key to expect from user server", String.Empty, false);

            m_configMember.addConfigurationOption("sim_send_key", ConfigurationOption.ConfigurationTypes.TYPE_STRING,
                                                "Key to send to a simulator", String.Empty, false);
            m_configMember.addConfigurationOption("sim_recv_key", ConfigurationOption.ConfigurationTypes.TYPE_STRING,
                                                "Key to expect from a simulator", String.Empty, false);
            m_configMember.addConfigurationOption("database_connect", ConfigurationOption.ConfigurationTypes.TYPE_STRING,
                                                "Database connect string", String.Empty, false);

            m_configMember.addConfigurationOption("http_port", ConfigurationOption.ConfigurationTypes.TYPE_UINT32,
                                                "Http Listener port", ConfigSettings.DefaultGridServerHttpPort.ToString(), false);

            m_configMember.addConfigurationOption("allow_forceful_banlines",
                                                ConfigurationOption.ConfigurationTypes.TYPE_STRING,
                                                "Allow Forceful Banlines", "TRUE", true);   
            
            m_configMember.addConfigurationOption("allow_region_registration", 
                                                ConfigurationOption.ConfigurationTypes.TYPE_BOOLEAN,
                                                "Allow regions to register immediately upon grid server startup? true/false", 
                                                "True",
                                                false);

            m_configMember.addConfigurationOption(GridKeySettings.AllowInsecureSetting, ConfigurationOption.ConfigurationTypes.TYPE_BOOLEAN,
                                                "Start with the literal key null (insecure)? true/false", "False", true);
        }

        public bool handleIncomingConfiguration(string configuration_key, object configuration_result)
        {
            switch (configuration_key)
            {
                case "default_asset_server":
                    DefaultAssetServer = (string) configuration_result;
                    break;
                case "asset_send_key":
                    AssetSendKey = (string) configuration_result;
                    break;
                case "asset_recv_key":
                    AssetRecvKey = (string) configuration_result;
                    break;
                case "default_user_server":
                    DefaultUserServer = (string) configuration_result;
                    break;
                case "user_send_key":
                    UserSendKey = (string) configuration_result;
                    break;
                case "user_recv_key":
                    UserRecvKey = (string) configuration_result;
                    break;
                case "sim_send_key":
                    SimSendKey = (string) configuration_result;
                    break;
                case "sim_recv_key":
                    SimRecvKey = (string) configuration_result;
                    break;
                case "database_connect":
                    DatabaseConnect = (string) configuration_result;
                    break;
                case "http_port":
                    HttpPort = (uint) configuration_result;
                    break;
                case "allow_forceful_banlines":
                    AllowForcefulBanlines = (string) configuration_result;
                    break;
                case "allow_region_registration":
                    AllowRegionRegistration = (bool)configuration_result;
                    break;
                case "allow_insecure_grid_key":
                    AllowInsecureGridKey = (bool)configuration_result;
                    break;
            }

            return true;
        }
    }
}
