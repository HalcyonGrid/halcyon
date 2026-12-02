using System;
using System.Collections.Generic;
using System.Numerics;
using JoltPhysicsSharp;

namespace Halcyon.Physics.Tests.Spike79
{
    /// <summary>
    /// The candidate air model of brief 79 (spike S4), for the spikes only. Every face of a body is a flat plate: the face feels the pressure
    /// of its own velocity into the air (v + w x r - wind) along its normal, 1/2 rho Cp A (u.n)^2, on its leeward side nothing; a skin friction
    /// along it, 1/2 rho Cf A |u_t| u_t; together they give drag, lift, the torque that turns an arrow and spin decay. A spinning round body adds
    /// a Magnus force. Air density follows the International Standard Atmosphere from sea level. The force never removes more than the body's
    /// speed relative to the air in one step, and the turn it gives never more than the flow can turn the body's reach.
    /// </summary>
    internal sealed class AirModel
    {
        /// <summary>The pressure coefficient of a face square to the flow: a flat plate's drag coefficient (sourced in ADR physics/0007).</summary>
        public float Cp = 1.17f;

        /// <summary>The skin friction coefficient of a face (turbulent flat plate, order of magnitude; sourced in ADR physics/0007).</summary>
        public float Cf = 0.005f;

        public bool Magnus = true;
        public bool Guard = true;

        /// <summary>When set, the air's density everywhere (a terminal-velocity test at a fixed density).</summary>
        public float? FixedDensity;

        public float SeaLevel = SpikeWorld.Ground;
        public Vector3 Wind;

        /// <summary>When set, a face whose centre is below this height is in the sea: seawater's density, and the current for the air's velocity (spike S5).</summary>
        public float? WaterSurface;
        public float WaterDensity = 1025f;
        public Vector3 Current;

        /// <summary>The ISA troposphere (to 11 km) and lower stratosphere (isothermal above), kg/m^3, h above sea level.</summary>
        public static float IsaDensity(float h)
        {
            const double T0 = 288.15, L = 0.0065, Rs = 287.05287, G0 = 9.80665, Rho0 = 1.225;
            h = Math.Max(h, -1000f);
            if (h <= 11000f)
            {
                return (float)(Rho0 * Math.Pow(1.0 - L * h / T0, G0 / (Rs * L) - 1.0));
            }

            double rho11 = Rho0 * Math.Pow(1.0 - L * 11000.0 / T0, G0 / (Rs * L) - 1.0);
            return (float)(rho11 * Math.Exp(-G0 * (h - 11000.0) / (Rs * 216.65)));
        }

        public float DensityAt(float z) => FixedDensity ?? IsaDensity(z - SeaLevel);

        public struct Face
        {
            /// <summary>In the body's frame, from the body's origin</summary>
            public Vector3 Centre;
            public Vector3 Normal;
            public float Area;
        }

        public sealed class Body
        {
            public BodyID Id;
            public float Mass;
            public float Volume;
            public List<Face> Faces = new List<Face>();

            /// <summary>For the Magnus force: a round body's radius (0: none)</summary>
            public float MagnusRadius;
            public float LastGravityFactor = 1f;
        }

