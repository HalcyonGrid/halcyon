/*
 * Copyright(C) 2009 Inworldz LLC
 * Initial Revision:  2009-12-14 David C. Daeschler
 */
using System;
using System.Collections.Generic;
using System.Text;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Framework;
using log4net;
using System.Reflection;
using Halcyon.Data.SimpleDB;
using Halcyon.Configuration;

namespace Halcyon.Region.OptionalModules.Avatar.FriendPermissions
{
    public class FriendPermissionsModule : INonSharedRegionModule
    {
        //private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private Halcyon.Region.Framework.Scenes.Scene m_scene = null;

        //connection factory 
        private ConnectionFactory _connFactory;

        #region IRegionModuleBase Members

        public string Name
        {
            get { return "FriendPermissionsModule"; }
        }

        public Type ReplaceableInterface
        {
            get { return null; }
        }

        public void Initialize(Halcyon.Configuration.IConfigSource source)
        {
            string connString = ConnectionStringFrom(source);

            _connFactory = new ConnectionFactory("MySQL", connString);
        }

        /// <summary>
        /// The database that holds the friends: <c>[UserService] ConnectionString</c> if set, else the core database a grid region already has
        /// (<c>[Startup] core_connection_string</c>; it was <c>[StandAlone] user_source</c> before standalone mode was removed, ADR 0040).
        /// </summary>
        public static string ConnectionStringFrom(IConfigSource source)
        {
            IConfig userConfig = source.Configs["UserService"];
            string connString = userConfig == null ? String.Empty : userConfig.GetString("ConnectionString", String.Empty);
            if (!String.IsNullOrEmpty(connString))
                return connString;

            IConfig startupConfig = source.Configs["Startup"];
            return startupConfig == null ? String.Empty : startupConfig.GetString("core_connection_string", String.Empty);
        }

        public void Close()
        {
            
        }

        public void AddRegion(Halcyon.Region.Framework.Scenes.Scene scene)
        {
            scene.EventManager.OnNewClient += OnNewClient;
            m_scene = scene;
        }

        public void RemoveRegion(Halcyon.Region.Framework.Scenes.Scene scene)
        {
            
        }

        public void RegionLoaded(Halcyon.Region.Framework.Scenes.Scene scene)
        {
            
        }

        #endregion

        private void OnNewClient(IClientAPI client)
        {
            //m_log.DebugFormat("[FRIENDPERMS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            client.OnGrantUserRights += new GrantUserRights(client_OnGrantUserRights);
        }

        void client_OnGrantUserRights(IClientAPI sender, LibreMetaverse.UUID grantor, LibreMetaverse.UUID grantee, int rights)
        {
            if (sender.AgentId != grantor)
            {
                return;
            }

            //set the user rights on the DB
            using (ISimpleDB db = _connFactory.GetConnection())
            {
                Dictionary<string, object> parms = new Dictionary<string,object>();
                parms.Add("rights", rights);
                parms.Add("ownerID", grantor);
                parms.Add("friendID", grantee);

                db.QueryNoResults(  "UPDATE userfriends " +
                                        "SET friendPerms = ?rights " +
                                    "WHERE ownerID = ?ownerID AND friendID = ?friendID;",
                                    parms );
            }

            m_scene.CommsManager.UserService.UpdateUserFriendPerms(grantor, grantee, (uint)rights);
            sender.SendChangeUserRights(grantor, grantee, rights);
            Framework.Scenes.ScenePresence receiver = m_scene.GetScenePresence(grantee);
            if ((receiver != null) && (receiver.ControllingClient != null))
                receiver.ControllingClient.SendChangeUserRights(grantor, grantee, rights);
        }
    }
}
