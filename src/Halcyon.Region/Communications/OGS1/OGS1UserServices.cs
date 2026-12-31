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
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Serialization;
using log4net;
using XmlRpcCore;
using LibreMetaverse;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Clients;

namespace Halcyon.Region.Communications.OGS1
{        
    public class OGS1UserServices : UserProfileManager
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        
        public OGS1UserServices(CommunicationsManager commsManager)
            : base(commsManager)
        {
        }
        
        public override void ClearUserAgent(UUID avatarID)
        {
            // TODO: implement
            // It may be possible to use the UserManager implementation.
        }
        
        protected virtual string GetUserServerURL(UUID userID)
        {
            return m_commsManager.NetworkServersInfo.UserURL;
        }
        
        /// <summary>
        /// Logs off a user on the user server
        /// </summary>
        /// <param name="UserID">UUID of the user</param>
        /// <param name="regionID">UUID of the Region</param>
        /// <param name="regionhandle">regionhandle</param>
        /// <param name="position">final position</param>
        /// <param name="lookat">final lookat</param>
        public override void LogOffUser(UUID userid, UUID regionid, ulong regionhandle, Vector3 position, Vector3 lookat)
        {
            LogOffUser(userid, regionid, regionhandle, position, lookat, UUID.Zero);
        }

        /// <summary>The members of <c>logout_of_simulator</c>. <c>session_id</c> is added only when the region knows the session, so the request of a 10.0.x region (which has none) is the one it always was.</summary>
        internal static Hashtable LogOffParameters(UUID userid, UUID regionid, ulong regionhandle, Vector3 position, Vector3 lookat, UUID session)
        {
            Hashtable param = new Hashtable();
            param["avatar_uuid"] = userid.Guid.ToString();
            param["region_uuid"] = regionid.Guid.ToString();
            param["region_handle"] = regionhandle.ToString();
            param["region_pos_x"] = position.X.ToString();
            param["region_pos_y"] = position.Y.ToString();
            param["region_pos_z"] = position.Z.ToString();
            param["lookat_x"] = lookat.X.ToString();
            param["lookat_y"] = lookat.Y.ToString();
            param["lookat_z"] = lookat.Z.ToString();
            if (session != UUID.Zero)
                param["session_id"] = session.Guid.ToString();
            return param;
        }

        public override void LogOffUser(UUID userid, UUID regionid, ulong regionhandle, Vector3 position, Vector3 lookat, UUID session)
        {
            Hashtable param = LogOffParameters(userid, regionid, regionhandle, position, lookat, session);

            try
            {
                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "logout_of_simulator";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                req.Send(Util.XmlRpcRequestURI(GetUserServerURL(userid), methodName), 3000);
            }
            catch (WebException)
            {
                m_log.Warn("[LOGOFF]: Unable to notify grid server of user logoff");
            }   
        }
            
        /// <summary>
        /// Retrieve the user information for the given master uuid.
        /// </summary>
        /// <param name="uuid"></param>
        /// <returns></returns>
        public override UserProfileData SetupMasterUser(string firstName, string lastName)
        {
            return SetupMasterUser(firstName, lastName, String.Empty);
        }

        /// <summary>
        /// Retrieve the user information for the given master uuid.
        /// </summary>
        /// <param name="uuid"></param>
        /// <returns></returns>
        public override UserProfileData SetupMasterUser(string firstName, string lastName, string password)
        {
            UserProfileData profile = GetUserProfile(firstName, lastName);
            return profile;
        }

        /// <summary>
        /// Retrieve the user information for the given master uuid.
        /// </summary>
        /// <param name="uuid"></param>
        /// <returns></returns>
        public override UserProfileData SetupMasterUser(UUID uuid)
        {
            UserProfileData data = GetUserProfile(uuid);

            if (data == null)
            {
                throw new Exception(
                    "Could not retrieve profile for master user " + uuid + ".  User server did not respond to the request.");
            }

            return data;
        }
        
        public override HeldListing ReportHeld(UUID agent, UUID session, ulong regionHandle, TimeSpan timeLeft)
        {
            return HeldSessionClient.ReportHeld(GetUserServerURL(agent), agent, session, regionHandle, timeLeft, m_commsManager.NetworkServersInfo.GridSendKey);
        }

        public override bool ReportHeldSessionEnded(UUID agent, UUID session, ulong regionHandle, string message)
        {
            return HeldSessionClient.ReportSessionEnded(GetUserServerURL(agent), agent, session, regionHandle, message, m_commsManager.NetworkServersInfo.GridSendKey);
        }

        /// <summary>How long the region waits for the user server's answer when it verifies an arriving avatar's session: the arrival waits for it, so it is short (the call is made to a server on the grid's own network).</summary>
        public const int VerifySessionTimeoutMilliseconds = 3000;

        public override bool VerifySession(UUID userID, UUID sessionID)
        {
            m_log.DebugFormat("[OGS1 USER SERVICES]: Verifying user session for " + userID);
            return AuthClient.VerifySession(GetUserServerURL(userID), userID, sessionID, m_commsManager.NetworkServersInfo.GridSendKey, VerifySessionTimeoutMilliseconds);
        }  
    }
}
