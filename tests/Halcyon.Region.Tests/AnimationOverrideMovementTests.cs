using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Animation overrides swap animations and nothing else (handoff brief 123 item B9): with every one of the 22 states overridden, a real presence and a real character walk, fly, hover, descend and land, and what
    /// the viewers are told is the override of each state the avatar is in, while the states it passes through, how long it takes and the places it goes through are exactly what they are with no override. The gait
    /// (the realistic physics brief made it come from the leg length) and the flying speed are the character's own and are not read from an animation.
    /// </summary>
    [TestFixture]
    [NonParallelizable]   // the physics gravity is one setting for the process
    public class AnimationOverrideMovementTests
    {
        private const long TicksPerStep = JoltScene.TIMESTEP * TimeSpan.TicksPerMillisecond;
        private const AgentManager.ControlFlags Fly = AgentManager.ControlFlags.AGENT_CONTROL_FLY;
        private const AgentManager.ControlFlags Down = AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG;
        private const AgentManager.ControlFlags Up = AgentManager.ControlFlags.AGENT_CONTROL_UP_POS;
        private const AgentManager.ControlFlags Forward = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;

        /// <summary>The state each movement animation the presence can set belongs to, in Second Life's names.</summary>
        private static readonly Dictionary<string, string> StateOf = new Dictionary<string, string>
        {
            ["CROUCH"] = "Crouching", ["CROUCHWALK"] = "CrouchWalking", ["FALLDOWN"] = "Falling Down", ["FLY"] = "Flying", ["FLYSLOW"] = "FlyingSlow", ["HOVER"] = "Hovering",
            ["HOVER_DOWN"] = "Hovering Down", ["HOVER_UP"] = "Hovering Up", ["JUMP"] = "Jumping", ["LAND"] = "Landing", ["PREJUMP"] = "PreJumping", ["RUN"] = "Running", ["SIT"] = "Sitting",
            ["STAND"] = "Standing", ["STANDUP"] = "Standing Up", ["SOFT_LAND"] = "Soft Landing", ["WALK"] = "Walking",
        };

        private static readonly string[] AllStates =
        {
            "Crouching", "CrouchWalking", "Falling Down", "Flying", "FlyingSlow", "Hovering", "Hovering Down", "Hovering Up", "Jumping", "Landing", "PreJumping", "Running", "Sitting",
            "Sitting on Ground", "Standing", "Standing Up", "Striding", "Soft Landing", "Taking Off", "Turning Left", "Turning Right", "Walking",
        };

        private static readonly string[] Replacements =
        {
            "DANCE1", "DANCE2", "DANCE3", "DANCE4", "DANCE5", "DANCE6", "DANCE7", "DANCE8", "BOW", "CLAP", "HELLO", "KISSMYBUTT", "POINT_ME", "POINT_YOU", "SALUTE", "SHOUT", "TALK", "TYPE",
            "WHISTLE", "YES_HEAD", "NO_HEAD", "WINK_HOLLYWOOD",
        };

        private sealed class Run
        {
            public Scene Scene;
            public MockClientAPI Client;
            public ScenePresence Presence;
            public long Clock = 1000000;
            public long AnimationClock = 5000000000L;
            public uint Frame = 1;
            public readonly List<(string State, UUID Playing, UUID StateDefault, Vector3 Position)> Steps = new List<(string, UUID, UUID, Vector3)>();
            public JoltCharacter Character => Presence.PhysicsActor;
        }

        private static Run Begin(bool overridden)
        {
            AnimationTable.Load();
            Run r = new Run();
            r.Scene = SceneHelper.CreateFullScene(19381, 1000, 1000);
            ((JoltScene)r.Scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref r.Clock);
            r.Client = new MockClientAPI { AgentId = UUID.Random() };
            r.Presence = new ScenePresence(r.Scene, 256f, r.Client) { UUID = r.Client.AgentId, IsChildAgent = false };
            new SceneViewModule().AddRegion(r.Scene);
            typeof(ScenePresence).GetField("m_sceneView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(r.Presence, new SceneView(r.Presence, false));
            r.Presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            r.Presence.AnimationClock = () => Interlocked.Read(ref r.AnimationClock);
            float ground = (float)r.Scene.Heightmap[128, 128];
            r.Presence.AbsolutePosition = new Vector3(128f, 128f, ground + 1.5f);
            r.Presence.AddToPhysicalScene(false);
            if (overridden)
            {
                for (int i = 0; i < AllStates.Length; i++)
                    Assert.That(r.Presence.SetAnimationOverride(AllStates[i], AnimationSet.Animations.AnimsUUID[Replacements[i]], Replacements[i].ToLowerInvariant(), UUID.Random()), Is.Empty);
            }

            return r;
        }

        private static void Step(Run r)
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                ((JoltScene)r.Scene.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                {
                    Interlocked.Add(ref r.Clock, JoltScene.TIMESTEP);
                    Interlocked.Add(ref r.AnimationClock, TicksPerStep);
                    scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, r.Frame++, false);
                    done.Set();
                }));
                Assert.That(done.Wait(30000), Is.True, "the physics step did not run");
            }

            r.Presence.UpdateMovement();
            r.Presence.UpdateMovementAnimations();
            UUID stateDefault = r.Presence.Animations.StateAnimationID;
            string movement = AnimationSet.Animations.AnimsNames.TryGetValue(stateDefault, out string n) ? n : "?";
            // the state's own name, as llGetAnimation answers it: Taking Off plays Hovering Up's built-in animation but is a state of its own (item B9b), so the animation alone does not name it
            string named = r.Presence.Animations.StateName;
            r.Steps.Add((!string.IsNullOrEmpty(named) ? named : StateOf.TryGetValue(movement, out string state) ? state : movement, r.Presence.Animations.DefaultAnimation.AnimID, stateDefault, r.Presence.AbsolutePosition));
        }

        private static void Update(Run r, AgentManager.ControlFlags flags)
        {
            Quaternion rotation = Quaternion.Identity;
            r.Presence.HandleAgentUpdate(r.Client, new AgentUpdateArgs
            {
                AgentID = r.Client.AgentId, BodyRotation = rotation, HeadRotation = rotation, ControlFlags = (uint)flags, Far = 64f,
                CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ,
            });
            r.Presence.UpdateMovement();
        }

        private static void Hold(Run r, AgentManager.ControlFlags flags, int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                if (i % 3 == 0)
                    Update(r, flags);
                Step(r);
            }
        }

        /// <summary>Stands, walks, stops, takes off, flies forward, hovers, comes down with the down key and stands on the ground again.</summary>
        private static Run Journey(bool overridden)
        {
            Run r = Begin(overridden);
            Update(r, 0);
            for (int i = 0; i < 120; i++) Step(r);
            Hold(r, Forward, 90);
            Hold(r, 0, 40);
            Hold(r, Fly | Up, 120);
            Hold(r, Fly | Forward, 60);
            Hold(r, Fly, 60);
            Hold(r, Fly | Down, 300);
            Hold(r, Down, 20);
            Hold(r, 0, 120);
            return r;
        }

        [Test]
        public void EveryStateThePresencePassesThroughPlaysItsOverrideAndTheMovementIsTheSame()
        {
            Run plain = Journey(overridden: false);
            Run replaced = Journey(overridden: true);
            try
            {
                Assert.That(replaced.Steps.Count, Is.EqualTo(plain.Steps.Count));
                string[] plainStates = plain.Steps.Select(s => s.State).ToArray();
                string[] replacedStates = replaced.Steps.Select(s => s.State).ToArray();
                Assert.That(replacedStates, Is.EqualTo(plainStates), "the states the avatar goes through, step by step, are those of the same journey with no override");
                Assert.That(plainStates.Distinct().Count(), Is.GreaterThanOrEqualTo(6), "the setup: the journey passes through several states: " + string.Join(", ", plainStates.Distinct()));

                for (int i = 0; i < replaced.Steps.Count; i++)
                {
                    int state = Array.IndexOf(AllStates, replaced.Steps[i].State);
                    Assert.That(state, Is.GreaterThanOrEqualTo(0), "step " + i + ": a state of the table: " + replaced.Steps[i].State);
                    Assert.That(replaced.Steps[i].Playing, Is.EqualTo(AnimationSet.Animations.AnimsUUID[Replacements[state]]), "step " + i + ": " + replaced.Steps[i].State);
                    Assert.That(plain.Steps[i].Playing, Is.EqualTo(plain.Steps[i].StateDefault), "step " + i + ": with no override the state's default plays");
                    Assert.That(Vector3.Distance(replaced.Steps[i].Position, plain.Steps[i].Position), Is.LessThan(0.01f), "step " + i + ": the avatar is where it is without the override (an override swaps animations, never speeds)");
                }
            }
            finally
            {
                SceneHelper.TearDownScene(plain.Scene);
                SceneHelper.TearDownScene(replaced.Scene);
            }
        }
    }
}
