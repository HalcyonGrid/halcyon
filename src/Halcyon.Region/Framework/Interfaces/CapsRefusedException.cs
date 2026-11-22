// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;

namespace Halcyon.Region.Framework.Interfaces
{
    /// <summary>
    /// <see cref="ICapabilitiesModule.CreateCaps"/> found that the agent cannot be given a session (a module set <c>Caps.RefusalReason</c>): the capabilities are removed and the region refuses the agent.
    /// <see cref="Exception.Message"/> is the fixed reason a viewer is shown.
    /// </summary>
    public sealed class CapsRefusedException : Exception
    {
        public CapsRefusedException(string reason) : base(reason)
        {
        }
    }
}
