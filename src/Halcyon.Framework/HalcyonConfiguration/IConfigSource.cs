namespace Halcyon.Configuration
{
    /// <summary>
    /// A set of named sections (<see cref="IConfig"/>), the shape of Nini's <c>IConfigSource</c> limited to what
    /// Halcyon uses. Sources are layered with <see cref="Merge"/>.
    /// </summary>
    public interface IConfigSource
    {
        ConfigCollection Configs { get; }

        /// <summary>Extra spellings <see cref="IConfig.GetBoolean(string)"/> accepts.</summary>
        AliasText Alias { get; }

        /// <summary>Adds an empty section.</summary>
        /// <exception cref="System.ArgumentException">A section of that name exists.</exception>
        IConfig AddConfig(string name);

        /// <summary>
        /// Layers <paramref name="source"/> over this one: its sections are added, and where a section of the same
        /// name exists its keys are copied in, so the merged-in value wins and keys only here stay. Nothing is shared
        /// afterwards: a later change to <paramref name="source"/> does not show here. Its boolean aliases are added to this source's.
        /// </summary>
        void Merge(IConfigSource source);
    }
}
