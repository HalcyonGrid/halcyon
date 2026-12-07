using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What the region left does with the answer to a crossing's child agent update, as far as the authority epoch goes (ADR 0045 point 1, ADR 0047 point 7, handoff brief 63c-2).</summary>
    public static class CrossingEpoch
    {
        /// <summary>
        /// Settles the epoch the update carried once the answer is known, and says whether the controls are forwarded to the region entered. A region that took the crossing and did <b>not</b> acknowledge the
        /// epoch is of the previous minor (or took no new epoch): the crossing is of today's kind, nothing is forwarded, and the avatar's chain of epochs ends here (the record is forgotten, so the next
        /// crossing between regions of this minor starts afresh). A crossing that failed keeps its epoch: the region entered may have taken it after all, and a retry is one higher.
        /// </summary>
        public static bool AfterAnswer(ScenePresence agent, AgentData sent, ChildAgentUpdate2Response answer)
        {
            if (answer != ChildAgentUpdate2Response.Ok)
                return false;

            if (!sent.AuthorityEpochTaken)
            {
                agent.Authority.Forget();
                return false;
            }

            return true;
        }
    }
}
