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
using System.Text;
using Halcyon.Configuration;
using Halcyon.Framework.Names;
using log4net;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Region.OptionalModules.Avatar.FlexiGroups
{
    class ProviderFactory
    {
        /// <summary>
        /// Builds the provider the [Groups] section names (defaults: Native, on the core database) and, for the Native one,
        /// opens a connection once: groups that are enabled and cannot reach their data are a start-up error, not a module
        /// that answers every request with nothing (brief 38, decision 3). The exceptions never carry the connection string.
        /// </summary>
        public static IGroupDataProvider GetProvider(ILog log, IConfigSource config)
        {
            IConfig groupsConfig = config.Configs["Groups"];
            string provider = GroupsSettings.Provider(config);

            switch (provider)
            {
                case GroupsSettings.XmlRpcProvider:
                    string ServiceURL = groupsConfig.GetString("XmlRpcServiceURL");
                    bool DisableKeepAlive = groupsConfig.GetBoolean("XmlRpcDisableKeepAlive", false);

                    string ServiceReadKey = groupsConfig.GetString("XmlRpcServiceReadKey", String.Empty);
                    string ServiceWriteKey = groupsConfig.GetString("XmlRpcServiceWriteKey", String.Empty);

                    log.InfoFormat("[GROUPS]: XmlRpc Service URL set to: {0}", ServiceURL);

                    return new XmlRpcGroupDataProvider(ServiceURL, DisableKeepAlive, ServiceReadKey, ServiceWriteKey);


                case GroupsSettings.NativeProvider:
                    string dbType = GroupsSettings.NativeDbType(config);
                    if (dbType != GroupsSettings.MySqlType)
                    {
                        throw new InvalidOperationException(String.Format(
                            "[GROUPS] [Groups] NativeProviderDBType = \"{0}\" is not supported by the Native provider. The valid value is {1} (leave it unset for the default). Set [Groups] Enabled = false to run without groups.",
                            dbType, GroupsSettings.MySqlType));
                    }

                    string connStr = GroupsSettings.NativeConnectionString(config);
                    string setting = GroupsSettings.ConnectionStringSetting(config);
                    if (String.IsNullOrEmpty(connStr))
                    {
                        throw new InvalidOperationException(String.Format(
                            "[GROUPS] Groups are enabled but there is no group database to open: {0} and {1} are both empty. Set one of them, or set [Groups] Enabled = false.",
                            GroupsSettings.ConnectionStringKey, GroupsSettings.CoreConnectionStringKey));
                    }

                    NativeGroupDataProvider native = new NativeGroupDataProvider(new ConnectionFactory(dbType, connStr));
                    native.VerifyConnection(setting, connStr);
                    // The look-alike policy of the group names ([NamePolicy] Confusables), on the same database as the groups.
                    NamePolicySettings policy = NamePolicySettings.From(config);
                    native.Names = new NameGuard(new Halcyon.Data.MySQL.MySQLNameStore(connStr), policy);
                    log.InfoFormat("[GROUPS]: Look-alike group names: [NamePolicy] Confusables is {0}", policy.Mode.ToString().ToLowerInvariant());
                    return native;

            }

            throw new InvalidOperationException(String.Format(
                "[GROUPS] [Groups] Provider = \"{0}\" is not known. The valid values are {1} and {2} (leave it unset for {1}). Set [Groups] Enabled = false to run without groups.",
                provider, GroupsSettings.NativeProvider, GroupsSettings.XmlRpcProvider));
        }
    }
}
