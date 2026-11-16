/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.FrameworkTests
{
    /// <summary>
    /// The first rez after a transfer (ADR inventory/0002 point 12): the parts get the item's permissions, not its
    /// next-owner mask. The scenarios are the ones brief 28 lists; "before" is the rule the region had, computed here for
    /// comparison, so each test says what changed.
    /// </summary>
    [TestFixture]
    public class FirstRezPermissionsTests
    {
        private const uint C = (uint)PermissionMask.Copy;
        private const uint M = (uint)PermissionMask.Modify;
        private const uint T = (uint)PermissionMask.Transfer;
        private const uint E = (uint)PermissionMask.Export;
        private const uint Move = (uint)PermissionMask.Move;
        private const uint Full = (uint)PermissionMask.All;   // includes move and damage
        private const uint Mct = M | C | T;

        private static PartPermissionMasks Part(uint baseMask, uint owner, uint everyone, uint next, uint group = 0)
        {
            return new PartPermissionMasks { Base = baseMask, Owner = owner, Everyone = everyone, Next = next, Group = group };
        }

        /// <summary>The region's rule before point 12, for one part with no linked siblings (GetEffectiveNextPermissions of one part).</summary>
        private static PartPermissionMasks Before(PartPermissionMasks part, bool slam, uint itemEveryone, uint itemNext)
        {
            if (slam)
            {
                part.Everyone = itemEveryone;
                part.Next = itemNext;
                part.Group = 0;
            }
            uint nperms = Full | E;
            if ((part.Next & M) == 0) nperms &= ~M;
            if ((part.Next & C) == 0) nperms &= ~C;
            if ((part.Next & T) == 0) nperms &= ~T;
            if ((nperms & Mct) != Mct) nperms &= ~E;
            if ((part.Everyone & E) != 0) nperms |= E; else nperms &= ~E;
            part.Base &= nperms;
            part.Owner &= nperms;
            part.Everyone &= nperms;
            return part;
        }

        [Test]
        public void NoEditTheRecipientsObjectIsAsBefore()
        {
            // The creator's object is full; next owner may not modify. The give reduced the item: base and current to no-mod.
            PartPermissionMasks asset = Part(Full | E, Full | E, 0, C | T | Move);
            uint itemBase = (Full | E) & (C | T | Move), itemCurrent = itemBase;

            PartPermissionMasks after = FirstRezPermissions.Apply(asset, itemBase, itemCurrent, false, 0, C | T | Move);
            PartPermissionMasks before = Before(asset, false, 0, C | T | Move);

            Assert.That(after.Base & Mct, Is.EqualTo(C | T));
            Assert.That(after.Owner & Mct, Is.EqualTo(C | T));
            Assert.That(after.Base & Mct, Is.EqualTo(before.Base & Mct), "unchanged from before");
            Assert.That(after.Owner & Mct, Is.EqualTo(before.Owner & Mct));
        }

        [Test]
        public void TheSenderEditedNextOwnerBeforeGivingTheSlamIsAsBefore()
        {
            // The sender set next owner to copy only and everyone to copy: the slam bit is on the item.
            PartPermissionMasks asset = Part(Full | E, Full | E, 0, Full);
            uint itemNext = C | Move, itemEveryone = C;
            uint itemBase = (Full | E) & itemNext, itemCurrent = itemBase;

            PartPermissionMasks after = FirstRezPermissions.Apply(asset, itemBase, itemCurrent, true, itemEveryone, itemNext);
            PartPermissionMasks before = Before(asset, true, itemEveryone, itemNext);

            Assert.That(after.Base & Mct, Is.EqualTo(C));
            Assert.That(after.Owner & Mct, Is.EqualTo(C));
            Assert.That(after.Next, Is.EqualTo(itemNext));
            Assert.That(after.Group, Is.EqualTo(0u));
            Assert.That(after.Base & Mct, Is.EqualTo(before.Base & Mct), "unchanged from before");
            Assert.That(after.Everyone & Mct, Is.EqualTo(before.Everyone & Mct));
        }

        [Test]
        public void TheRecipientEditsNextOwnerBeforeRezzingAndKeepsTheirOwnPermissions()
        {
            // Full object given full; the recipient, before rezzing, sets next owner to no-modify (the edit sets the slam bit).
            PartPermissionMasks asset = Part(Full | E, Full | E, 0, Full);
            uint itemBase = Full | E, itemCurrent = Full | E, itemNext = C | T | Move;

            PartPermissionMasks after = FirstRezPermissions.Apply(asset, itemBase, itemCurrent, true, 0, itemNext);
            PartPermissionMasks before = Before(asset, true, 0, itemNext);

            Assert.That(after.Base & Mct, Is.EqualTo(Mct), "the recipient keeps modify");
            Assert.That(after.Owner & Mct, Is.EqualTo(Mct));
            Assert.That(after.Next, Is.EqualTo(itemNext), "their choice, for whoever gets it next");
            Assert.That(before.Owner & M, Is.EqualTo(0u), "before: the recipient's own object lost modify (the defect)");
        }

        [Test]
        public void AChainKeepsEveryReductionAndNothingMore()
        {
            // A gives B a full object with next owner no-mod. B, before rezzing, sets next owner to no-copy as well and gives it to C.
            uint aNext = C | T | Move;
            uint bBase = (Full | E) & aNext, bCurrent = bBase;                 // B's item after A's give
            uint bNext = T | Move;                                              // B's edit (limited by B's base)
            PartPermissionMasks asset = Part(Full | E, Full | E, 0, aNext);    // A's asset, never rezzed by B

            PartPermissionMasks forB = FirstRezPermissions.Apply(asset, bBase, bCurrent, true, 0, bNext);
            Assert.That(forB.Owner & Mct, Is.EqualTo(C | T), "B keeps copy: B's own edit does not cut B");

            uint cBase = bBase & bNext, cCurrent = bCurrent & bNext;           // C's item after B's give
            PartPermissionMasks forC = FirstRezPermissions.Apply(asset, cBase, cCurrent, true, 0, bNext);
            Assert.That(forC.Owner & Mct, Is.EqualTo(T), "C gets A's and B's reductions");
            Assert.That(forC.Base & Mct, Is.EqualTo(T));
        }

        [Test]
        public void ACoalescedObjectsBlockNarrowerThanTheItemIsNeverWidenedByTheItemsEdit()
        {
            // One object of a coalesced item: its own stored block lets the next owner copy and transfer only, and shows no
            // everyone permissions. The recipient edited the item's next owner to full and everyone to copy (the item's base
            // is the intersection of the objects', so it allows it); the edit sets the slam bit on the item.
            PartPermissionMasks block = Part(Full | E, Full | E, 0, C | T | Move);
            uint itemBase = Full | E, itemCurrent = Full | E, itemNext = Full, itemEveryone = C;

            PartPermissionMasks single = FirstRezPermissions.Apply(block, itemBase, itemCurrent, true, itemEveryone, itemNext);
            Assert.That(single.Next, Is.EqualTo(itemNext), "an object that is not part of a coalesced item takes the item's next owner mask");

            PartPermissionMasks coalesced = FirstRezPermissions.Apply(block, itemBase, itemCurrent, true, itemEveryone, itemNext, coalesced: true);
            Assert.That(coalesced.Next, Is.EqualTo(C | T | Move), "the object's own next-owner mask is intersected with the item's, never replaced");
            Assert.That(coalesced.Everyone, Is.EqualTo(0u), "likewise everyone");
            Assert.That(coalesced.Group, Is.EqualTo(0u));
        }

        [Test]
        public void ACoalescedObjectsNextOwnerMaskIsCutByTheItemsWithOrWithoutTheSlam()
        {
            PartPermissionMasks block = Part(Full | E, Full | E, 0, Full);
            uint itemBase = (Full | E) & (C | T | Move), itemCurrent = itemBase, itemNext = C | T | Move;

            Assert.That(FirstRezPermissions.Apply(block, itemBase, itemCurrent, false, 0, itemNext, coalesced: true).Next, Is.EqualTo(C | T | Move));
            Assert.That(FirstRezPermissions.Apply(block, itemBase, itemCurrent, true, 0, itemNext, coalesced: true).Next, Is.EqualTo(C | T | Move));
        }

        [Test]
        public void TheSlamOfACoalescedItemIsInTheItemOrInTheObjectsBlock()
        {
            Assert.That(FirstRezPermissions.IsSlammed(0x8 | Mct, 0), Is.True, "the item has it");
            Assert.That(FirstRezPermissions.IsSlammed(Mct, 0x8 | Mct), Is.True, "the object's block has it");
            Assert.That(FirstRezPermissions.IsSlammed(Mct, Mct), Is.False);
        }

        [Test]
        public void TheExportBitKeepsTheRuleTheRezAlwaysHad()
        {
            PartPermissionMasks exported = Part(Full | E, Full | E, E, Full);
            PartPermissionMasks notExported = Part(Full | E, Full | E, 0, Full);

            Assert.That(FirstRezPermissions.Apply(exported, Full | E, Full | E, false, 0, Full).Base & E, Is.EqualTo(E), "kept where everyone has it");
            Assert.That(FirstRezPermissions.Apply(notExported, Full | E, Full | E, false, 0, Full).Base & E, Is.EqualTo(0u), "cleared where it does not");
        }

        [Test]
        public void NoPermissionIsEverRaised()
        {
            Random random = new Random(20261115);
            for (int i = 0; i < 20000; i++)
            {
                PartPermissionMasks part = Part((uint)random.Next(), (uint)random.Next(), (uint)random.Next(), (uint)random.Next(), (uint)random.Next());
                uint itemBase = (uint)random.Next(), itemCurrent = (uint)random.Next(), itemEveryone = (uint)random.Next(), itemNext = (uint)random.Next();
                bool slam = random.Next(2) == 0;
                bool coalesced = random.Next(2) == 0;

                PartPermissionMasks r = FirstRezPermissions.Apply(part, itemBase, itemCurrent, slam, itemEveryone, itemNext, coalesced);

                // Base and owner: never more than the asset had, nor (export aside) than the item has.
                Assert.That(r.Base & ~part.Base, Is.EqualTo(0u), "base raised over the asset's");
                Assert.That(r.Owner & ~part.Owner, Is.EqualTo(0u), "owner raised over the asset's");
                Assert.That(r.Base & ~E & ~itemBase, Is.EqualTo(0u), "base raised over the item's");
                Assert.That(r.Base & ~E & ~itemCurrent, Is.EqualTo(0u), "base raised over the item's current (owner) mask");
                Assert.That(r.Owner & ~E & ~itemCurrent, Is.EqualTo(0u), "owner raised over the item's");

                // Everyone: never more than the item's current; and never more than what it started from: the part's own, or
                // under the slam the item's (a slam sets it from the viewer's edit and then cuts it; it is not bounded by the
                // part's own, except for an object of a coalesced item, which is bounded by both).
                Assert.That(r.Everyone & ~E & ~itemCurrent, Is.EqualTo(0u), "everyone raised over the item's current");
                uint everyoneStart = slam ? itemEveryone : part.Everyone;
                Assert.That(r.Everyone & ~everyoneStart, Is.EqualTo(0u), "everyone raised");
                if (coalesced)
                    Assert.That(r.Everyone & ~part.Everyone, Is.EqualTo(0u), "a coalesced object's everyone raised over its own");

                // Next owner: the part's own, or under the slam the item's (the viewer's edit); nothing else ever puts a bit in it.
                // An object of a coalesced item is bounded by its own and by the item's, with or without the slam.
                uint nextStart = slam ? itemNext : part.Next;
                Assert.That(r.Next & ~nextStart, Is.EqualTo(0u), "next owner raised");
                if (coalesced)
                {
                    Assert.That(r.Next & ~part.Next, Is.EqualTo(0u), "a coalesced object's next owner raised over its own");
                    Assert.That(r.Next & ~itemNext, Is.EqualTo(0u), "a coalesced object's next owner raised over the item's");
                }
                else if (!slam)
                    Assert.That(r.Next, Is.EqualTo(part.Next), "without a slam a single object's next-owner mask is as the asset has it");

                Assert.That(r.Group, Is.EqualTo(slam ? 0u : part.Group));
            }
        }

        [Test]
        public void ThePartsAndTheirContentsAreCutWhenAPartIsRezzedAfterATransfer()
        {
            SceneObjectPart part = SceneUtil.RandomSOP("given", 1);
            part.BaseMask = Full | E;
            part.OwnerMask = Full | E;
            part.EveryoneMask = 0;
            part.NextOwnerMask = Full;
            new SceneObjectGroup(part);
            TaskInventoryItem notecard = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "no-copy note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                BasePermissions = Full, CurrentPermissions = Full, EveryonePermissions = 0, NextPermissions = M | T | Move,
            };
            part.Inventory.AddInventoryItem(notecard, false, false);

            // The item: the object as taken with a no-copy notecard inside is no-copy (GetEffectivePermissions(true) at the take).
            uint itemBase = (Full | E) & ~C, itemCurrent = itemBase;
            part.ApplyItemPermissionsAfterTransfer(itemBase, itemCurrent, false, 0, Full);

            Assert.That(part.BaseMask & C, Is.EqualTo(0u), "the contents' restriction is in the part now (the one behaviour change)");
            Assert.That(part.OwnerMask & C, Is.EqualTo(0u));
            Assert.That(part.Inventory.GetInventoryItem(notecard.ItemID).CurrentPermissions & C, Is.EqualTo(0u), "the notecard gets its next-owner permissions, as before");
        }
    }
}
