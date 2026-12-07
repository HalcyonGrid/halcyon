// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using Halcyon.Framework;
using Halcyon.Grid.UserServer.Modules;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// A 10.0.1 region's <c>update_user_profile</c> names the fields it changed in <c>changed</c> (its other values are from a copy that may be
    /// minutes old); the user server applies and writes only those. A request without the key (a 10.0.0 region) is written whole, as before.
    /// </summary>
    [TestFixture]
    public sealed class ProfileUpdateFieldsTests
    {
        [Test]
        public void TheUserServerReadsTheFieldsARegionNamesAndIgnoresNamesItDoesNotKnow()
        {
            Assert.That(UserManager.ParseProfileFields("AboutText, Image"), Is.EqualTo(UserProfileFields.AboutText | UserProfileFields.Image));
            Assert.That(UserManager.ParseProfileFields("Home,SomethingLater"), Is.EqualTo(UserProfileFields.Home), "a name a later version adds is ignored");
            Assert.That(UserManager.ParseProfileFields("All"), Is.EqualTo(UserProfileFields.None), "a region never asks for the whole row by name");
            Assert.That(UserManager.ParseProfileFields(""), Is.EqualTo(UserProfileFields.None));
            Assert.That(UserManager.ParseProfileFields(null), Is.EqualTo(UserProfileFields.None));
            Assert.That(UserManager.ParseProfileFields((UserProfileFields.AboutText | UserProfileFields.HomeRegionId).ToString()),
                Is.EqualTo(UserProfileFields.AboutText | UserProfileFields.HomeRegionId), "what a region sends is read back");
        }
    }
}
