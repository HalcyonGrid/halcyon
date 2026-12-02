using System.Linq;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>Why a viewer's request to mark an object animated was refused.</summary>
    public enum AnimatedMeshRefusal
    {
        None,
        /// <summary>The region does no animated mesh.</summary>
        Disabled,
        /// <summary>The prim is not the root of its linkset: only the root's parameter means anything.</summary>
        NotRoot,
        /// <summary>The object is worn, and its wearer already wears as many animated objects as the region allows.</summary>
        TooManyAttachments,
        /// <summary>The object is certainly over the triangle budget.</summary>
        OverBudget,
        /// <summary>The root prim is not a mesh, or its mesh has no known vertex count (a stored mesh whose data has not been read).</summary>
        NotMesh,
    }

    /// <summary>
    /// What the region requires before it marks an object as animated mesh (handoff brief 15 session 2). The viewer's own checkbox applies the same limits (it greys out for an object over
    /// the budget or an avatar at the attachment limit), so a well-behaved viewer never asks for what is refused here; the region does not take the viewer's word for it, because the request
    /// comes from the client. Who may ask is decided before this by the scene's edit permission (<c>CanEditObject</c> with the modify right): nobody can mark an object that is not theirs to edit.
    /// </summary>
    public static class AnimatedObjectRules
    {
        public static AnimatedMeshRefusal CheckEnable(Scene scene, SceneObjectGroup group, SceneObjectPart part, AnimatedObjectSettings settings)
        {
            if (!settings.Enabled)
                return AnimatedMeshRefusal.Disabled;

            if (group.RootPart != part)
                return AnimatedMeshRefusal.NotRoot;

            // Only a mesh is an animated object, so the triangle budget below can be checked: a plain prim marked animated would be a skeleton nobody paid for, and the region cannot
            // count it. A mesh whose vertex count is not known (a stored one whose data has not been read) cannot be checked either, so it is refused until it is.
            if (!part.Shape.SculptEntry || part.Shape.SculptType != (byte)SculptType.Mesh || part.Shape.VertexCount <= 0)
                return AnimatedMeshRefusal.NotMesh;

            if (group.IsAttachment)
            {
                ScenePresence wearer = scene.GetScenePresence(group.OwnerID);
                if (wearer != null)
                {
                    int worn = wearer.GetAttachments().Count(a => a != group && a.RootPart.Shape.AnimatedMeshEnabled);
                    if (worn >= settings.MaxAgentAttachments)
                        return AnimatedMeshRefusal.TooManyAttachments;
                }
            }

            if (MinimumTriangles(group) > settings.MaxTriangles)
                return AnimatedMeshRefusal.OverBudget;

            return AnimatedMeshRefusal.None;
        }

        /// <summary>
        /// The fewest triangles the linkset's meshes can have at their highest level of detail. The region keeps each mesh's vertex count (stored when the mesh is rezzed, from the high level
        /// of detail), not its triangle count, and a vertex belongs to at least one triangle that has three, so a mesh has at least a third as many triangles as vertices. The viewer counts
        /// the real number; this is a floor under it, so an object it refuses here is over the budget by any count and one it accepts may still be over by the viewer's.
        /// </summary>
        public static long MinimumTriangles(SceneObjectGroup group)
        {
            long vertices = 0;
            foreach (SceneObjectPart part in group.GetParts())
            {
                if (part.Shape.SculptType == (byte)SculptType.Mesh && part.Shape.VertexCount > 0)
                    vertices += part.Shape.VertexCount;
            }
            return (vertices + 2) / 3;
        }
    }
}