        public static void AddBoxFaces(List<Face> faces, Vector3 half, Vector3 offset)
        {
            Vector3[] axes = { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
            float[] h = { half.X, half.Y, half.Z };
            for (int i = 0; i < 3; i++)
            {
                float area = 4f * h[(i + 1) % 3] * h[(i + 2) % 3];
                faces.Add(new Face { Centre = offset + axes[i] * h[i], Normal = axes[i], Area = area });
                faces.Add(new Face { Centre = offset - axes[i] * h[i], Normal = -axes[i], Area = area });
            }
        }

        /// <summary>A sphere's hull as a UV sphere of flat triangles (what a convex hull of a meshed sphere is).</summary>
        public static void AddSphereHullFaces(List<Face> faces, float r, int slices = 16, int stacks = 8)
        {
            Vector3 P(int i, int j)
            {
                double theta = Math.PI * j / stacks, phi = 2 * Math.PI * i / slices;
                return new Vector3((float)(r * Math.Sin(theta) * Math.Cos(phi)), (float)(r * Math.Sin(theta) * Math.Sin(phi)), (float)(r * Math.Cos(theta)));
            }

            void Tri(Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 cross = Vector3.Cross(b - a, c - a);
                float len = cross.Length();
                if (len < 1e-9f) return;
                Vector3 n = cross / len;
                Vector3 centre = (a + b + c) / 3f;
                if (Vector3.Dot(n, centre) < 0) n = -n;
                faces.Add(new Face { Centre = centre, Normal = n, Area = 0.5f * len });
            }

            for (int j = 0; j < stacks; j++)
            {
                for (int i = 0; i < slices; i++)
                {
                    Vector3 a = P(i, j), b = P(i + 1, j), c = P(i + 1, j + 1), d = P(i, j + 1);
                    Tri(a, b, c);
                    Tri(a, c, d);
                }
            }
        }

        /// <summary>Applies the air to a body for one step of <paramref name="dt"/> (as impulses before the step) and sets its gravity factor for air buoyancy.</summary>
        public void Apply(BodyInterface bodies, Body body, float dt, bool buoyancy = true)
        {
            Vector3 pos = bodies.GetPosition(body.Id);
            Quaternion rot = bodies.GetRotation(body.Id);
            Vector3 com = bodies.GetCenterOfMassPosition(body.Id);
            Vector3 v = bodies.GetLinearVelocity(body.Id);
            Vector3 w = bodies.GetAngularVelocity(body.Id);
            float rho = DensityAt(com.Z);

            Vector3 force = Vector3.Zero, torque = Vector3.Zero;
            float reach = 0f;
            foreach (Face f in body.Faces)
            {
                Vector3 r = Vector3.Transform(f.Centre, rot) + pos - com;
                reach = Math.Max(reach, r.Length());
                Vector3 n = Vector3.Transform(f.Normal, rot);
                bool wet = WaterSurface.HasValue && (com + r).Z < WaterSurface.Value;
                float fluid = wet ? WaterDensity : rho;
                Vector3 u = v + Vector3.Cross(w, r) - (wet ? Current : Wind);
                float un = Vector3.Dot(u, n);
                Vector3 ff = Vector3.Zero;
                if (un > 0f)
                {
                    ff -= 0.5f * fluid * Cp * f.Area * un * un * n;
                }

                Vector3 ut = u - un * n;
                ff -= 0.5f * fluid * Cf * f.Area * ut.Length() * ut;
                force += ff;
                torque += Vector3.Cross(r, ff);
            }

            Vector3 uc = v - (WaterSurface.HasValue && com.Z < WaterSurface.Value ? Current : Wind);
            if (Magnus && body.MagnusRadius > 0f && uc.LengthSquared() > 1e-6f && w.LengthSquared() > 1e-6f)
            {
                // Sawicki, Hubbard and Stronge (2003): C_L = 1.5 S for S < 0.1, 0.09 + 0.6 S above, S = r w / v.
                float speed = uc.Length();
                Vector3 axis = Vector3.Cross(w, uc);
                float wPerp = axis.Length() / speed;
                float s = body.MagnusRadius * wPerp / speed;
                float cl = s < 0.1f ? 1.5f * s : 0.09f + 0.6f * s;
                float area = MathF.PI * body.MagnusRadius * body.MagnusRadius;
                if (axis.LengthSquared() > 0f) force += 0.5f * rho * area * cl * speed * speed * Vector3.Normalize(axis);
            }

            if (Guard)
            {
                // Never more than the body's speed relative to the air in one step.
                float dv = force.Length() * dt / body.Mass;
                float limit = uc.Length();
                if (dv > limit && dv > 0f) force *= limit / dv;

                Matrix4x4 invI = bodies.GetInverseInertia(body.Id);
                Vector3 dw = Vector3.Transform(torque * dt, invI);
                float wLimit = Math.Max(w.Length(), reach > 0f ? limit / reach : 0f);
                float dwl = dw.Length();
                if (dwl > wLimit && dwl > 0f) torque *= wLimit / dwl;
            }

            bodies.AddImpulse(body.Id, force * dt);
            bodies.AddAngularImpulse(body.Id, torque * dt);

            if (buoyancy)
            {
                // Air buoyancy as a gravity factor: rho_air V / m of gravity taken away; changed only when it moves by more than 0.1%.
                float factor = 1f - rho * body.Volume / body.Mass;
                if (Math.Abs(factor - body.LastGravityFactor) > 0.001f)
                {
                    bodies.SetGravityFactor(body.Id, factor);
                    body.LastGravityFactor = factor;
                }
            }
        }
    }
}
