// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Collections.Generic;
using Halcyon.Region.ClientStack.LindenUDP;
using NUnit.Framework;

namespace Halcyon.Region.Tests.ClientStack
{
    /// <summary>The first refused non-bake <c>RequestImage</c> of a circuit is logged once at Debug; the thousands after it are not logged or counted (docs/legacy-viewer-paths.md item 1).</summary>
    [TestFixture]
    public class NonBakeImageNoticeTests
    {
        [Test]
        public void ThousandsOfRefusalsOnOneCircuitMakeOneDebugLineThatNamesTheAgentAndNotTheTexture()
        {
            List<string> lines = new List<string>();
            NonBakeImageNotice notice = new NonBakeImageNotice(() => "Test Resident (00000000-0000-0000-0000-000000000001)", lines.Add);

            for (int i = 0; i < 5000; i++)
                notice.Refused();

            Assert.That(lines, Has.Count.EqualTo(1));
            Assert.That(lines[0], Does.Contain("Test Resident (00000000-0000-0000-0000-000000000001)").And.Contain("docs/legacy-viewer-paths.md"));
        }

        [Test]
        public void EachCircuitHasItsOwnNotice()
        {
            List<string> lines = new List<string>();
            NonBakeImageNotice first = new NonBakeImageNotice(() => "A", lines.Add);
            NonBakeImageNotice second = new NonBakeImageNotice(() => "B", lines.Add);

            first.Refused();
            second.Refused();

            Assert.That(lines, Has.Count.EqualTo(2));
        }
    }
}
