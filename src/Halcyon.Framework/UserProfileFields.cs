// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;

namespace Halcyon.Framework
{
    /// <summary>
    /// The columns of an account's row a profile update writes. A region keeps a copy of each profile for minutes and the user server writes the
    /// same row at log-in and log-off, so an update that wrote the whole copy undid what another region or process stored since (a home set in one
    /// region, then a profile text saved in another whose copy was older, put the old home back). An update names what it changed, and only
    /// those columns are written.
    /// </summary>
    [Flags]
    public enum UserProfileFields
    {
        None = 0,
        AboutText = 1 << 0,
        FirstLifeAboutText = 1 << 1,
        Image = 1 << 2,
        FirstLifeImage = 1 << 3,
        ProfileUrl = 1 << 4,

        /// <summary>The home region (its handle and ID), position and look-at, together.</summary>
        Home = 1 << 5,

        /// <summary>
        /// The home region's ID alone, written only while the stored home region handle is the copy's: the repair a region makes when the ID no
        /// longer names a region but the handle does. A home set elsewhere since the copy was read is not touched.
        /// </summary>
        HomeRegionId = 1 << 6,

        LastLogin = 1 << 7,

        /// <summary>
        /// Every column the update has always written (names, email, home, the profile texts and images, flags, god level, custom type, web
        /// log-in key, dates and URIs): what an update from a process that names no fields (a 10.0.0 region) means.
        /// </summary>
        All = ~0,
    }
}
