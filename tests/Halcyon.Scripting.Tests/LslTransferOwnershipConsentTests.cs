using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Phlox.Compiler;
using Halcyon.Phlox.Types;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>HAL_PERMISSION_TRANSFER_OWNERSHIP</c> (ADR scripting/0006, brief 123 item B3 round 3; SECURITY): <c>llTransferOwnership</c> to anyone but the object's owner needs the owner's consent, asked by the
    /// region in a script dialog (no <c>ScriptQuestion</c>: no target viewer can show an unknown permission) and read from the dialog's reply before the reply becomes chat. Each test is a point of the record. The
    /// scripts run through the real compiler and VM where the point is about a script; the reply is what <c>LLClientView</c> hands the registry (its own handler is tested in the region's tests).
    /// </summary>
    [TestFixture]
    public class LslTransferOwnershipConsentTests : LslGivingFixture
    {
        private const int Bit = ScriptBaseClass.HAL_PERMISSION_TRANSFER_OWNERSHIP;
        private const int Take = ScriptBaseClass.TRANSFER_FLAG_TAKE;
        private const int Copy = ScriptBaseClass.TRANSFER_FLAG_COPY;

        /// <summary>The wording of point 3 of the record, word for word.</summary>
        private const string Wording = "This object wants to give itself, or copies of itself, to other residents, at any time and without asking again. Allow it only if you trust whoever made its scripts.";

        private sealed class Shown
        {
            public UUID Avatar, Object, Owner;
            public string Name, Message;
            public int Channel;
            public string[] Buttons;
        }

        private readonly List<Shown> m_dialogs = new List<Shown>();

        [SetUp]
        public void ConsentSetUp()
        {
            m_dialogs.Clear();
            World.RegisterModuleInterface<IUrlModule>(Substitute.For<IUrlModule>());   // a reset and an unload tell it
            IDialogModule dialog = Substitute.For<IDialogModule>();
            dialog.When(d => d.SendDialogToUser(Arg.Any<UUID>(), Arg.Any<string>(), Arg.Any<UUID>(), Arg.Any<UUID>(), Arg.Any<string>(), Arg.Any<UUID>(), Arg.Any<int>(), Arg.Any<string[]>()))
                .Do(call => m_dialogs.Add(new Shown
                {
                    Avatar = call.ArgAt<UUID>(0), Name = call.ArgAt<string>(1), Object = call.ArgAt<UUID>(2), Owner = call.ArgAt<UUID>(3), Message = call.ArgAt<string>(4), Channel = call.ArgAt<int>(6),
                    Buttons = call.ArgAt<string[]>(7),
                }));
            World.RegisterModuleInterface<IDialogModule>(dialog);
        }

        /// <summary>An object with a script in it, the owner in the region, and the script's API.</summary>
        private (SceneObjectGroup Group, LSLSystemAPI Api, UUID Item, TaskInventoryItem Entry) Scripted(UUID? owner = null, bool ownerPresent = true)
        {
            UUID who = owner ?? Owner;
            if (ownerPresent && World.GetScenePresence(who) == null)
                Avatar(who: who);
            SceneObjectGroup group = Thing(owner: who, nextOwner: All);
            UUID item = UUID.Random();
            TaskInventoryItem entry = new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), OwnerID = who, CreatorID = who, ParentID = group.RootPart.UUID,
                ParentPartID = group.RootPart.UUID, BasePermissions = All, CurrentPermissions = All, NextPermissions = All,
            };
            group.RootPart.Inventory.AddInventoryItem(entry, false, false);
            return (group, ApiFor(group.RootPart, 0, item), item, entry);
        }

        private int LastRunTimePermissions()
        {
            return (int)Engine.PostedScriptEvents.Last(e => e.Event.EventName == "run_time_permissions").Event.Params[0];
        }

        private int RunTimePermissionsEvents()
        {
            return Engine.PostedScriptEvents.Count(e => e.Event.EventName == "run_time_permissions");
        }

        private static MockClientAPI ViewerOf(UUID avatar, Scene world)
        {
            return (MockClientAPI)world.GetScenePresence(avatar).ControllingClient;
        }

        private Shown AskTheOwner(LSLSystemAPI api, UUID? who = null)
        {
            int before = m_dialogs.Count;
            api.llRequestPermissions((who ?? Owner).ToString(), Bit);
            Assert.That(m_dialogs, Has.Count.EqualTo(before + 1), "one dialog for the one request");
            return m_dialogs.Last();
        }

        private bool Reply(Shown dialog, string label, UUID? agent = null, UUID? obj = null, int? channel = null)
        {
            return World.ScriptConsents.TryHandleReply(agent ?? Owner, obj ?? dialog.Object, channel ?? dialog.Channel, label);
        }

        private (object Value, int Delay) Transfer(LSLSystemAPI api, object agent, int flags)
        {
            Engine.SysReturns.Clear();
            Say.Debug.Clear();
            api.llTransferOwnership(agent.ToString(), flags, new LSLList());
            return Answer();
        }


        // ---------------------------------------------------------------- the real packet path

        private readonly List<OSChatMessage> m_heard = new List<OSChatMessage>();
        private static readonly UUID s_session = UUID.Random();

        /// <summary>A viewer's circuit as far as the dialog reply and the chat are concerned: the real handlers of <see cref="LLClientView"/> on a view that has the ids and the scene (a view needs a UDP circuit to be built the usual way).</summary>
        private LLClientView ViewerCircuit(UUID agent)
        {
            LLClientView view = (LLClientView)RuntimeHelpers.GetUninitializedObject(typeof(LLClientView));
            BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(LLClientView).GetField("m_agentId", flags).SetValue(view, agent);
            typeof(LLClientView).GetField("m_sessionId", flags).SetValue(view, s_session);
            typeof(LLClientView).GetField("m_scene", flags).SetValue(view, World);
            view.OnChatFromClient += (sender, chat) => m_heard.Add(chat);
            return view;
        }

        /// <summary>What a viewer sends when a resident presses a button: the label as the viewer writes it, with its terminating NUL.</summary>
        private bool ReplyByPacket(Shown dialog, string label, UUID? agent = null)
        {
            LLClientView view = ViewerCircuit(agent ?? Owner);
            ScriptDialogReplyPacket packet = new ScriptDialogReplyPacket();
            packet.AgentData.AgentID = agent ?? Owner;
            packet.AgentData.SessionID = s_session;
            packet.Data.ObjectID = dialog.Object;
            packet.Data.ChatChannel = dialog.Channel;
            packet.Data.ButtonIndex = 0;
            packet.Data.ButtonLabel = System.Text.Encoding.UTF8.GetBytes(label + "\0");
            return (bool)typeof(LLClientView).GetMethod("HandlerScriptDialogReply", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, new object[] { view, packet });
        }

        /// <summary>An object of two prims whose script is in the child, the owner in the region, and the script's API.</summary>
        private (SceneObjectGroup Group, SceneObjectPart Child, LSLSystemAPI Api, UUID Item, TaskInventoryItem Entry) ScriptedInAChild()
        {
            if (World.GetScenePresence(Owner) == null)
                Avatar(who: Owner);
            SceneObjectGroup group = Thing(owner: Owner, name: "the root", nextOwner: All);
            SceneObjectPart child = new SceneObjectPart(Owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, 42f), Quaternion.Identity, Vector3.Zero, false) { Name = "the child", OwnerID = Owner, CreatorID = Owner };
            SceneObjectGroup childGroup = new SceneObjectGroup(child);
            World.AddNewSceneObject(childGroup, false);
            group.LinkOtherGroupPrimsToThisGroup(childGroup);
            UUID item = UUID.Random();
            TaskInventoryItem entry = new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), OwnerID = Owner, CreatorID = Owner, ParentID = child.UUID,
                ParentPartID = child.UUID, BasePermissions = All, CurrentPermissions = All, NextPermissions = All,
            };
            child.Inventory.AddInventoryItem(entry, false, false);
            return (group, child, ApiFor(child, 0, item), item, entry);
        }

        // ---------------------------------------------------------------- the constant

        [Test]
        public void TheConstantIsTheHighBitAndIsKnownToTheCompilerAndTheEngine()
        {
            Assert.That(ScriptBaseClass.HAL_PERMISSION_TRANSFER_OWNERSHIP, Is.EqualTo(0x40000000));
            Assert.That(DefaultConstants.Constants.ContainsKey("HAL_PERMISSION_TRANSFER_OWNERSHIP"), Is.True);
            Assert.That(DefaultConstants.Constants["HAL_PERMISSION_TRANSFER_OWNERSHIP"].Type, Is.EqualTo(SymbolTable.INT));
            Assert.That(int.Parse(DefaultConstants.Constants["HAL_PERMISSION_TRANSFER_OWNERSHIP"].ConstValue), Is.EqualTo(0x40000000));
            Assert.That(Compiles("default { state_entry() { llRequestPermissions(llGetOwner(), HAL_PERMISSION_TRANSFER_OWNERSHIP); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llRequestPermissions(llGetOwner(), IW_PERMISSION_TRANSFER_OWNERSHIP); } }"), Is.False, "no iw name: hal-only");
        }

        // ---------------------------------------------------------------- the question

        [Test]
        public void AskedOfTheOwnerAloneItIsOneDialogFromTheObjectAndNoScriptQuestion()
        {
            var s = Scripted();

            Shown dialog = AskTheOwner(s.Api);

            Assert.That(dialog.Avatar, Is.EqualTo(Owner));
            Assert.That(dialog.Object, Is.EqualTo(s.Group.RootPart.UUID), "from the object the script is in");
            Assert.That(dialog.Owner, Is.EqualTo(Owner));
            Assert.That(dialog.Message, Is.EqualTo(Wording));
            Assert.That(dialog.Buttons, Is.EqualTo(new[] { "Allow", "Deny" }));
            Assert.That(ViewerOf(Owner, World).ScriptQuestions, Is.Empty, "the region sends no ScriptQuestion: no target viewer can show this bit");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(0), "nothing is granted by asking");
            Assert.That(RunTimePermissionsEvents(), Is.EqualTo(0), "and the script hears nothing until the owner answers");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void ThePermissionIsAskedFromAScriptThroughTheCompiler()
        {
            var s = Scripted();

            Run(s.Group.RootPart, "default { state_entry() { llRequestPermissions(llGetOwner(), HAL_PERMISSION_TRANSFER_OWNERSHIP); } }", s.Item);

            Assert.That(m_dialogs, Has.Count.EqualTo(1));
            Assert.That(m_dialogs[0].Message, Is.EqualTo(Wording));
        }

        [Test]
        public void TheChannelIsNegativeNeverZeroNeverTheDebugChannelAndNotTheSameTwice()
        {
            var s = Scripted();
            HashSet<int> seen = new HashSet<int>();

            for (int i = 0; i < 200; i++)
            {
                Shown dialog = AskTheOwner(s.Api);
                Assert.That(dialog.Channel, Is.LessThan(0));
                Assert.That(dialog.Channel, Is.Not.EqualTo(ScriptBaseClass.DEBUG_CHANNEL));
                seen.Add(dialog.Channel);
            }

            Assert.That(seen.Count, Is.GreaterThan(150), "drawn at random for each request");
        }

        [Test]
        public void AnotherAvatarIsNotAskedAndTheScriptIsToldWhy()
        {
            Avatar(who: Owner);
            UUID stranger = Avatar();
            var s = Scripted();

            s.Api.llRequestPermissions(stranger.ToString(), Bit);

            Assert.That(m_dialogs, Is.Empty);
            Assert.That(ViewerOf(stranger, World).ScriptQuestions, Is.Empty);
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("HAL_PERMISSION_TRANSFER_OWNERSHIP"));
            Assert.That(LastRunTimePermissions(), Is.EqualTo(0), "refused, as a refused question is");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void AnObjectAGroupOwnsCannotAskAndNobodyCanGrant()
        {
            UUID group = UUID.Random();
            var s = Scripted(owner: group, ownerPresent: false);
            s.Group.RootPart.GroupID = group;
            Avatar(who: group);   // the one that would be asked is in the region

            s.Api.llRequestPermissions(group.ToString(), Bit);

            Assert.That(m_dialogs, Is.Empty);
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(LastRunTimePermissions(), Is.EqualTo(0));
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0));
        }

        [TestCase(ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION)]
        [TestCase(ScriptBaseClass.PERMISSION_DEBIT)]
        [TestCase(ScriptBaseClass.PERMISSION_TAKE_CONTROLS | ScriptBaseClass.PERMISSION_TELEPORT)]
        public void CombinedWithAnyOtherBitItAsksNothingAtAll(int other)
        {
            var s = Scripted();

            s.Api.llRequestPermissions(Owner.ToString(), Bit | other);

            Assert.That(m_dialogs, Is.Empty, "no dialog");
            Assert.That(ViewerOf(Owner, World).ScriptQuestions, Is.Empty, "and no question about the other bits either");
            Assert.That(Say.Debug, Is.Not.Empty);
            Assert.That(Say.Debug, Has.Some.Contains("HAL_PERMISSION_TRANSFER_OWNERSHIP"));
            Assert.That(LastRunTimePermissions(), Is.EqualTo(0));
            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void AnOwnerWhoIsNotInTheRegionIsRefusedAtOnce()
        {
            var s = Scripted(ownerPresent: false);

            s.Api.llRequestPermissions(Owner.ToString(), Bit);

            Assert.That(m_dialogs, Is.Empty);
            Assert.That(LastRunTimePermissions(), Is.EqualTo(0));
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void AnOwnerWhoIsOnlyAChildAgentIsRefusedAtOnce()
        {
            Avatar(child: true, who: Owner);
            var s = Scripted(ownerPresent: false);

            s.Api.llRequestPermissions(Owner.ToString(), Bit);

            Assert.That(m_dialogs, Is.Empty);
            Assert.That(LastRunTimePermissions(), Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- the answer

        [Test]
        public void AllowFromTheOwnerGrantsTheBitAndPostsRunTimePermissionsWithTheMask()
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);

            Assert.That(Reply(dialog, "Allow"), Is.True, "the reply was the region's, not chat");

            Assert.That(s.Entry.PermsMask, Is.EqualTo(Bit));
            Assert.That(s.Entry.PermsGranter, Is.EqualTo(Owner));
            Assert.That(RunTimePermissionsEvents(), Is.EqualTo(1));
            Assert.That(LastRunTimePermissions(), Is.EqualTo(Bit));
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0), "consumed");
        }

        [TestCase("Deny")]
        [TestCase("allow")]
        [TestCase("ALLOW")]
        [TestCase("Allow ")]
        [TestCase(" Allow")]
        [TestCase("Allow\0Deny")]
        [TestCase("")]
        [TestCase("Yes")]
        public void DenyOrAnyOtherLabelGrantsNothingAndPostsZero(string label)
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);

            Assert.That(Reply(dialog, label), Is.True, "still the region's reply");

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(RunTimePermissionsEvents(), Is.EqualTo(1));
            Assert.That(LastRunTimePermissions(), Is.EqualTo(0));
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void AnAnswerIsUsedOnceAndAReplayGrantsNothing()
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);
            Reply(dialog, "Deny");

            Reply(dialog, "Allow");

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0), "the second reply, however it was sent, is not an answer");
            Assert.That(RunTimePermissionsEvents(), Is.EqualTo(1));
        }

        [Test]
        public void AReplyFromAnyoneButTheOwnerIsDroppedAndTheOwnersStillGrants()
        {
            UUID other = Avatar();
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);

            Assert.That(Reply(dialog, "Allow", agent: other), Is.True, "dropped: it is not heard as chat either");

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(RunTimePermissionsEvents(), Is.EqualTo(0));
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(1), "the owner's question is still open");
            Reply(dialog, "Allow");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(Bit));
        }

        [Test]
        public void AReplyForAnotherObjectIsDropped()
        {
            var s = Scripted();
            SceneObjectGroup other = Thing();
            Shown dialog = AskTheOwner(s.Api);

            Assert.That(Reply(dialog, "Allow", obj: other.RootPart.UUID), Is.True);

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(1));
        }

        [Test]
        public void AReplyToAnOlderRequestAfterAnotherWasAskedIsDropped()
        {
            var s = Scripted();
            Shown first = AskTheOwner(s.Api);
            Shown second = AskTheOwner(s.Api);
            Assert.That(second.Channel, Is.Not.EqualTo(first.Channel));

            Assert.That(Reply(first, "Allow"), Is.True, "dropped, not chat");

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0), "the first dialog is answered after the script asked again");
            Assert.That(RunTimePermissionsEvents(), Is.EqualTo(0));
            Reply(second, "Allow");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(Bit));
        }

        [Test]
        public void ARepliesOnAChannelNobodyAskedOnIsNotTheRegionsAndBecomesChat()
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);

            Assert.That(Reply(dialog, "Allow", channel: dialog.Channel == -5 ? -6 : -5), Is.False, "an ordinary llDialog's reply is none of this");

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
        }

        [Test]
        public void ANewRequestForSomethingElseReplacesThePendingConsent()
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);

            s.Api.llRequestPermissions(Owner.ToString(), ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION);
            Reply(dialog, "Allow");

            Assert.That(s.Entry.PermsMask & Bit, Is.EqualTo(0), "the dialog of the replaced request grants nothing");
        }

        [Test]
        public void AskingForNothingReplacesThePendingConsentAndClearsAGrantedBit()
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);
            Reply(dialog, "Allow");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(Bit), "the setup");
            Shown again = AskTheOwner(s.Api);

            s.Api.llRequestPermissions(Owner.ToString(), 0);
            Reply(again, "Allow");

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0), "cleared like every runtime permission, and the late dialog did nothing");
            Assert.That(s.Entry.PermsGranter, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void AnAnswerToAnOlderPermissionQuestionDoesNotGrantAfterTheConsentWasAsked()
        {
            var s = Scripted();
            ViewerOf(Owner, World);
            s.Api.llRequestPermissions(Owner.ToString(), ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION);
            MockClientAPI viewer = ViewerOf(Owner, World);
            Assert.That(viewer.ScriptQuestions, Has.Count.EqualTo(1), "the setup");
            Shown dialog = AskTheOwner(s.Api);

            viewer.AnswerScript(s.Group.RootPart.UUID, s.Item, ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION);

            Assert.That(s.Entry.PermsMask & ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION, Is.EqualTo(0), "the new request replaced the old question");
            Reply(dialog, "Allow");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(Bit));
        }

        // ---------------------------------------------------------------- what loses a pending consent

        [Test]
        public void ThePendingConsentIsLostWhenTheOwnerLeavesTheRegion()
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);

            World.EventManager.TriggerOnRemovePresence(Owner);

            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0));
            Reply(dialog, "Allow");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
        }

        [Test]
        public void ThePendingConsentIsLostWhenTheScriptIsReset()
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);

            s.Api.OnScriptReset();

            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0));
            Reply(dialog, "Allow");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(s.Entry.PermsGranter, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void ThePendingConsentIsLostWhenTheScriptIsRemoved()
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);

            s.Api.OnScriptUnloaded(Halcyon.Phlox.Types.ScriptUnloadReason.Unloaded, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.None);

            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0));
            Reply(dialog, "Allow");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
        }

        [Test]
        public void AnAnswerAfterTheObjectWasRemovedGrantsNothing()
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);

            World.DeleteSceneObject(s.Group, false);
            Reply(dialog, "Allow");

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void AnAnswerAfterTheObjectChangedHandsGrantsNothingAndTellsTheScriptNothing()
        {
            var s = Scripted();
            UUID buyer = Avatar();
            Shown dialog = AskTheOwner(s.Api);

            s.Group.RootPart.OwnerID = buyer;
            Reply(dialog, "Allow");

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0), "the one who answered is no longer the owner");
            Assert.That(RunTimePermissionsEvents(), Is.EqualTo(0), "the answer is dropped: the script of the new owner hears nothing of it");
        }

        [Test]
        public void TheShoutIsOncePerScriptRunAndAResetStartsANewRun()
        {
            UUID taker = Avatar();
            var s = Scripted();

            Transfer(s.Api, taker, Copy);
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Transfer(s.Api, taker, Copy);
            Transfer(s.Api, taker, Take);
            Assert.That(Say.Debug, Is.Empty, "told once");

            s.Api.OnScriptReset();
            Transfer(s.Api, taker, Copy);
            Assert.That(Say.Debug, Has.Count.EqualTo(1), "a new run is told again");
        }

        [Test]
        public void ARefusalForTheMissingPermissionUsesNoTurnOfTheThrottle()
        {
            UUID taker = Avatar();
            var s = Scripted();
            for (int i = 0; i < 50; i++)
                Transfer(s.Api, taker, Copy);

            Shown dialog = AskTheOwner(s.Api);
            Reply(dialog, "Allow");

            for (int i = 0; i < GiftRateLimiter.MaxPerTarget; i++)
                Assert.That(Transfer(s.Api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "transfer " + i);
        }

        [Test]
        public void AfterTheOwnerAllowsTheGiftIsMadeWithEitherFlag()
        {
            UUID taker = Avatar();
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);
            Reply(dialog, "Allow");

            Assert.That(Transfer(s.Api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "a copy");
            Assert.That(Say.Debug, Is.Empty);
            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Has.Count.EqualTo(1));
            Assert.That(Transfer(s.Api, taker, Take).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "the object itself");
            Assert.That(World.GetSceneObjectPart(s.Group.RootPart.LocalId), Is.Null, "gone from the world once it is given");
        }

        [Test]
        public void TheBitIsOnlyGoodFromTheObjectsOwner()
        {
            UUID taker = Avatar();
            var s = Scripted();
            s.Entry.PermsMask = Bit;
            s.Entry.PermsGranter = taker;   // however it came to be: the granter is not the owner

            Assert.That(Transfer(s.Api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_PERMS));
            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
        }

        [Test]
        public void TheBitHeldByAnotherScriptInTheSamePrimIsNotThisScripts()
        {
            UUID taker = Avatar();
            var s = Scripted();
            ScriptIn(s.Group.RootPart, Owner, Bit);   // a second script in the same prim holds the bit, granted by the owner

            Assert.That(Transfer(s.Api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_PERMS), "the permission is the calling script's own");
            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
        }

        [Test]
        public void ADifferentPermissionDoesNotAllowTheGift()
        {
            UUID taker = Avatar();
            var s = Scripted();
            s.Entry.PermsMask = ScriptBaseClass.PERMISSION_DEBIT | ScriptBaseClass.PERMISSION_PRIVILEGED_LAND_ACCESS | ScriptBaseClass.PERMISSION_CHANGE_PERMISSIONS;
            s.Entry.PermsGranter = Owner;

            Assert.That(Transfer(s.Api, taker, Take).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_PERMS));
            Assert.That(World.GetSceneObjectPart(s.Group.RootPart.LocalId), Is.Not.Null);
        }

        [Test]
        public void GivingToTheObjectsOwnerNeedsNoPermission()
        {
            UUID ownerAvatar = Avatar(who: Owner);
            var s = Scripted();

            Assert.That(Transfer(s.Api, ownerAvatar, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "a copy to the owner");
            Assert.That(Say.Debug, Is.Empty, "and nothing is said");
            Assert.That(Transfer(s.Api, ownerAvatar, Take).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "the object to the owner: a take");
        }

        [Test]
        public void AGroupsObjectStaysNoPermsWhateverTheMaskHolds()
        {
            UUID taker = Avatar();
            UUID group = UUID.Random();
            var s = Scripted(owner: group, ownerPresent: false);
            s.Group.RootPart.GroupID = group;
            s.Entry.PermsMask = Bit;
            s.Entry.PermsGranter = group;

            Assert.That(Transfer(s.Api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_PERMS));
            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
        }

        [Test]
        public void ARunningScriptAsksAndThenGives()
        {
            UUID taker = Avatar();
            var s = Scripted();
            Run(s.Group.RootPart, "default { state_entry() { llRequestPermissions(llGetOwner(), HAL_PERMISSION_TRANSFER_OWNERSHIP); } }", s.Item);
            Reply(m_dialogs.Single(), "Allow");

            // the long call itself runs off the script's thread in the engine and is not run by the test's pump: the same script item calls it
            LSLSystemAPI later = ApiFor(s.Group.RootPart, 0, s.Item);
            Assert.That(Transfer(later, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK));

            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- the packet, a child prim, the flood

        [Test]
        public void ARealScriptsRequestIsAnsweredThroughThePacketHandlerAndNoListenerHearsTheAnswer()
        {
            UUID taker = Avatar();
            var s = Scripted();
            m_heard.Clear();
            Run(s.Group.RootPart, "default { state_entry() { llRequestPermissions(llGetOwner(), HAL_PERMISSION_TRANSFER_OWNERSHIP); } }", s.Item);
            Shown dialog = m_dialogs.Single();

            Assert.That(ReplyByPacket(dialog, "Allow"), Is.True);

            Assert.That(s.Entry.PermsMask, Is.EqualTo(Bit));
            Assert.That(s.Entry.PermsGranter, Is.EqualTo(Owner));
            Assert.That(LastRunTimePermissions(), Is.EqualTo(Bit), "the script's run_time_permissions carries the mask");
            Assert.That(m_heard, Is.Empty, "and the reply was never chat");
            Assert.That(Transfer(ApiFor(s.Group.RootPart, 0, s.Item), taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK));
        }


        [Test]
        public void ChatTypedOnTheChannelThroughTheViewersChatPacketIsChatAndNeverGrants()
        {
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);
            m_heard.Clear();
            LLClientView view = ViewerCircuit(Owner);
            ChatFromViewerPacket packet = new ChatFromViewerPacket();
            packet.AgentData.AgentID = Owner;
            packet.AgentData.SessionID = s_session;
            packet.ChatData.Channel = dialog.Channel;
            packet.ChatData.Message = System.Text.Encoding.UTF8.GetBytes("Allow\0");
            packet.ChatData.Type = (byte)ChatTypeEnum.Say;

            Assert.That((bool)typeof(LLClientView).GetMethod("HandleChatFromViewer", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, new object[] { view, packet }), Is.True);

            Assert.That(m_heard, Has.Count.EqualTo(1), "it is ordinary chat: it goes on to whoever listens");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(0), "and it grants nothing");
            Assert.That(RunTimePermissionsEvents(), Is.EqualTo(0));
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(1), "the question is still open");
        }

        [Test]
        public void ADenyThroughThePacketHandlerGrantsNothing()
        {
            var s = Scripted();
            Run(s.Group.RootPart, "default { state_entry() { llRequestPermissions(llGetOwner(), HAL_PERMISSION_TRANSFER_OWNERSHIP); } }", s.Item);

            Assert.That(ReplyByPacket(m_dialogs.Single(), "Deny"), Is.True);

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(LastRunTimePermissions(), Is.EqualTo(0));
        }

        [Test]
        public void AnotherAvatarsPacketThatNamesTheChannelGrantsNothingAndIsNotChat()
        {
            UUID other = Avatar();
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);
            m_heard.Clear();

            Assert.That(ReplyByPacket(dialog, "Allow", agent: other), Is.True);

            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(m_heard, Is.Empty);
            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(1));
        }

        [Test]
        public void AScriptInAChildPrimAsksFromTheChildUnderTheRootsName()
        {
            var s = ScriptedInAChild();

            Shown dialog = AskTheOwner(s.Api);

            Assert.That(dialog.Object, Is.EqualTo(s.Child.UUID), "the dialog's object id is the prim the script is in: the reply carries it back and is matched to it");
            Assert.That(dialog.Name, Is.EqualTo("the root"), "named as the object is, as the viewer's own question names it");
            Assert.That(Reply(dialog, "Allow", obj: s.Group.RootPart.UUID), Is.True, "a reply that names the root is not the child's");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(ReplyByPacket(dialog, "Allow"), Is.True);
            Assert.That(s.Entry.PermsMask, Is.EqualTo(Bit));
        }

        [Test]
        public void TheRequestCostsTheScriptASecondAsADialogDoes()
        {
            var s = Scripted();
            Delays.Clear();

            Run(s.Group.RootPart, "default { state_entry() { llRequestPermissions(llGetOwner(), HAL_PERMISSION_TRANSFER_OWNERSHIP); } }", s.Item);

            Assert.That(Delays, Has.Count.EqualTo(1), "one sleep");
            Assert.That(Delays[0], Is.InRange(900, 1000));
        }

        [Test]
        public void AFloodOfRequestsFromManyScriptsKeepsSixteenPendingAtMostAndTheOldestAreDropped()
        {
            List<(Shown Dialog, TaskInventoryItem Entry)> asked = new List<(Shown, TaskInventoryItem)>();
            for (int i = 0; i < 40; i++)
            {
                var s = Scripted();
                asked.Add((AskTheOwner(s.Api), s.Entry));
            }

            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(16), "no more than 16 questions wait on one owner");
            Reply(asked[0].Dialog, "Allow");
            Assert.That(asked[0].Entry.PermsMask, Is.EqualTo(0), "the oldest was dropped");
            Reply(asked[39].Dialog, "Allow");
            Assert.That(asked[39].Entry.PermsMask, Is.EqualTo(Bit), "the newest is answered");
        }

        [Test]
        public void OneScriptAskingOverAndOverKeepsOnePending()
        {
            var s = Scripted();
            for (int i = 0; i < 300; i++)
                AskTheOwner(s.Api);

            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(1));
            Assert.That(World.ScriptConsents.RetiredCount, Is.LessThanOrEqualTo(ScriptConsentRegistry.MaxRetired));
        }

        // ---------------------------------------------------------------- the consent is looked at again around the slow part

        [TestCase("begin", Copy)]
        [TestCase("begin", Take)]
        [TestCase("reads", Copy)]
        [TestCase("reads", Take)]
        [TestCase("claimed", Take)]
        [TestCase("serialised", Copy)]
        [TestCase("serialised", Take)]
        public void AScriptResetDuringTheGiftStopsItAndTheObjectStaysWhereItWas(string stage, int flags)
        {
            UUID taker = Avatar();
            var s = Scripted();
            Reply(AskTheOwner(s.Api), "Allow");
            World.GiftStageHook = (at, group) => { if (at == stage) s.Api.OnScriptReset(); };

            Assert.That(Transfer(s.Api, taker, flags).Value, Is.Not.EqualTo(ScriptBaseClass.TRANSFER_OK), "the owner's allowance went with the reset");

            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
            Assert.That(World.GetSceneObjectPart(s.Group.RootPart.LocalId), Is.Not.Null, "in the world still");
            Assert.That(s.Group.IsDeleted, Is.False);
            Assert.That(s.Group.IsBeingDerezzed, Is.False, "and can be taken again");
        }

        [TestCase("begin", Copy)]
        [TestCase("begin", Take)]
        [TestCase("reads", Copy)]
        [TestCase("claimed", Take)]
        [TestCase("serialised", Copy)]
        [TestCase("serialised", Take)]
        public void AnObjectSoldDuringTheGiftIsNotGivenByTheNewOwnersNonConsent(string stage, int flags)
        {
            UUID taker = Avatar();
            UUID buyer = Avatar();
            var s = Scripted();
            Reply(AskTheOwner(s.Api), "Allow");
            World.GiftStageHook = (at, group) => { if (at == stage) group.RootPart.OwnerID = buyer; };

            Assert.That(Transfer(s.Api, taker, flags).Value, Is.Not.EqualTo(ScriptBaseClass.TRANSFER_OK), "the buyer never allowed it");

            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
            Assert.That(World.GetSceneObjectPart(s.Group.RootPart.LocalId), Is.Not.Null);
            Assert.That(s.Group.IsBeingDerezzed, Is.False);
        }

        [Test]
        public void AGiftToTheOwnerNeedsNoConsentAtAnyPointOfTheFence()
        {
            UUID ownerAvatar = Avatar(who: Owner);
            var s = Scripted();
            World.GiftStageHook = (at, group) => { if (at == "reads") s.Api.OnScriptReset(); };

            Assert.That(Transfer(s.Api, ownerAvatar, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "a take by its owner: nothing was needed and nothing is looked at again");
        }

        // ---------------------------------------------------------------- a sale

        [Test]
        public void AnAnswerOfTheFormerOwnerAfterASaleDropsAndLeavesWhatTheNewOwnerGrantedAlone()
        {
            UUID buyer = Avatar();
            var s = Scripted();
            Shown dialog = AskTheOwner(s.Api);
            s.Group.RootPart.OwnerID = buyer;
            s.Entry.OwnerID = buyer;
            s.Entry.PermsMask = ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION;   // what the new owner granted
            s.Entry.PermsGranter = buyer;
            int events = RunTimePermissionsEvents();

            Assert.That(Reply(dialog, "Deny"), Is.True, "dropped, not chat");

            Assert.That(s.Entry.PermsMask, Is.EqualTo(ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION), "not wiped");
            Assert.That(s.Entry.PermsGranter, Is.EqualTo(buyer));
            Assert.That(RunTimePermissionsEvents(), Is.EqualTo(events), "and the script hears nothing of it");
        }

        [Test]
        public void AChangeOfOwnerCancelsThePendingConsent()
        {
            var s = Scripted();
            AskTheOwner(s.Api);

            s.Group.ApplyNextOwnerPermissions();   // what a sale or a gift of the object to someone else does

            Assert.That(World.ScriptConsents.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void AnObjectWithAGroupSetButOwnedByAnAvatarStillNeedsTheOwnersConsent()
        {
            UUID taker = Avatar();
            var s = Scripted();
            s.Group.RootPart.GroupID = UUID.Random();   // a group is set, the object is not deeded: the avatar owns it

            Assert.That(Transfer(s.Api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_PERMS), "the consent check is what refuses here");
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Reply(AskTheOwner(s.Api), "Allow");
            Assert.That(Transfer(s.Api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "and allowed, it goes");
        }
    }
}
