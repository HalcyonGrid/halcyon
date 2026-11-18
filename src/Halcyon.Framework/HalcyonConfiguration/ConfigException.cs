using System;

namespace Halcyon.Configuration
{
    /// <summary>A configuration file or value that cannot be read. The message says which file, and where in it.</summary>
    public sealed class ConfigException : Exception
    {
        public ConfigException(string message) : base(message)
        {
        }

        public ConfigException(string message, Exception inner) : base(message, inner)
        {
        }
    }
}
