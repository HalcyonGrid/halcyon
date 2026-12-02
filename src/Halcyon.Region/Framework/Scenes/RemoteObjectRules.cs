using System;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What a region requires of an object (or an attachment) that another region sends it (handoff brief 64 stage b, item 5). The sender is a region holding the grid key, which proves nothing about
    /// what it sends, so what arrives is bounded before it is built, stripped of what the receiver must not run, and checked against what the receiver itself can know.
    /// </summary>
    public static class RemoteObjectRules
    {
        /// <summary>
        /// The most parts (prims) of one object that a region accepts from the wire: the grid's own ceiling, the largest linkset <c>InterregionBodySizeTests</c> measures. It is checked on the
        /// serialised form, before any part is built (a body of the bound's size cannot make the region allocate the parts of a million-prim object).
        /// </summary>
        public const int MaxParts = 256;

        /// <summary>The most attachments of one avatar that a child agent update may carry (the same ceiling the resources capability uses).</summary>
        public const int MaxAttachments = 255;

        /// <summary>
        /// Drops the compiled scripts a message carried. A script that arrives as bytecode would be run as the sender wrote it, and Phlox has no verifier for bytecode: the receiving region
        /// loads the script from its asset and compiles it itself (the script state, which is data for that script, still crosses). The compatibility cost is one compile of each script
        /// the region has not run before, after the object has arrived.
        /// </summary>
        public static void DropWireBytecode(SceneObjectGroup group)
        {
            foreach (SceneObjectPart part in group.GetParts())
                part.SerializedScriptByteCode = null;
        }

        /// <summary>
        /// Null when the object can be considered, else the reason (for the log, never the sender): it has an owner, and a root part. The owner's existence is checked by
        /// <see cref="Scene.AuthorizeUserObject"/>, which needs the user service.
        /// </summary>
        public static string CheckStructure(SceneObjectGroup group)
        {
            if (group == null || group.RootPart == null)
                return "no root part";
            if (group.OwnerID == UUID.Zero)
                return "no owner";
            return null;
        }
    }
}
