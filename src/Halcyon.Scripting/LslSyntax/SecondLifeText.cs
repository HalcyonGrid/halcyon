// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

namespace Halcyon.Scripting.LslSyntax
{
    /// <summary>
    /// What Second Life's definitions say about one function or event: its tooltip (null when it has none) and each argument's name, type and tooltip, in order.
    /// The data is <c>SecondLifeLslText</c> (generated); a name Halcyon words differently is in <c>SecondLifeTextOverrides</c>.
    /// </summary>
    internal sealed class SecondLifeCallText
    {
        public SecondLifeCallText(string tooltip, params SecondLifeArgumentText[] arguments)
        {
            Tooltip = tooltip;
            Arguments = arguments;
        }

        public string Tooltip { get; }

        public SecondLifeArgumentText[] Arguments { get; }
    }

    /// <summary>One argument as Second Life's definitions give it: the name, the LSL type name and the tooltip (null when it has none).</summary>
    internal sealed class SecondLifeArgumentText
    {
        public SecondLifeArgumentText(string name, string type, string tooltip)
        {
            Name = name;
            Type = type;
            Tooltip = tooltip;
        }

        public string Name { get; }

        public string Type { get; }

        public string Tooltip { get; }
    }
}
