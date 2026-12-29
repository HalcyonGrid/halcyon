using System;
using System.Collections.Generic;
using System.Numerics;
using JoltPhysicsSharp;

namespace Halcyon.Physics
{
    /// <summary>
    /// The ground is solid. Jolt's height field is a surface with nothing behind it: a contact pushes a body out by its shortest way, and for a body that is as deep in the surface as it is thick that way is
    /// down, so a thin body that gets that deep is pushed through and falls for ever. Here everything below the surface is inside the ground, at any depth, and a body found there is put back on it.
    /// </summary>
    public partial class JoltPrim
    {
        /// <summary>
        /// How deep in the ground a body may be before it is put back, as a share of its inner radius (half its thinnest part's thickness). It is the share a body moves in one step without Jolt casting its
        /// shape ahead of it (PhysicsSettings.LinearCastThreshold), so what a landing or a push gives is left to the contact solver, and it is less than the whole, where a contact turns round.
        /// </summary>
        private const float DEEP_IN_THE_GROUND = 0.75f;

        /// <summary>What is left in contact with the ground when a body is put back on it, m: about what the solver leaves a resting body (<see cref="JoltWorldLimits.PenetrationSlop"/>), so that it rests or slides on and does not drop.</summary>
        private const float LEFT_IN_CONTACT = 0.002f;

        /// <summary>The least vertical move the test for "too deep" tries: over the depth a body rests at, so that the ground it stands on does not count when a slope beside it is looked at.</summary>
        private const float OVER_RESTING_CONTACT = 0.004f;

        private const int GROUND_DIRECTIONS = 12;

        private static readonly CollisionFilter s_groundFilter = new CollisionFilter(ContactNotify.None, ShapeCommand.None, CollisionGroupFlag.Ground);

        [ThreadStatic]
        private static List<Vector3> t_directions;

        /// <summary>
        /// Puts a body that is in the ground, or under it, back on its surface by the least move, and takes from its velocity the part that goes into the ground: it slides, rolls or rests on from there. A body
        /// that is over the ground, or in contact with it as a resting, rolling or landing one is, is left alone, and so is one that does not collide with the ground (volume detect) or has none under it.
        /// </summary>
        /// <returns>Whether the body was moved.</returns>
        internal bool KeepOutOfTheGround()
        {
            TerrainSurface ground = _scene.World.Ground;
            if (ground == null || !_hasBody || _compound == null) return false;
            if (CollisionGroup.Decide(ContactFilter, s_groundFilter) != ContactDecision.Resolve) return false;

            float inner = _compound.InnerRadius;
            if (!(inner > 0f && inner < 1e6f)) return false;   // no shape in it

            Vector3 position = Bodies.GetPosition(_body);
            System.Numerics.Quaternion rotation = Bodies.GetRotation(_body);
            JoltPhysicsSharp.BoundingBox box = _compound.LocalBounds;
            Vector3 centerOfMass = position + Vector3.Transform(_compound.CenterOfMass, rotation);
            Vector3 centre = centerOfMass + Vector3.Transform((box.Min + box.Max) * 0.5f, rotation);
            Vector3 half = (box.Max - box.Min) * 0.5f;
            Vector3 x = Vector3.Transform(new Vector3(half.X, 0f, 0f), rotation), y = Vector3.Transform(new Vector3(0f, half.Y, 0f), rotation), z = Vector3.Transform(new Vector3(0f, 0f, half.Z), rotation);

            if (!float.IsFinite(centre.X + centre.Y + centre.Z)) return false;

            float allowed = DEEP_IN_THE_GROUND * inner;
            List<Vector3> directions = t_directions ??= new List<Vector3>();
            directions.Clear();
            directions.Add(Vector3.UnitZ);   // first: it is what takes a body that lies on the ground out of it
            if (!ground.MayBeDeeperThan(allowed, centre, x, y, z, GROUND_DIRECTIONS, directions)) return false;

            // The planes are only a bound. What decides is the shape: it is too deep if no move of that length takes it out of the ground.
            foreach (Vector3 direction in directions)
            {
                Vector3 move = direction * allowed;
                move.Z = MathF.Max(move.Z, OVER_RESTING_CONTACT);
                if (!IsInTheGround(ground, position + move, rotation)) return false;
            }

            Vector3 extents = Vector3.Abs(x) + Vector3.Abs(y) + Vector3.Abs(z);
            Vector3 way = Vector3.UnitZ;
            float least = LeastMoveOut(ground, position, rotation, Vector3.UnitZ, MathF.Max(ground.Highest - (centre.Z - extents.Z), 0f) + allowed);
            if (least == float.MaxValue) return false;

            foreach (Vector3 direction in directions)
            {
                // Sideways only as far as the body is large: out of a bank it has gone into, not through a hill it is under.
                float most = MathF.Min(least, half.Length());
                if (direction == Vector3.UnitZ) continue;

                float length = LeastMoveOut(ground, position, rotation, direction, most);
                if (length < least)
                {
                    least = length;
                    way = direction;
                }
            }

            _scene.PutBackOnTheGround++;
            Vector3 put = position + way * least;
            Bodies.SetPositionAndRotation(_body, put, rotation, IsFreeDynamic ? Activation.Activate : Activation.DontActivate);

            if (IsFreeDynamic)
            {
                Vector3 normal = way;
                float height;
                if (way == Vector3.UnitZ && !ground.TryGetHeight(centre.X, centre.Y, out height, out normal)) normal = way;

                Vector3 velocity = Bodies.GetLinearVelocity(_body);
                float into = Vector3.Dot(velocity, normal);
                if (into < 0f) Bodies.SetLinearVelocity(_body, velocity - into * normal);
            }

            return true;
        }

