using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;

namespace Halcyon.Testing
{
    /// <summary>
    /// A keyframed motion on a prim in a scene, built as <c>llSetKeyframedMotion</c> builds one for <c>KFM_DATA, KFM_TRANSLATION</c> (a position list, no rotation list), stepped one frame at a time, and what the region logs
    /// about it. The keyframes are short so that a test runs a motion to its end in a fraction of a second; the region times a motion with the wall clock, so a step sleeps between frames.
    /// </summary>
    public static class KeyframedMotionKit
    {
        /// <summary>The time of one keyframe.</summary>
        public static readonly TimeSpan KeyframeTime = TimeSpan.FromMilliseconds(40);

        /// <summary>The distance of one keyframe, along X.</summary>
        public const float KeyframeDistance = 1f;

        /// <summary>One parcel under the whole region, which a prim needs to be moved in a scene.</summary>
        public static void GiveOneParcel(Scene scene)
        {
            scene.LandChannel = new OneParcel(new Halcyon.Region.CoreModules.World.Land.LandObject(UUID.Random(), false, scene));
        }

        private sealed class OneParcel : NoParcelsLandChannel
        {
            private readonly Halcyon.Region.Framework.Interfaces.ILandObject m_land;
            public OneParcel(Halcyon.Region.Framework.Interfaces.ILandObject land) { m_land = land; }
            public override Halcyon.Region.Framework.Interfaces.ILandObject GetLandObject(float x, float y) { return m_land; }
        }

        /// <summary>A prim in the scene at a position. It is a scripted-looking prim with nothing running in it.</summary>
        public static SceneObjectGroup Group(Scene scene, Vector3 position, string name = "Motion")
        {
            SceneObjectGroup group = new SceneObjectGroup(SceneUtil.RandomSOP(name, (uint)Random.Shared.Next(1000, 1000000)));
            scene.AddNewSceneObject(group, false);
            group.SetAbsolutePosition(position, false);
            return group;
        }

        /// <summary>
        /// The animation <c>llSetKeyframedMotion</c> makes for <paramref name="count"/> translations of <see cref="KeyframeDistance"/> along X, in a mode, from the prim's own position: no rotation list, and a reverse motion
        /// starting at its last keyframe.
        /// </summary>
        public static KeyframeAnimation Animation(SceneObjectGroup group, KeyframeAnimation.Modes mode, int count)
        {
            return new KeyframeAnimation
            {
                CurrentMode = mode,
                PositionList = Enumerable.Repeat(new Vector3(KeyframeDistance, 0f, 0f), count).ToArray(),
                RotationList = null,
                TimeList = Enumerable.Repeat(KeyframeTime, count).ToArray(),
                CurrentAnimationPosition = mode == KeyframeAnimation.Modes.Reverse ? count - 1 : 0,
                InitialPosition = group.AbsolutePosition,
                InitialRotation = group.RootPart.RotationOffset,
            };
        }

        /// <summary>Starts a motion as <c>llSetKeyframedMotion</c> does.</summary>
        public static KeyframeAnimation Play(SceneObjectGroup group, KeyframeAnimation.Modes mode, int count)
        {
            KeyframeAnimation animation = Animation(group, mode, count);
            group.AddKeyframedMotion(animation, KeyframeAnimation.Commands.Play);
            return animation;
        }

        /// <summary>Runs the scene's frame event <paramref name="frames"/> times, pausing between them so the wall clock moves.</summary>
        public static void Step(Scene scene, int frames, int pauseMilliseconds = 15)
        {
            for (int i = 0; i < frames; i++)
            {
                scene.EventManager.TriggerOnFrame();
                Thread.Sleep(pauseMilliseconds);
            }
        }

        /// <summary>Steps until a motion of <paramref name="count"/> keyframes has had time to end, and then some.</summary>
        public static void RunToTheEnd(Scene scene, int count)
        {
            Step(scene, 20 + 8 * count);
        }

        /// <summary>The animation as the region's store keeps it: through the serializer that writes the <c>KeyframeAnimation</c> column and the one that reads it.</summary>
        public static KeyframeAnimation Persisted(KeyframeAnimation animation)
        {
            SerializationEngine engine = new SerializationEngine();
            return engine.MiscObjectSerializer.DeserializeKeyframeAnimationFromBytes(engine.MiscObjectSerializer.SerializeKeyframeAnimationToBytes(animation));
        }

        /// <summary>
        /// A restart of the region for one prim: the old prim stops running its motion, a new one stands where the old one did with the stored animation, and the scene restores it as it restores a prim it loaded
        /// from the store.
        /// </summary>
        public static SceneObjectGroup Restart(Scene scene, SceneObjectGroup old, KeyframeAnimation stored)
        {
            old.AddKeyframedMotion(null, KeyframeAnimation.Commands.Pause);
            SceneObjectGroup group = new SceneObjectGroup(SceneUtil.RandomSOP(old.Name, (uint)Random.Shared.Next(1000, 1000000)));
            group.RootPart.KeyframeAnimation = stored;
            group.RootPart.Name = old.RootPart.Name;
            scene.AddRestoredSceneObject(group, true, true);
            group.SetAbsolutePosition(old.AbsolutePosition, false);
            return group;
        }

        /// <summary>Collects what the region assembly logs, at every level, until it is disposed.</summary>
        public sealed class Log : IDisposable
        {
            private readonly Hierarchy m_repository;
            private readonly MemoryAppender m_appender = new MemoryAppender();
            private readonly Level m_previousLevel;

            public Log()
            {
                m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(SceneObjectGroup).Assembly);
                m_previousLevel = m_repository.Root.Level;
                m_appender.ActivateOptions();
                m_repository.Root.AddAppender(m_appender);
                m_repository.Root.Level = Level.All;
                m_repository.Configured = true;
            }

            /// <summary>Every line about a keyframed motion at warning level or above, with its exception if it has one.</summary>
            public IReadOnlyList<string> KeyframeProblems
            {
                get
                {
                    return m_appender.GetEvents()
                        .Where(e => e.Level >= Level.Warn && e.RenderedMessage != null && e.RenderedMessage.Contains("[KeyframeAnimation]"))
                        .Select(e => e.Level + " " + e.RenderedMessage + (e.ExceptionObject != null ? " " + e.ExceptionObject : ""))
                        .ToList();
                }
            }

            public void Dispose()
            {
                m_repository.Root.RemoveAppender(m_appender);
                m_repository.Root.Level = m_previousLevel;
            }
        }
    }
}
