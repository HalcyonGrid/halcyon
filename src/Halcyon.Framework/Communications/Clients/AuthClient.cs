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
using XmlRpcCore;
using LibreMetaverse;

namespace Halcyon.Framework.Communications.Clients
{
    public class AuthClient
    {
        public static string GetNewKey(string authurl, UUID userID, UUID authToken)
        {
            //Hashtable keyParams = new Hashtable();
            //keyParams["user_id"] = userID;
            //keyParams["auth_token"] = authKey;

            List<string> SendParams = new List<string>();
            SendParams.Add(userID.ToString());
            SendParams.Add(authToken.ToString());

            string methodName = "hg_new_auth_key";
            XmlRpcRequest request = new XmlRpcRequest(methodName, SendParams);
            XmlRpcResponse reply;
            try
            {
                reply = request.Send(Util.XmlRpcRequestURI(authurl, methodName), 6000);
            }
            catch (Exception e)
            {
                System.Console.WriteLine("[HGrid]: Failed to get new key. Reason: " + e.Message);
                return String.Empty;
            }

            if (!reply.IsFault)
            {
                string newKey = String.Empty;
                if (reply.Value != null)
                    newKey = (string)reply.Value;

                return newKey;
            }
            else
            {
                System.Console.WriteLine("[HGrid]: XmlRpc request to get auth key failed with message {0}" + reply.FaultString + ", code " + reply.FaultCode);
                return String.Empty;
            }

        }

        public static bool VerifyKey(string authurl, UUID userID, string authKey)
        {
            List<string> SendParams = new List<string>();
            SendParams.Add(userID.ToString());
            SendParams.Add(authKey);

            System.Console.WriteLine("[HGrid]: Verifying user key with authority " + authurl);

            string methodName = "hg_verify_auth_key";
            XmlRpcRequest request = new XmlRpcRequest(methodName, SendParams);
            XmlRpcResponse reply;
            try
            {
                reply = request.Send(Util.XmlRpcRequestURI(authurl, methodName), 10000);
            }
            catch (Exception e)
            {
                System.Console.WriteLine("[HGrid]: Failed to verify key. Reason: " + e.Message);
                return false;
            }

            if (reply != null)
            {
                if (!reply.IsFault)
                {
                    bool success = false;
                    if (reply.Value != null)
                        success = (bool)reply.Value;

                    return success;
                }
                else
                {
                    System.Console.WriteLine("[HGrid]: XmlRpc request to verify key failed with message {0}" + reply.FaultString + ", code " + reply.FaultCode);
                    return false;
                }
            }
            else
            {
                System.Console.WriteLine("[HGrid]: XmlRpc request to verify key returned null reply");
                return false;
            }
        }

        /// <summary>
        /// Asks the user server whether <paramref name="sessionID"/> is the current session of <paramref name="userID"/> (<c>check_auth_session</c>). The request carries the grid key in the
        /// <c>Authorization</c> header, which the user server checks before it reads the body (handoff brief 64 stage b, item 1). Any failure to ask or to understand the answer is "no".
        /// </summary>
        /// <param name="gridKey">The caller's <c>grid_send_key</c>.</param>
        /// <param name="timeoutMilliseconds">How long to wait: a region verifies an arriving avatar with this, so it is short.</param>
        public static bool VerifySession(string authurl, UUID userID, UUID sessionID, string gridKey, int timeoutMilliseconds)
        {
            Hashtable requestData = new Hashtable();
            requestData["avatar_uuid"] = userID.ToString();
            requestData["session_id"] = sessionID.ToString();
            List<object> SendParams = new List<object>();
            SendParams.Add(requestData);

            string methodName = "check_auth_session";
            XmlRpcRequest UserReq = new XmlRpcRequest(methodName, SendParams);

            try
            {
                XmlRpcResponse UserResp = UserReq.SendWithGridKey(Util.XmlRpcRequestURI(authurl, methodName), timeoutMilliseconds, gridKey);

                Hashtable responseData = (Hashtable)UserResp.Value;
                if (responseData.ContainsKey("auth_session") && responseData["auth_session"].ToString() == "TRUE")
                {
                    //System.Console.WriteLine("[Authorization]: userserver reported authorized session for user " + userID);
                    return true;
                }
                else
                {
                    //System.Console.WriteLine("[Authorization]: userserver reported unauthorized session for user " + userID);
                    return false;
                }
            }
            catch (Exception)
            {
                // The user server did not answer, answered a fault, or answered something that is not a session check: not verified.
                return false;
            }
        }
    }
}