        /// <summary>
        /// The least move along <paramref name="direction"/> that leaves the body no more than in contact with the ground, to a tenth of a millimetre; <see cref="float.MaxValue"/> when
        /// <paramref name="most"/> does not take it out.
        /// </summary>
        private float LeastMoveOut(TerrainSurface ground, Vector3 position, System.Numerics.Quaternion rotation, Vector3 direction, float most)
        {
            Vector3 from = position + new Vector3(0f, 0f, LEFT_IN_CONTACT);
            if (IsInTheGround(ground, from + direction * most, rotation)) return float.MaxValue;

            float low = 0f, high = most;
            while (high - low > 0.0001f)
            {
                float middle = (low + high) * 0.5f;
                if (middle <= low || middle >= high) break;   // no float between them
                if (IsInTheGround(ground, from + direction * middle, rotation)) low = middle;
                else high = middle;
            }

            return high;
        }

        /// <summary>Whether the body, with its root at a pose, meets the ground's surface or has a piece wholly under it. A piece that does not meet the surface is on one side of it, and any point inside it says which.</summary>
        private bool IsInTheGround(TerrainSurface ground, Vector3 position, System.Numerics.Quaternion rotation)
        {
            if (_scene.World.MeetsTerrain(_compound, position + Vector3.Transform(_compound.CenterOfMass, rotation), rotation)) return true;

            if (_myShape != null && HasAPieceUnder(ground, _myShape, position, rotation)) return true;
            foreach (KeyValuePair<JoltPrim, RelatedShapes> child in _childShapes)
            {
                if (!child.Value.Attached || child.Value.ChildShape == null) continue;

                Vector3 at = position + Vector3.Transform(PhysUtil.OmvVectorToJolt(child.Key.Position), rotation);
                if (HasAPieceUnder(ground, child.Value.ChildShape, at, rotation * PhysUtil.OmvRotationToJolt(child.Key.Rotation))) return true;
            }

            return false;
        }

        private static bool HasAPieceUnder(TerrainSurface ground, PhysicsShape shape, Vector3 position, System.Numerics.Quaternion rotation)
        {
            if (shape.JoltShape == null) return false;

            foreach (Vector3 point in shape.InnerPoints)
            {
                Vector3 at = position + Vector3.Transform(point, rotation);
                float height;
                if (ground.TryGetHeight(at.X, at.Y, out height) && at.Z < height) return true;
            }

            return false;
        }
    }
}
