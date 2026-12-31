using System.Linq;
using System.Threading;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// A region for the tests of what a script sees of an avatar on a closed parcel (ADR 0049 points 8 and 9): the script tests' region (a script engine, the real compiler and VM) with the privacy tests' land,
    /// a flat ground and a closed parcel over the west 64 m of it (<see cref="Inside"/>), the rest open (<see cref="Outside"/>). An avatar, an object and an attachment are put where a test says; a script's
    /// zone is its object's root position (or its wearer's), an avatar's is the one its parcel gives it.
    /// </summary>
    public abstract class ScriptPrivacyFixture : LslGivingFixture
    {
        /// <summary>A point on the closed parcel, below the line.</summary>
        protected static readonly Vector3 Inside = new Vector3(30f, 128f, 30f);

        /// <summary>A point on the closed parcel above the line (the ground and 50 m): open.</summary>
        protected static readonly Vector3 InsideAbove = new Vector3(30f, 128f, PrivacyWorld.Line + 5f);

        /// <summary>A point on open land.</summary>
        protected static readonly Vector3 Outside = new Vector3(100f, 128f, 30f);

        /// <summary>A second point on open land, away from the first.</summary>
        protected static readonly Vector3 Outside2 = new Vector3(150f, 60f, 30f);

        protected PrivacyWorld Land;
        private uint m_nextLocalId = 81000;

        [SetUp]
        public void SetUpClosedParcel()
        {
            // The viewer's built-in animations are read from a file in the working directory, which a test run does not have: llGetAgentInfo asks for one by name.
            m_addedSitName = AnimationSet.Animations.AnimsUUID.TryAdd("SIT_GROUND_CONSTRAINED", new UUID("1a5fe8ac-a804-8a5d-7cbd-56bd83184568"));
            Land = new PrivacyWorld(World);
            Land.MakeParcel(0, 0, 64, 256, seeAvs: false);
        }

        [TearDown]
        public void TearDownClosedParcel()
        {
            Land.Dispose();
            if (m_addedSitName)
                AnimationSet.Animations.AnimsUUID.Remove("SIT_GROUND_CONSTRAINED");
        }

        private bool m_addedSitName;

        /// <summary>An avatar (a root, with a viewer) at a position, with the data the reads of an avatar answer: a name, a language it shares, a body.</summary>
        protected PrivacyWorld.Avatar Resident(Vector3 position, string first = "Ina", string last = "Inside")
        {
            PrivacyWorld.Avatar avatar = Land.AddAvatar(position, first + " " + last);
            avatar.Presence.Firstname = first;
            avatar.Presence.Lastname = last;
            avatar.Viewer.NameOverride = first + " " + last;
            avatar.Presence.AgentPrefs = new AgentPreferencesData { Language = "en", LanguageIsPublic = true };
            avatar.Presence.SetAlwaysRun = true;
            typeof(ScenePresence).GetField("m_regionHandle", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(avatar.Presence, World.RegionInfo.RegionHandle);   // as a logged-in avatar has it: a read that asks "in this region" compares it
            return avatar;
        }

        /// <summary>An object at a position that a script can run in: in the scene, owned by <paramref name="owner"/> (the fixture's owner when none).</summary>
        protected SceneObjectPart Object(Vector3 position, UUID? owner = null, string name = "Object")
        {
            SceneObjectPart part = SceneUtil.RandomSOP(name, m_nextLocalId++);
            part.OwnerID = owner ?? Owner;
            part.GroupPosition = position;
            World.AddNewSceneObject(new SceneObjectGroup(part), false);
            return part;
        }

        private long m_clock = 1000;
        private uint m_frame = 1;

        /// <summary>Runs physics frames by hand, on the physics thread, as the physics tests do: a test region does not step by itself.</summary>
        protected void StepPhysics(int frames)
        {
            JoltScene physics = (JoltScene)World.PhysicsScene;
            physics.CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                physics.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                {
                    for (int i = 0; i < frames; i++)
                    {
                        Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                        scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_frame++, false);
                    }
                    done.Set();
                }));
                Assert.That(done.Wait(30000), Is.True, "the physics steps did not run");
            }
        }

        /// <summary>Moves an object (its root) as <c>llSetPos</c> or a vehicle does.</summary>
        protected static void MoveObject(SceneObjectPart part, Vector3 position)
        {
            part.ParentGroup.AbsolutePosition = position;
        }

        /// <summary>Seats an avatar on a prim of an object the way the region records it (the prim it sits on): its position is left where it is.</summary>
        protected static void SitOn(ScenePresence avatar, SceneObjectPart seat)
        {
            typeof(ScenePresence).GetField("m_requestedSitTargetUUID", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(avatar, seat.UUID);
        }

        /// <summary>Runs one expression in a script of the host and returns what it answered, as a string: the expression is of any type, made a string by the script.</summary>
        protected string Ask(SceneObjectPart host, string expression)
        {
            Interpreter run = Run(host, "string r; default { state_entry() { r = " + expression + "; } }");
            return (string)run.ScriptState.Globals[0];
        }

        /// <summary>The global string of a script that ran, for tests that read more than one.</summary>
        protected static string Text(Interpreter run, int index)
        {
            return (string)run.ScriptState.Globals[index];
        }

        /// <summary>The names of the events a sensor (or a bot's) posted to the script, in order, with what each detected.</summary>
        protected System.Collections.Generic.List<(string Name, UUID[] Keys)> SensorEvents()
        {
            return Engine.PostedScriptEvents
                .Where(e => e.Event.EventName == "sensor" || e.Event.EventName == "no_sensor")
                .Select(e => (e.Event.EventName, (e.Event.DetectParams ?? new DetectParams[0]).Select(d => d.Key).Where(k => k != UUID.Zero).ToArray()))
                .ToList();
        }
    }
}
