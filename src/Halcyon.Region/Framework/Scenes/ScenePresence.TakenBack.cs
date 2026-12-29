using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    // An avatar whose crossing or teleport failed after it was made a child agent here, and that this region takes back (ADR 0045 point 6).
    public partial class ScenePresence
    {
        /// <summary>What a root loses when it is made a child agent and needs again if it is taken back.</summary>
        private sealed record RootBefore(AgentInRegionFlags Arrived, bool Flying, List<ScriptControllers> Controls, List<AvatarRemotePresence> Neighbours);

        private RootBefore m_rootBefore;

        /// <summary>Remembers, before anything is taken from the root, what <see cref="TakeBackAsRoot"/> gives back.</summary>
        private void RememberTheRoot()
        {
            if (m_isChildAgent)
                return;

            List<ScriptControllers> controls;
            lock (m_scriptedcontrols)
                controls = m_scriptedcontrols.Values.ToList();
            m_rootBefore = new RootBefore(AgentInRegion, PhysicsActor?.Flying ?? false, controls, RemotePresences.GetEstablishedRemotePresenceList());
        }

        /// <summary>
        /// Makes the avatar a root here again after it was made a child agent for a crossing or a teleport that failed. No viewer arrives to complete it (its viewer never left), so all that an arrival does is done here: it
        /// gets a body, it is as far into the region as it was, so that it is shown and may leave again, the scripts of its attachments hold the controls they held, its viewer's connections to the neighbours are its own again, and its own viewer and the others are sent it under its new
        /// local id. An avatar that sat stands where its seat was: the object has crossed.
        /// </summary>
        internal void TakeBackAsRoot(Vector3 position)
        {
            RootBefore before = m_rootBefore;   // read before MakeRootAgent, which drops it

            if (before != null)
                RemotePresences.ResumePresences(before.Neighbours);   // before the root is announced, which connects the viewer to every neighbour it has no presence on

            SceneObjectPart parent = MakeRootAgent(position);
            PostProcessMakeRootAgent(parent, before?.Flying ?? false);

            if (before == null)
                return;

            GiveBackControls(before.Controls);
            AgentInRegion |= before.Arrived;   // added to what is there: the background part of an arrival may have gone on while the avatar was a child
            SendInitialData();
        }

        /// <summary>The controls the scripts of the avatar's attachments held: the attachments did not leave, and their scripts are not told that anything was taken from them.</summary>
        private void GiveBackControls(List<ScriptControllers> held)
        {
            HashSet<uint> worn = new HashSet<uint>(GetAttachments().SelectMany(attachment => attachment.GetParts()).Select(part => part.LocalId));
            lock (m_scriptedcontrols)
            {
                foreach (ScriptControllers script in held.Where(script => worn.Contains(script.objID)))
                {
                    m_scriptedcontrols[script.itemID] = script;
                    IgnoredControls |= script.ignoreControls;
                }
            }
        }
    }
}
