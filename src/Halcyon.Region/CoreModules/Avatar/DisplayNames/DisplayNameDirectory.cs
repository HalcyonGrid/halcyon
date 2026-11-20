// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.DisplayNames
{
    public sealed class DisplayNameDirectory
    {
        public const int DefaultMaxEntries = 2048;
        public const int DefaultSeconds = 30;

        public DisplayNameDirectory(Func<UUID, AgentNames> load, Func<long> clockMilliseconds = null, int maxEntries = DefaultMaxEntries, int seconds = DefaultSeconds)
        {
            throw new NotImplementedException();
        }

        public int Count { get { throw new NotImplementedException(); } }

        public AgentNames Get(UUID id) { throw new NotImplementedException(); }

        public void Forget(UUID id) { throw new NotImplementedException(); }
    }
}
