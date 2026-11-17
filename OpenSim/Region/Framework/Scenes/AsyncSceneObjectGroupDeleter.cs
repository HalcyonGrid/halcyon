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
using System.Linq;
using System.Reflection;
using System.Timers;
using log4net;
using LibreMetaverse;
using OpenSim.Framework;

namespace OpenSim.Region.Framework.Scenes
{        
    class DeleteToInventoryHolder
    {
        public DeRezAction action;
        public IClientAPI remoteClient;
        public List<SceneObjectGroup> objectGroups;
        public UUID folderID;
        public bool permissionToDelete;
    }
    
    /// <summary>
    /// Asynchronously derez objects.  This is used to derez large number of objects to inventory without holding 
    /// up the main client thread.
    /// </summary>
    public class AsyncSceneObjectGroupDeleter
    {   
        private static readonly ILog m_log
            = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        
        /// <value>
        /// Is the deleter currently enabled?
        /// </value>
        public bool Enabled;
        
        private Timer m_inventoryTicker = new Timer(500);       
        private readonly Queue<DeleteToInventoryHolder> m_inventoryDeletes = new Queue<DeleteToInventoryHolder>();        
        private Scene m_scene;        
        
        public AsyncSceneObjectGroupDeleter(Scene scene)
        {
            m_scene = scene;
            
            m_inventoryTicker.AutoReset = false;
            m_inventoryTicker.Elapsed += InventoryRunDeleteTimer;            
        }

        /// <summary>
        /// Delete the given object from the scene
        /// </summary>
        public void DeleteToInventory(DeRezAction action, UUID folderID,
                IEnumerable<SceneObjectGroup> objectGroups, IClientAPI remoteClient, 
                bool permissionToDelete)
        {
            if (Enabled)
                m_inventoryTicker.Stop();


            lock (m_inventoryDeletes)
            {
                DeleteToInventoryHolder dtis = new DeleteToInventoryHolder();
                dtis.action = action;
                dtis.folderID = folderID;
                dtis.objectGroups = new List<SceneObjectGroup>(objectGroups);

                if (dtis.objectGroups.Count == 0)
                {
                    //something is wrong, caller sent us an empty set
                    throw new ArgumentException("DeleteToInventory() Can not work with an empty set", "objectGroups");
                }

                dtis.remoteClient = remoteClient;
                dtis.permissionToDelete = permissionToDelete;

                m_inventoryDeletes.Enqueue(dtis);
            }

            if (Enabled)
                m_inventoryTicker.Start();
        
            // Visually remove it, even if it isnt really gone yet.  This means that if we crash before the object
            // has gone to inventory, it will reappear in the region again on restart instead of being lost.
            // This is not ideal since the object will still be available for manipulation when it should be, but it's
            // better than losing the object for now.
            if (permissionToDelete)
            {
                foreach (SceneObjectGroup group in objectGroups)
                {
                    group.DeleteGroup(false);
                }
            }
        }
        
        private void InventoryRunDeleteTimer(object sender, ElapsedEventArgs e)
        {
            while (InventoryDeQueueAndDelete())
            {
            }
        }            

        private static string Ids(IEnumerable<SceneObjectGroup> groups)
        {
            // Ids only: a root part that has gone, a name nobody should have to read in an error line.
            return String.Join(", ", groups.Select(g => g.UUID.ToString()));
        }

        /// <summary>
        /// Stores the objects, then deletes from the scene the ones whose copy was stored and restores the rest (review of brief 36,
        /// A4 and the final review's items 2 and 6d). Every step has its own try: whatever fails, no object is left hidden from
        /// the viewers and still in the scene (everything not known to be stored is restored), and none that was stored is left
        /// undeleted for want of another's failure. A failure is logged at Error with ids only, and the viewer is told once.
        /// </summary>
        private void FinishTake(DeleteToInventoryHolder x)
        {
            Scene.DerezOutcome outcome = new Scene.DerezOutcome();
            Exception failure = null;

            try
            {
                m_scene.StoreToInventory(x.action, x.folderID, x.objectGroups, x.remoteClient, outcome);
            }
            catch (Exception e)
            {
                failure = e;
                m_log.ErrorFormat("[SCENE]: Taking objects {0} failed ({1}); what was not stored is put back", Ids(x.objectGroups), e.GetType().Name);
                m_log.Debug("[SCENE] The failure of the take: " + e);
            }

            if (failure == null)
                failure = outcome.FirstFailure;

            if (failure != null)
            {
                // One alert for the request, for a failure and for a refusal alike: the viewer saw the objects vanish and they come
                // back. The asset service's failure was told where it happened.
                try
                {
                    if (!(failure is AssetServerException))
                        InventoryWriteGuard.Failed(x.remoteClient, "Taking objects " + Ids(x.objectGroups) + " (" + outcome.Stored.Count + " of " + x.objectGroups.Count + " stored)");
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[SCENE]: The viewer could not be told that objects {0} were not taken ({1})", Ids(x.objectGroups), e.GetType().Name);
                }
            }

            if (!x.permissionToDelete)
                return;

            // DeleteToInventory told the viewers that all of the objects had gone: only an object whose copy was stored leaves the
            // scene, and every other one is put back. A no-copy object is never in two places and never invisible.
            List<SceneObjectGroup> stored = outcome.Stored.ToList();
            foreach (SceneObjectGroup group in x.objectGroups.Where(g => !stored.Contains(g)))
            {
                try
                {
                    group.RestoreAfterFailedDerez();
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[SCENE]: Object {0} could not be put back after its take failed ({1})", group.UUID, e.GetType().Name);
                }
            }

            if (stored.Count == 0)
                return;

            try
            {
                m_scene.DeleteSceneObjects(stored, false);
            }
            catch (Exception e)
            {
                // One object's delete must not leave the others stored and still in the scene: each is deleted on its own now.
                m_log.ErrorFormat("[SCENE]: Deleting the taken objects {0} failed together ({1}); deleting them one at a time", Ids(stored), e.GetType().Name);
                foreach (SceneObjectGroup group in stored)
                {
                    try
                    {
                        m_scene.DeleteSceneObjects(new List<SceneObjectGroup> { group }, false);
                    }
                    catch (Exception e2)
                    {
                        m_log.ErrorFormat("[SCENE]: Object {0} was stored but could not be deleted from the scene ({1})", group.UUID, e2.GetType().Name);
                    }
                }
            }
        }

        /// <summary>
        /// Move the next object in the queue to inventory.  Then delete it properly from the scene.
        /// </summary>
        /// <returns></returns>
        public bool InventoryDeQueueAndDelete()
        {
            DeleteToInventoryHolder x = null;            
 
            try
            {
                lock (m_inventoryDeletes)
                {
                    int left = m_inventoryDeletes.Count;
                    if (left > 0)
                    {
                        x = m_inventoryDeletes.Dequeue();
                    }
                }

                if (x != null)
                {
                    FinishTake(x);
                    return true;
                }   
                
            }
            catch (Exception e)
            {
                // We can't put the object group details in here since the root part may have disappeared (which is where these sit).
                // FIXME: This needs to be fixed.
                m_log.ErrorFormat("[SCENE]: Queued sending of scene objects {0} to inventory failed ({1})", x != null ? Ids(x.objectGroups) : "unavailable", e.GetType().Name);
            }

            return false;
        }        
    }
}
