using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.Compiler;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Game-controller input in the script engine (handoff brief 123 item B8, parity batch S2-4, ADR scripting/0009 points 1, 4, 5, 6 and 11): the 79 constants with Second Life's values, the
    /// <c>game_control</c> event, <c>PERMISSION_GAME_CONTROL</c> (implicit for the wearer and the seated avatar, the viewer's dialog for any other), the three mode functions that read the snapshot queued with
    /// the event, and the one pending event for each avatar and script. Through the real compiler and VM.
    /// </summary>
    [TestFixture]
    public class LslGameControlTests : LslGapFixture
    {
        private int nextLocalId = 95000;

        // ---------------------------------------------------------------- the names

        /// <summary>The ADR's table: the batch's 32 constants (the eight Second Life now marks deprecated stay, with their values) and the 47 the definitions both viewers ship.</summary>
        private static readonly (string Name, int Value)[] Table =
        {
            // the batch of the inventory: six axes
            ("GAME_CONTROL_AXIS_LEFTX", 0), ("GAME_CONTROL_AXIS_LEFTY", 1), ("GAME_CONTROL_AXIS_RIGHTX", 2), ("GAME_CONTROL_AXIS_RIGHTY", 3), ("GAME_CONTROL_AXIS_TRIGGERLEFT", 4), ("GAME_CONTROL_AXIS_TRIGGERRIGHT", 5),
            // twenty-one buttons
            ("GAME_CONTROL_BUTTON_A", 0x1), ("GAME_CONTROL_BUTTON_B", 0x2), ("GAME_CONTROL_BUTTON_X", 0x4), ("GAME_CONTROL_BUTTON_Y", 0x8), ("GAME_CONTROL_BUTTON_BACK", 0x10), ("GAME_CONTROL_BUTTON_GUIDE", 0x20),
            ("GAME_CONTROL_BUTTON_START", 0x40), ("GAME_CONTROL_BUTTON_LEFTSTICK", 0x80), ("GAME_CONTROL_BUTTON_RIGHTSTICK", 0x100), ("GAME_CONTROL_BUTTON_LEFTSHOULDER", 0x200),
            ("GAME_CONTROL_BUTTON_RIGHTSHOULDER", 0x400), ("GAME_CONTROL_BUTTON_DPAD_UP", 0x800), ("GAME_CONTROL_BUTTON_DPAD_DOWN", 0x1000), ("GAME_CONTROL_BUTTON_DPAD_LEFT", 0x2000),
            ("GAME_CONTROL_BUTTON_DPAD_RIGHT", 0x4000), ("GAME_CONTROL_BUTTON_MISC1", 0x8000), ("GAME_CONTROL_BUTTON_PADDLE1", 0x10000), ("GAME_CONTROL_BUTTON_PADDLE2", 0x20000),
            ("GAME_CONTROL_BUTTON_PADDLE3", 0x40000), ("GAME_CONTROL_BUTTON_PADDLE4", 0x80000), ("GAME_CONTROL_BUTTON_TOUCHPAD", 0x100000),
            // the four aliases that were wiki-only, and the permission
            ("GAME_CONTROL_BUTTON_SOUTH", 0x1), ("GAME_CONTROL_BUTTON_EAST", 0x2), ("GAME_CONTROL_BUTTON_WEST", 0x4), ("GAME_CONTROL_BUTTON_NORTH", 0x8), ("PERMISSION_GAME_CONTROL", 0x100000),
            // the five modes
            ("GAME_CONTROL_MODE_AVATAR", 0), ("GAME_CONTROL_MODE_MOUSELOOK", 1), ("GAME_CONTROL_MODE_FLYCAM", 2), ("GAME_CONTROL_MODE_CAPTIVE", 3), ("GAME_CONTROL_MODE_CURSOR", 4),
            // the twelve modal axis indexes
            ("GAME_CONTROL_AXIS_STRAFE", 0), ("GAME_CONTROL_AXIS_ADVANCE", 1), ("GAME_CONTROL_AXIS_TURN", 2), ("GAME_CONTROL_AXIS_LOOK", 3), ("GAME_CONTROL_AXIS_RISE", 4),
            ("GAME_CONTROL_AXIS_TRUCK", 0), ("GAME_CONTROL_AXIS_DOLLY", 1), ("GAME_CONTROL_AXIS_PAN", 2), ("GAME_CONTROL_AXIS_TILT", 3), ("GAME_CONTROL_AXIS_BOOM", 4), ("GAME_CONTROL_AXIS_ROLL", 5),
            ("GAME_CONTROL_AXIS_ZOOM", 6),
            // the twenty-six modal button bits: avatar, captive, mouselook and cursor
            ("GAME_CONTROL_BUTTON_JUMP", 0x1), ("GAME_CONTROL_BUTTON_CROUCH", 0x2), ("GAME_CONTROL_BUTTON_SIT", 0x4), ("GAME_CONTROL_BUTTON_TOGGLE_CURSOR", 0x10), ("GAME_CONTROL_BUTTON_TOGGLE_SPEAK", 0x20),
            ("GAME_CONTROL_BUTTON_TOGGLE_MOUSELOOK", 0x40), ("GAME_CONTROL_BUTTON_TOGGLE_FLYCAM", 0x100), ("GAME_CONTROL_BUTTON_ADVANCE_FORWARD", 0x800), ("GAME_CONTROL_BUTTON_ADVANCE_BACK", 0x1000),
            ("GAME_CONTROL_BUTTON_STRAFE_LEFT", 0x2000), ("GAME_CONTROL_BUTTON_STRAFE_RIGHT", 0x4000),
            // mouselook and cursor add two
            ("GAME_CONTROL_BUTTON_CURSOR_BUTTON_LEFT", 0x200), ("GAME_CONTROL_BUTTON_CURSOR_BUTTON_RIGHT", 0x400),
            // flycam
            ("GAME_CONTROL_BUTTON_ZOOM_OUT", 0x1), ("GAME_CONTROL_BUTTON_PAN_RIGHT", 0x2), ("GAME_CONTROL_BUTTON_PAN_LEFT", 0x4), ("GAME_CONTROL_BUTTON_ZOOM_IN", 0x8), ("GAME_CONTROL_BUTTON_TOGGLE_ALT_ZOOM", 0x10),
            ("GAME_CONTROL_BUTTON_TOGGLE_FOLLOW", 0x40), ("GAME_CONTROL_BUTTON_RESET", 0x80), ("GAME_CONTROL_BUTTON_ROLL_CCW", 0x200), ("GAME_CONTROL_BUTTON_ROLL_CW", 0x400),
            ("GAME_CONTROL_BUTTON_DOLLY_FORWARD", 0x800), ("GAME_CONTROL_BUTTON_DOLLY_BACK", 0x1000), ("GAME_CONTROL_BUTTON_TRUCK_LEFT", 0x2000), ("GAME_CONTROL_BUTTON_TRUCK_RIGHT", 0x4000),
            // the four canonical names of aliases already in the batch
            ("GAME_CONTROL_AXIS_LEFT_TRIGGER", 4), ("GAME_CONTROL_AXIS_RIGHT_TRIGGER", 5), ("GAME_CONTROL_BUTTON_SELECT", 0x10), ("GAME_CONTROL_BUTTON_HOME", 0x20),
        };

        private static int Number(string text)
        {
            return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt32(text.Substring(2), 16) : int.Parse(text, CultureInfo.InvariantCulture);
        }

        [Test]
        public void TheSetIsSeventyNineConstantsEachNamedOnce()
        {
            Assert.That(Table, Has.Length.EqualTo(79), "32 of the batch and 47 of the definitions: 5 modes, 12 modal axes, 26 modal buttons and 4 canonical names");
            Assert.That(Table.Select(c => c.Name), Is.Unique);
        }

        [Test]
        public void EveryConstantHasSecondLifesValueInTheCompilerAndInTheRuntime()
        {
            foreach ((string name, int value) in Table)
            {
                Assert.That(DefaultConstants.Constants.ContainsKey(name), Is.True, name + " is in the compiler's table");
                Assert.That(Number(DefaultConstants.Constants[name].ConstValue), Is.EqualTo(value), name + " in the compiler");
                FieldInfo field = typeof(ScriptBaseClass).GetField(name);
                Assert.That(field, Is.Not.Null, name + " is in the runtime's constants");
                Assert.That((int)field.GetRawConstantValue(), Is.EqualTo(value), name + " in the runtime");
            }
        }

        [Test]
        public void TheNamesCompileAndAScriptReadsTheirValues()
        {
            string globals = string.Join(" ", Table.Select((c, i) => "integer g" + i + ";"));
            string body = string.Join(" ", Table.Select((c, i) => "g" + i + " = " + c.Name + ";"));

            Interpreter run = Run(Host(), globals + " default { state_entry() { " + body + " } }");

            for (int i = 0; i < Table.Length; i++)
                Assert.That((int)run.ScriptState.Globals[i], Is.EqualTo(Table[i].Value), Table[i].Name);
        }

        [Test]
        public void TheNamesAreSecondLifesNoHalOrIwFormExists()
        {
            foreach ((string name, _) in Table)
            {
                Assert.That(DefaultConstants.Constants.ContainsKey("HAL_" + name), Is.False, name);
                Assert.That(DefaultConstants.Constants.ContainsKey("IW_" + name), Is.False, name);
            }
        }

        // ---------------------------------------------------------------- the event and the functions

        [Test]
        public void TheEventIsKnownToTheCompilerWithItsThreeArguments()
        {
            Assert.That(Compiles("default { game_control(key id, integer button_levels, list axes) { } }"), Is.True);
            Assert.That(Compiles("default { game_control(key id, integer button_levels) { } }"), Is.False);
            Assert.That(Compiles("default { game_control(key id, integer button_levels, list axes, integer more) { } }"), Is.False);
            Assert.That(Compiles("default { game_control(string id, integer button_levels, list axes) { } }"), Is.False, "the avatar is a key");
        }

        [Test]
        public void TheEventHasNoScriptEventsBitAndIsTheLastOfTheTable()
        {
            SupportedEventList list = new SupportedEventList();

            Assert.That(list.HasEventByName("game_control"), Is.True);
            Assert.That(list.GetEventByName("game_control").TableIndex, Is.EqualTo((int)SupportedEventList.Events.GAME_CONTROL));
            Assert.That((int)SupportedEventList.Events.GAME_CONTROL, Is.EqualTo((int)SupportedEventList.Events.LINKSET_DATA + 1), "appended: no event number moves");
            Assert.That(list.GetEventByName("game_control").ParamTypes, Is.EqualTo(new[] { VarType.Key, VarType.Integer, VarType.List }));
        }

        [Test]
        public void TheThreeFunctionsHaveTheNextFreeTableNumbersAndSecondLifesSignatures()
        {
            Assert.That(Defaults.SystemMethods["llGetGameControlMode"].TableIndex, Is.EqualTo(638));
            Assert.That(Defaults.SystemMethods["llGetGameControlModeAxes"].TableIndex, Is.EqualTo(639));
            Assert.That(Defaults.SystemMethods["llGetGameControlModeButtons"].TableIndex, Is.EqualTo(640));
            Assert.That(Defaults.SystemMethods["llGetGameControlMode"].ReturnType, Is.EqualTo(VarType.Integer));
            Assert.That(Defaults.SystemMethods["llGetGameControlModeAxes"].ReturnType, Is.EqualTo(VarType.List));
            Assert.That(Defaults.SystemMethods["llGetGameControlModeButtons"].ReturnType, Is.EqualTo(VarType.Integer));
            foreach (string name in new[] { "llGetGameControlMode", "llGetGameControlModeAxes", "llGetGameControlModeButtons" })
                Assert.That(Defaults.SystemMethods[name].ParamTypes, Is.EqualTo(new[] { VarType.Key }), name);
            Assert.That(Defaults.SystemMethods.Values.Select(f => f.TableIndex), Is.Unique, "no table number is used twice");

            Assert.That(Compiles("default { state_entry() { integer m = llGetGameControlMode(llGetOwner()); list a = llGetGameControlModeAxes(llGetOwner()); integer b = llGetGameControlModeButtons(llGetOwner()); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { integer m = llGetGameControlMode(); } }"), Is.False, "one argument");
            Assert.That(Compiles("default { state_entry() { string m = llGetGameControlMode(llGetOwner()); } }"), Is.False, "an integer");
            Assert.That(Compiles("default { state_entry() { integer a = llGetGameControlModeAxes(llGetOwner()); } }"), Is.False, "a list");
        }

        [Test]
        public void TheFunctionsHaveNoDelay()
        {
            Run(Host(), "default { state_entry() { llGetGameControlMode(llGetOwner()); llGetGameControlModeAxes(llGetOwner()); llGetGameControlModeButtons(llGetOwner()); } }");

            Assert.That(Delays, Is.Empty);
        }

        // ---------------------------------------------------------------- the mode functions

        private static PostedEvent Event(UUID avatar, int buttons, byte mode, uint modeButtons, short[] modeAxes, bool snapshot = true)
        {
            return new PostedEvent
            {
                EventType = SupportedEventList.Events.GAME_CONTROL,
                Args = new object[] { avatar.ToString(), buttons, new object[] { 0f, 0f, 0f, 0f, 0f, 0f } },
                GameControl = snapshot ? new GameControlSnapshot { Mode = mode, ModeButtons = modeButtons, ModeAxes = modeAxes } : null,
            };
        }

        /// <summary>Runs a <c>game_control</c> handler that asks the three functions about <paramref name="asked"/>: the globals are the mode, the buttons and the axes.</summary>
        private Interpreter Asked(PostedEvent evt, UUID asked, string preface = "")
        {
            return RunEvent(Host(), "integer m; integer b; list a; default { game_control(key id, integer levels, list axes) { " + preface +
                " m = llGetGameControlMode((key)\"" + asked + "\"); b = llGetGameControlModeButtons((key)\"" + asked + "\"); a = llGetGameControlModeAxes((key)\"" + asked + "\"); } }", evt);
        }

        private static float[] Axes(Interpreter run)
        {
            return ((LSLList)run.ScriptState.Globals[2]).Data.Cast<object>().Select(o => Convert.ToSingle(o, CultureInfo.InvariantCulture)).ToArray();
        }

        private static float Axis(short v) { return Math.Clamp(v / 32767f, -1f, 1f); }

        [TestCase((byte)0, 5)]
        [TestCase((byte)1, 5)]
        [TestCase((byte)2, 7)]
        [TestCase((byte)3, 5)]
        [TestCase((byte)4, 6)]
        public void InsideTheEventTheFunctionsAnswerTheSnapshotAndTheListIsAsLongAsTheModesOwn(byte mode, int count)
        {
            UUID avatar = UUID.Random();
            short[] sent = { 32767, -32767, 16384, -32768, 1, 2, 3, 4, 5, 6 };

            Interpreter run = Asked(Event(avatar, 0, mode, 0x80000801, sent), avatar);

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo((int)mode));
            Assert.That((int)run.ScriptState.Globals[1], Is.EqualTo(unchecked((int)0x80000801)), "the semantic button mask as an LSL integer: bit 31 is negative");
            float[] axes = Axes(run);
            Assert.That(axes, Has.Length.EqualTo(count), "5 for avatar, mouselook and captive, 7 for flycam, 6 for cursor");
            for (int i = 0; i < count; i++)
            {
                bool pixel = mode == 4 && (i == 2 || i == 3);
                float expected = pixel ? sent[i] : Axis(sent[i]);
                Assert.That(axes[i], Is.EqualTo(expected).Within(1e-6f), "slot " + i + (pixel ? " (a cursor pixel, unscaled)" : ""));
            }
        }

        [Test]
        public void CursorModeGivesItsPixelsRawAndItsNormalisedPositionScaled()
        {
            UUID avatar = UUID.Random();

            Interpreter run = Asked(Event(avatar, 0, 4, 0, new short[] { 16384, -16384, 1920, 1080, 32767, 8192 }), avatar);

            float[] axes = Axes(run);
            Assert.That(axes[0], Is.EqualTo(16384f / 32767f).Within(1e-6f), "CURSOR_DX in [-1, 1]");
            Assert.That(axes[1], Is.EqualTo(-16384f / 32767f).Within(1e-6f), "CURSOR_DY");
            Assert.That(axes[2], Is.EqualTo(1920f), "CURSOR_PX is a pixel value: not limited to [-1, 1]");
            Assert.That(axes[3], Is.EqualTo(1080f), "CURSOR_PY");
            Assert.That(axes[4], Is.EqualTo(1f), "CURSOR_NX in [0, 1]");
            Assert.That(axes[5], Is.EqualTo(8192f / 32767f).Within(1e-6f), "CURSOR_NY");
        }

        [Test]
        public void TheListIsPaddedWithZeroWhereTheViewerLeftTrailingZerosOutAndValuesBeyondTheModesCountAreIgnored()
        {
            UUID avatar = UUID.Random();

            Interpreter padded = Asked(Event(avatar, 0, 2, 0, new short[] { 32767 }), avatar);
            Interpreter beyond = Asked(Event(avatar, 0, 0, 0, new short[] { 1, 2, 3, 4, 5, 6, 7, 8 }), avatar);
            Interpreter none = Asked(Event(avatar, 0, 1, 0, new short[0]), avatar);

            Assert.That(Axes(padded), Is.EqualTo(new[] { 1f, 0f, 0f, 0f, 0f, 0f, 0f }), "flycam: seven");
            Assert.That(Axes(beyond), Has.Length.EqualTo(5), "values beyond the mode's count are ignored");
            Assert.That(Axes(none), Is.EqualTo(new float[5]));
        }

        [Test]
        public void AModeTheRegionDoesNotKnowGivesAsManyValuesAsWereSentAtMostSixteen()
        {
            UUID avatar = UUID.Random();

            Interpreter three = Asked(Event(avatar, 0, 9, 0x2, new short[] { 32767, 0, -32767 }), avatar);
            Interpreter many = Asked(Event(avatar, 0, 5, 0, Enumerable.Range(1, 16).Select(i => (short)i).ToArray()), avatar);
            Interpreter empty = Asked(Event(avatar, 0, 255, 0, new short[0]), avatar);

            Assert.That((int)three.ScriptState.Globals[0], Is.EqualTo(9), "an unknown mode is answered as the integer it is, 0 to 255");
            Assert.That(Axes(three), Is.EqualTo(new[] { 1f, 0f, -1f }));
            Assert.That(Axes(many), Has.Length.EqualTo(16));
            Assert.That((int)empty.ScriptState.Globals[0], Is.EqualTo(255));
            Assert.That(Axes(empty), Is.Empty);
        }

        [Test]
        public void OutsideAGameControlEventTheAnswersAreMinusOneZeroAndAnEmptyList()
        {
            Interpreter run = Run(Host(), "integer m; integer b; list a; default { state_entry() { m = llGetGameControlMode(llGetOwner()); b = llGetGameControlModeButtons(llGetOwner()); a = llGetGameControlModeAxes(llGetOwner()); } }");

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(-1));
            Assert.That((int)run.ScriptState.Globals[1], Is.EqualTo(0));
            Assert.That(Axes(run), Is.Empty);
        }

        [Test]
        public void InsideAnotherKindOfEventTheAnswersAreTheSameEvenWhenAGameControlEventIsQueued()
        {
            UUID avatar = UUID.Random();
            PostedEvent touch = new PostedEvent { EventType = SupportedEventList.Events.TOUCH_START, Args = new object[] { 1 }, GameControl = new GameControlSnapshot { Mode = 2, ModeButtons = 5, ModeAxes = new short[] { 1 } } };

            Interpreter run = RunEvent(Host(), "integer m; integer b; list a; default { touch_start(integer n) { m = llGetGameControlMode((key)\"" + avatar + "\"); b = llGetGameControlModeButtons((key)\"" + avatar +
                "\"); a = llGetGameControlModeAxes((key)\"" + avatar + "\"); } }", touch);

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(-1), "only a game_control event carries a snapshot");
            Assert.That((int)run.ScriptState.Globals[1], Is.EqualTo(0));
            Assert.That(Axes(run), Is.Empty);
        }

        [Test]
        public void ForAnotherAvatarsKeyTheAnswersAreTheOutsideOnes()
        {
            UUID avatar = UUID.Random();

            Interpreter other = Asked(Event(avatar, 0, 1, 7, new short[] { 1, 2 }), UUID.Random());
            Interpreter zero = Asked(Event(avatar, 0, 1, 7, new short[] { 1, 2 }), UUID.Zero);

            foreach (Interpreter run in new[] { other, zero })
            {
                Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(-1), "no other avatar's mode is read through this event");
                Assert.That((int)run.ScriptState.Globals[1], Is.EqualTo(0));
                Assert.That(Axes(run), Is.Empty);
            }
        }

        [Test]
        public void AnEventWithNoSnapshotAnswersAsThoughThereWereNone()
        {
            UUID avatar = UUID.Random();

            Interpreter run = Asked(Event(avatar, 0, 2, 7, new short[] { 1, 2 }, snapshot: false), avatar);

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(-1), "an event a region of the previous minor rewrote, or one nothing snapshotted");
            Assert.That((int)run.ScriptState.Globals[1], Is.EqualTo(0));
            Assert.That(Axes(run), Is.Empty);
        }

        [Test]
        public void TheIdIsComparedAsAKeyNotAsText()
        {
            UUID avatar = UUID.Random();
            PostedEvent evt = Event(avatar, 0, 3, 0, new short[0]);
            evt.Args[0] = avatar.ToString().ToUpperInvariant();

            Interpreter run = Asked(evt, avatar);

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(3));
        }

        [Test]
        public void EachEventReadsItsOwnSnapshotWhateverCameBefore()
        {
            UUID avatar = UUID.Random();

            Interpreter first = Asked(Event(avatar, 0, 1, 0, new short[] { 5 }), avatar);
            Interpreter second = Asked(Event(avatar, 0, 2, 0, new short[] { 6 }), avatar);

            Assert.That((int)first.ScriptState.Globals[0], Is.EqualTo(1));
            Assert.That((int)second.ScriptState.Globals[0], Is.EqualTo(2));
        }

        [Test]
        public void ADifferentEventsSnapshotDoesNotChangeWhatTheRunningHandlerSees()
        {
            UUID avatar = UUID.Random();
            Interpreter run = Asked(Event(avatar, 0, 1, 9, new short[] { 5 }), avatar,
                preface: "integer before = llGetGameControlMode(id); integer after;");

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(1));
            Assert.That((int)run.ScriptState.Globals[1], Is.EqualTo(9));
        }

        // ---------------------------------------------------------------- building the event

        [Test]
        public void TheEngineBuildsTheEventFromAPost()
        {
            UUID avatar = UUID.Random();
            GameControlPost post = new GameControlPost
            {
                Avatar = avatar, ButtonLevels = unchecked((int)0x80000001), Axes = new[] { 1f, -1f, 0f, 0f, 0f, 0.5f }, Mode = 4, ModeButtons = 0x801, ModeAxes = new short[] { 1, 2, 640, 360 },
            };

            PostedEvent evt = EngineInterface.GameControlEvent(post);

            Assert.That(evt.EventType, Is.EqualTo(SupportedEventList.Events.GAME_CONTROL));
            Assert.That(evt.Args, Has.Length.EqualTo(3));
            Assert.That(evt.Args[0], Is.EqualTo(avatar.ToString()));
            Assert.That(evt.Args[1], Is.EqualTo(unchecked((int)0x80000001)));
            Assert.That(evt.Args[2], Is.InstanceOf<LSLList>());
            Assert.That(((LSLList)evt.Args[2]).Data, Is.EqualTo(new object[] { 1f, -1f, 0f, 0f, 0f, 0.5f }), "always exactly six floats");
            Assert.That(evt.GameControl.Mode, Is.EqualTo(4));
            Assert.That(evt.GameControl.ModeButtons, Is.EqualTo(0x801u));
            Assert.That(evt.GameControl.ModeAxes, Is.EqualTo(new short[] { 1, 2, 640, 360 }));
        }

        // ---------------------------------------------------------------- one pending event for each avatar and script

        private sealed class Shim : ISyscallShim
        {
            public void Call(int funcid) { }
            public void SetScriptEventFlags() { }
            public void ShoutError(string errorText) { }
            public void OnScriptReset() { }
            public void OnStateChange() { }
            public void OnScriptUnloaded(ScriptUnloadReason reason, RuntimeState.LocalDisableFlag localFlag) { }
            public void AddExecutionTime(double ms) { }
            public float GetAverageScriptTime() { return 0f; }
            public void OnScriptInjected(bool fromCrossing) { }
            public void OnGroupCrossedAvatarReady(UUID avatarId) { }
        }

        private sealed class NoComms : IWorldComm
        {
            public void SetWorkArrivedDelegate(Halcyon.Region.Framework.Interfaces.WorkArrivedDelegate workArrived) { }
            public int Listen(uint LocalID, UUID itemID, UUID hostID, int channel, string name, UUID id, string msg) { return 0; }
            public void DeliverMessage(ChatTypeEnum type, int channel, string name, UUID id, string msg, UUID DestID) { }
            public bool HasMessages() { return false; }
            public IWorldCommListenerInfo GetNextMessage() { return null; }
            public void ListenControl(UUID itemID, int handle, int active) { }
            public void ListenRemove(UUID itemID, int handle) { }
            public void DeleteListener(UUID itemID) { }
            public object[] GetSerializationData(UUID itemID) { return new object[0]; }
            public void CreateFromData(uint localID, UUID itemID, UUID hostID, object[] data) { }
            public bool UUIDIsPrim(UUID id) { return false; }
        }

        private sealed class Quiet : ILSLListener
        {
            public void Info(string message) { }
            public void Error(string message) { }
            public bool HasErrors() { return false; }
            public void CompilationFinished() { }
        }

        /// <summary>A scheduler holding one script that has a game_control handler and is busy (so that what is posted to it waits in its queue).</summary>
        internal sealed class Busy : IDisposable
        {
            public readonly ExecutionScheduler Scheduler;
            public readonly StateManager States;
            public readonly Interpreter Script;

            public Busy(RuntimeState state = null)
            {
                Scheduler = new ExecutionScheduler(() => { }, null, new NoComms());
                States = new StateManager(Scheduler, TestTemp.NewDirectory("script-states"));
                Scheduler.StateManager = States;
                CompiledScript compiled = new Halcyon.Phlox.Glue.CompilerFrontend(new Quiet()).Compile("default { game_control(key id, integer b, list a) { } touch_start(integer n) { } }");
                Assert.That(compiled, Is.Not.Null);
                Script = state == null ? new Interpreter(compiled, new Shim()) { ItemId = UUID.Random() } : new Interpreter(compiled, state, new Shim()) { ItemId = UUID.Random() };
                Script.ScriptState.RunState = RuntimeState.Status.Running;   // an event is running: what comes is queued
                Scheduler.AddLoadedScript(Script);
            }

            public void Post(UUID avatar, int buttons, byte mode, short axis)
            {
                Scheduler.PostEvent(Script.ItemId, EngineInterface.GameControlEvent(new GameControlPost
                {
                    Avatar = avatar, ButtonLevels = buttons, Axes = new[] { axis / 32767f, 0f, 0f, 0f, 0f, 0f }, Mode = mode, ModeButtons = (uint)buttons, ModeAxes = new[] { axis },
                }));
                Scheduler.DoWork();
            }

            public PostedEvent[] Queue { get { return Script.ScriptState.EventQueue.ToArray(); } }

            public void Dispose() { States.Stop(); }
        }

        [Test]
        public void ANewerStateReplacesTheArgumentsAndTheSnapshotOfTheAvatarsPendingEventAndQueuesNoOther()
        {
            using Busy busy = new Busy();
            UUID avatar = UUID.Random();

            busy.Post(avatar, 1, 0, 100);
            busy.Post(avatar, 2, 1, 200);
            busy.Post(avatar, 4, 2, 300);

            PostedEvent pending = busy.Queue.Single();
            Assert.That(pending.Args[1], Is.EqualTo(4), "the newest button levels");
            Assert.That(((LSLList)pending.Args[2]).Data[0], Is.EqualTo(300 / 32767f));
            Assert.That(pending.GameControl.Mode, Is.EqualTo(2), "and the newest snapshot, not the first one's");
            Assert.That(pending.GameControl.ModeAxes, Is.EqualTo(new short[] { 300 }));
        }

        [Test]
        public void EachAvatarHasItsOwnPendingEventInTheOrderItsFirstStateArrived()
        {
            using Busy busy = new Busy();
            UUID one = UUID.Random();
            UUID two = UUID.Random();

            busy.Post(one, 1, 0, 1);
            busy.Post(two, 2, 0, 2);
            busy.Post(one, 3, 0, 3);
            busy.Post(two, 4, 0, 4);

            Assert.That(busy.Queue.Select(e => (string)e.Args[0]), Is.EqualTo(new[] { one.ToString(), two.ToString() }));
            Assert.That(busy.Queue.Select(e => (int)e.Args[1]), Is.EqualTo(new[] { 3, 4 }));
        }

        [Test]
        public void AViewerThatSendsAtFortyFiveHertzNeverFillsTheQueue()
        {
            using Busy busy = new Busy();
            UUID avatar = UUID.Random();
            Interpreter script = busy.Script;
            script.ScriptState.QueueEvent(new PostedEvent { EventType = SupportedEventList.Events.TOUCH_START, Args = new object[] { 1 } });

            for (int i = 0; i < 500; i++)
                busy.Post(avatar, i, 0, (short)(i % 1000));

            Assert.That(busy.Queue.Count(e => e.EventType == SupportedEventList.Events.GAME_CONTROL), Is.EqualTo(1));
            Assert.That(busy.Queue, Has.Length.EqualTo(2), "the other kinds of event that were queued are untouched, and are not pushed out");
            Assert.That(busy.Queue.Last(e => e.EventType == SupportedEventList.Events.GAME_CONTROL).Args[1], Is.EqualTo(499), "and the script always gets the newest state");
        }

        [Test]
        public void AStateThatArrivesWhileTheEventRunsIsQueuedAndDoesNotChangeTheRunningEvent()
        {
            using Busy busy = new Busy();
            UUID avatar = UUID.Random();
            PostedEvent running = EngineInterface.GameControlEvent(new GameControlPost { Avatar = avatar, ButtonLevels = 1, Axes = new float[6], Mode = 0, ModeAxes = new short[0] });
            busy.Script.ScriptState.RunningEvent = running;

            busy.Post(avatar, 2, 3, 5);

            Assert.That(busy.Queue, Has.Length.EqualTo(1), "a new pending event, not a change to the one that runs");
            Assert.That(running.Args[1], Is.EqualTo(1));
            Assert.That(running.GameControl.Mode, Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- llMinEventDelay and a script that waits at a crossing (review of brief 123 item B8, findings S1 and N1)

        /// <summary>The scheduler's floor of <c>llMinEventDelay</c> drops an event that comes sooner than the delay, and game_control fires on change only: a state it dropped would never be sent again. It is held and delivered when the delay ends.</summary>
        [Test]
        public void AStateTheMinEventDelayHeldBackIsDeliveredWhenTheDelayEnds()
        {
            using Busy busy = new Busy();
            busy.Scheduler.SetMinEventDelay(busy.Script.ItemId, 0.3);   // a vehicle that throttles its events
            UUID avatar = UUID.Random();

            busy.Post(avatar, 1, 0, 32767);   // W pressed: admitted, starts the delay
            busy.Post(avatar, 0, 0, 0);       // released soon after: the module posts it once and, every resend being unchanged, never again

            Assert.That(busy.Queue.Single().Args[1], Is.EqualTo(1), "the setup: the delay has not ended, so what is pending is still the press");

            Thread.Sleep(450);
            busy.Scheduler.DoWork();

            Assert.That(busy.Queue.Single().Args[1], Is.EqualTo(0), "the script is left with the newest state, not with 'W pressed' for ever");
            Assert.That(((LSLList)busy.Queue.Single().Args[2]).Data[0], Is.EqualTo(0f));
        }

        [Test]
        public void OnlyTheNewestOfTheStatesHeldBackIsDeliveredAndOnlyAfterTheDelay()
        {
            using Busy busy = new Busy();
            busy.Scheduler.SetMinEventDelay(busy.Script.ItemId, 0.3);
            UUID avatar = UUID.Random();

            busy.Post(avatar, 1, 0, 1);
            busy.Post(avatar, 2, 0, 2);
            busy.Post(avatar, 3, 0, 3);
            busy.Post(avatar, 4, 0, 4);
            busy.Scheduler.DoWork();
            Assert.That(busy.Queue.Single().Args[1], Is.EqualTo(1), "nothing is delivered before the delay ends");

            Thread.Sleep(450);
            busy.Scheduler.DoWork();

            Assert.That(busy.Queue.Single().Args[1], Is.EqualTo(4), "one pending event, with the newest state of the three that were held");
            Assert.That(busy.Queue.Single().GameControl.ModeAxes, Is.EqualTo(new short[] { 4 }));
        }

        [Test]
        public void EachAvatarsHeldStateIsKeptApartAndTheFloorLetsOneThroughEachDelay()
        {
            using Busy busy = new Busy();
            UUID one = UUID.Random();
            UUID two = UUID.Random();
            busy.Scheduler.SetMinEventDelay(busy.Script.ItemId, 0.3);

            busy.Post(one, 1, 0, 1);
            busy.Post(one, 2, 0, 2);   // held
            busy.Post(two, 5, 0, 5);   // the delay is the script's, so this is held as well

            Thread.Sleep(450);
            busy.Scheduler.DoWork();
            Assert.That(busy.Queue.Count(e => e.EventType == SupportedEventList.Events.GAME_CONTROL), Is.EqualTo(1), "the floor lets one event through each delay: the other avatar's state waits for the next");

            Thread.Sleep(450);
            busy.Scheduler.DoWork();

            Assert.That(busy.Queue.Count(e => e.EventType == SupportedEventList.Events.GAME_CONTROL), Is.EqualTo(2), "one pending event for each avatar");
            Assert.That(busy.Queue.Single(e => (string)e.Args[0] == one.ToString()).Args[1], Is.EqualTo(2));
            Assert.That(busy.Queue.Single(e => (string)e.Args[0] == two.ToString()).Args[1], Is.EqualTo(5));
        }

        [Test]
        public void ARemovedDelayDeliversTheHeldStateAtOnceAndAResetScriptKeepsNone()
        {
            using Busy busy = new Busy();
            UUID avatar = UUID.Random();
            busy.Scheduler.SetMinEventDelay(busy.Script.ItemId, 30.0);
            busy.Post(avatar, 1, 0, 1);
            busy.Post(avatar, 2, 0, 2);
            Assert.That(busy.Queue.Single().Args[1], Is.EqualTo(1), "the setup");

            busy.Scheduler.SetMinEventDelay(busy.Script.ItemId, 0.0);
            busy.Scheduler.DoWork();
            Assert.That(busy.Queue.Single().Args[1], Is.EqualTo(2), "no floor, nothing to wait for");

            using Busy reset = new Busy();
            reset.Scheduler.SetMinEventDelay(reset.Script.ItemId, 30.0);
            reset.Post(avatar, 1, 0, 1);
            reset.Post(avatar, 2, 0, 2);
            reset.Scheduler.ResetNow(reset.Script.ItemId);
            reset.Scheduler.DoWork();
            Assert.That(reset.Queue.Where(e => e.EventType == SupportedEventList.Events.GAME_CONTROL), Is.Empty, "a reset script is given nothing it was held back before the reset");
        }

        [Test]
        public void ASchedulerThatHasAHeldStateWakesAtTheTimeTheDelayEnds()
        {
            using Busy busy = new Busy();
            busy.Scheduler.SetMinEventDelay(busy.Script.ItemId, 5.0);
            UUID avatar = UUID.Random();
            busy.Post(avatar, 1, 0, 1);
            busy.Post(avatar, 2, 0, 2);

            WorkStatus status = busy.Scheduler.DoWork();

            ulong now = Halcyon.Framework.Util.GetLongTickCount();
            Assert.That(status.NextWakeUpTime, Is.InRange(now + 3000UL, now + 5100UL), "the master scheduler sleeps until the held state is due, not for ever");
        }

        /// <summary>A script that waits at a crossing keeps every event (it is enabled again a moment later), and a controller state is the newest one, never a backlog: the pending event is replaced as it is for a script that is busy.</summary>
        [Test]
        public void AScriptThatWaitsAtACrossingKeepsOnePendingGameControlEventForEachAvatar()
        {
            using Busy busy = new Busy();
            busy.Script.ScriptState.GeneralEnable = true;
            busy.Script.ScriptState.LocalDisable |= RuntimeState.LocalDisableFlag.CrossingWait;
            UUID avatar = UUID.Random();
            UUID other = UUID.Random();

            for (int i = 1; i <= 100; i++)
                busy.Post(avatar, i, 0, (short)i);
            busy.Post(other, 7, 0, 7);

            Assert.That(busy.Queue.Count(e => e.EventType == SupportedEventList.Events.GAME_CONTROL), Is.EqualTo(2), "not a hundred events for the one avatar");
            Assert.That(busy.Queue.Single(e => (string)e.Args[0] == avatar.ToString()).Args[1], Is.EqualTo(100), "and the newest state");
        }

        [Test]
        public void ASnapshotRidesTheQueuedEventThroughASavedState()
        {
            using Busy busy = new Busy();
            UUID avatar = UUID.Random();
            busy.Post(avatar, 5, 2, 77);

            Halcyon.Phlox.Serialization.SerializedRuntimeState written = Halcyon.Phlox.Serialization.SerializedRuntimeState.FromRuntimeState(busy.Script.ScriptState);
            RuntimeState read = written.ToRuntimeState();

            PostedEvent queued = read.EventQueue.Single();
            Assert.That(queued.GameControl.Mode, Is.EqualTo(2));
            Assert.That(queued.GameControl.ModeAxes, Is.EqualTo(new short[] { 77 }));
        }

        // ---------------------------------------------------------------- PERMISSION_GAME_CONTROL

        private const int GameControl = 0x100000;
        private const int TakeControls = 0x4;
        private const int TriggerAnimation = 0x10;

        private sealed class Resident
        {
            public ScenePresence Presence;
            public MockClientAPI Client;
            public UUID Id { get { return Presence.UUID; } }
        }

        private sealed class Holders : IGameControlModule
        {
            public readonly List<(UUID Avatar, UUID Part, UUID Item)> Grants = new List<(UUID, UUID, UUID)>();
            public readonly List<(UUID Part, UUID Item)> Loaded = new List<(UUID, UUID)>();
            public void NoteGrant(UUID avatar, UUID part, UUID item) { Grants.Add((avatar, part, item)); }
            public void NoteScriptLoaded(UUID part, UUID item) { Loaded.Add((part, item)); }
            public GameControlOutcome ApplyAsFromViewer(UUID agent, GameControlState state) { return GameControlOutcome.Changed; }
            public bool Keep(UUID agent, GameControlState state) { return true; }
            public GameControlState LatestOf(UUID agent) { return null; }
            public void ResumeAfterTransit(UUID agent) { }
            public void DropState(UUID agent) { }
        }

        private Holders holders;

        [SetUp]
        public void SetUpHolders()
        {
            holders = new Holders();
            World.RegisterModuleInterface<IGameControlModule>(holders);
            World.RegisterModuleInterface<IUrlModule>(Substitute.For<IUrlModule>());   // a reset tells it
        }

        private Resident Avatar(bool bot = false)
        {
            UUID uuid = UUID.Random();
            var client = new MockClientAPI { AgentId = uuid, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = uuid, LocalId = (uint)nextLocalId++, IsChildAgent = false, Firstname = "Pad", Lastname = "Dle", IsBot = bot };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));   // what a sit sends to the viewers goes through it
            presence.RegisterToEvents();
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.AgentInRegion = AgentInRegionFlags.FullyInRegion;
            World.SceneContents.AddScenePresence(presence);
            presence.AbsolutePosition = new Vector3(100f, 128f, 30f);
            presence.AddToPhysicalScene(false);
            return new Resident { Presence = presence, Client = client };
        }

        private (SceneObjectPart Root, UUID Item) Object(UUID? owner = null)
        {
            SceneObjectPart root = new SceneObjectPart(owner ?? Owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false) { Name = "root", LocalId = (uint)nextLocalId++ };
            root.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            World.AddNewSceneObject(new SceneObjectGroup(root), false);
            UUID item = UUID.Random();
            root.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = UUID.Zero, PermsMask = 0,
            }, false, false);
            return (root, item);
        }

        private Interpreter Ask(SceneObjectPart root, UUID item, UUID avatar, string mask)
        {
            return Run(root, "default { state_entry() { llRequestPermissions(\"" + avatar + "\", " + mask + "); } }", item);
        }

        private static TaskInventoryItem Item(SceneObjectPart root, UUID item)
        {
            lock (root.TaskInventory)
                return root.TaskInventory[item];
        }

        [Test]
        public void ItIsImplicitForTheWearerOfAnAttachmentAHudIncluded()
        {
            Resident wearer = Avatar();
            var (root, item) = Object(wearer.Id);
            root.Shape.State = 6;   // an attachment point

            Ask(root, item, wearer.Id, "PERMISSION_GAME_CONTROL");

            Assert.That(wearer.Client.ScriptQuestions, Is.Empty, "granted without a dialog");
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(GameControl));
            Assert.That(Item(root, item).PermsGranter, Is.EqualTo(wearer.Id));
            Assert.That(holders.Grants, Is.EqualTo(new[] { (wearer.Id, root.UUID, item) }), "and the module is told, so the script gets the event");
        }

        [Test]
        public void ItIsImplicitForAnAvatarSeatedOnTheObjectAlongWithTheOtherImplicitOnes()
        {
            Resident sitter = Avatar();
            var (root, item) = Object();
            sitter.Presence.HandleAgentRequestSit(sitter.Client, sitter.Id, root.UUID, Vector3.Zero);

            Ask(root, item, sitter.Id, "PERMISSION_GAME_CONTROL | PERMISSION_TAKE_CONTROLS | PERMISSION_TRIGGER_ANIMATION");

            Assert.That(sitter.Client.ScriptQuestions, Is.Empty);
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(GameControl | TakeControls | TriggerAnimation));
            Assert.That(holders.Grants.Single().Avatar, Is.EqualTo(sitter.Id));
        }

        [Test]
        public void AnyOtherAvatarIsAskedThroughTheViewersDialogAndMayGrantItTheRemoteVehicleCase()
        {
            Resident driver = Avatar();
            var (root, item) = Object();

            Ask(root, item, driver.Id, "PERMISSION_GAME_CONTROL");

            Assert.That(driver.Client.ScriptQuestions, Has.Count.EqualTo(1), "the object's owner, a stranger, anyone: the viewer asks in its own words");
            Assert.That(driver.Client.ScriptQuestions[0].Question, Is.EqualTo(GameControl));
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(0), "nothing is held until the avatar answers");
            Assert.That(holders.Grants, Is.Empty);

            driver.Client.AnswerScript(root.UUID, item, GameControl);

            Assert.That(Item(root, item).PermsMask, Is.EqualTo(GameControl));
            Assert.That(Item(root, item).PermsGranter, Is.EqualTo(driver.Id));
            Assert.That(holders.Grants, Is.EqualTo(new[] { (driver.Id, root.UUID, item) }));
        }

        [Test]
        public void TheOwnerOfAnObjectThatIsNeitherWornNorSatOnIsAskedToo()
        {
            Resident owner = Avatar();
            var (root, item) = Object(owner.Id);

            Ask(root, item, owner.Id, "PERMISSION_GAME_CONTROL");

            Assert.That(owner.Client.ScriptQuestions, Has.Count.EqualTo(1));
        }

        [Test]
        public void ARefusedOrPartialAnswerGrantsNoBit()
        {
            Resident refuses = Avatar();
            var (root, item) = Object();
            Ask(root, item, refuses.Id, "PERMISSION_GAME_CONTROL | PERMISSION_TRIGGER_ANIMATION");
            refuses.Client.AnswerScript(root.UUID, item, TriggerAnimation);

            Assert.That(Item(root, item).PermsMask, Is.EqualTo(TriggerAnimation));
            Assert.That(holders.Grants, Is.Empty, "no grant included the bit");
        }

        [Test]
        public void TheViewersAnswerHoldsNothingThatWasNotAskedFor()
        {
            Resident driver = Avatar();
            var (root, item) = Object();
            Ask(root, item, driver.Id, "PERMISSION_TRIGGER_ANIMATION");

            driver.Client.AnswerScript(root.UUID, item, GameControl | TriggerAnimation);

            Assert.That(Item(root, item).PermsMask, Is.EqualTo(TriggerAnimation), "a viewer's answer is data, not a grant");
            Assert.That(holders.Grants, Is.Empty);
        }

        [Test]
        public void ABotIsNeverGrantedItImplicitlyForItHasNoViewer()
        {
            Resident bot = Avatar(bot: true);
            var (root, item) = Object(bot.Id);

            Ask(root, item, bot.Id, "PERMISSION_GAME_CONTROL");

            Assert.That(Item(root, item).PermsMask & GameControl, Is.EqualTo(0));
            Assert.That(holders.Grants, Is.Empty);
        }

        [Test]
        public void AResetAndANewRequestAndAskingForNothingEachLoseIt()
        {
            Resident wearer = Avatar();
            var (root, item) = Object(wearer.Id);
            root.Shape.State = 6;
            Ask(root, item, wearer.Id, "PERMISSION_GAME_CONTROL");
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(GameControl), "the setup");

            ApiFor(root, item: item).OnScriptReset();
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(0), "a reset");
            Assert.That(Item(root, item).PermsGranter, Is.EqualTo(UUID.Zero));

            Ask(root, item, wearer.Id, "PERMISSION_GAME_CONTROL");
            Ask(root, item, wearer.Id, "PERMISSION_TAKE_CONTROLS");
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(TakeControls), "a new request replaces what was held, whatever it asks for");

            Ask(root, item, wearer.Id, "PERMISSION_GAME_CONTROL");
            Run(root, "default { state_entry() { llRequestPermissions(NULL_KEY, 0); } }", item);
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(0), "asking for nothing");
        }

        [Test]
        public void AScriptThatStartsWithTheBitHeldTellsTheModule()
        {
            Resident driver = Avatar();
            var (root, item) = Object();
            lock (root.TaskInventory)
            {
                root.TaskInventory[item].PermsGranter = driver.Id;
                root.TaskInventory[item].PermsMask = GameControl;
            }

            ApiFor(root, item: item).NoteGameControlHeldAtLoad();

            Assert.That(holders.Loaded, Is.EqualTo(new[] { (root.UUID, item) }), "the module reads the item and registers it when it holds the bit from an avatar");
        }

        [Test]
        public void TheMaskAndTheGranterAreWhatLlGetPermissionsAnswers()
        {
            Resident wearer = Avatar();
            var (root, item) = Object(wearer.Id);
            root.Shape.State = 6;

            Interpreter run = Run(root, "integer p; key k; default { state_entry() { llRequestPermissions(llGetOwner(), PERMISSION_GAME_CONTROL); p = llGetPermissions(); k = llGetPermissionsKey(); } }", item);

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(GameControl));
            Assert.That(run.ScriptState.Globals[1].ToString(), Is.EqualTo(wearer.Id.ToString()));
        }
    }
}
