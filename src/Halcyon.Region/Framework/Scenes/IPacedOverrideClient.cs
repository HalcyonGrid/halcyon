namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// A viewer's circuit that paces the PBR override messages of prims with its own pull of updates (<c>LLClientView</c>), where a client without a circuit (a test's, a bot's) is told at once. A message that is
    /// asked for is made when its turn comes, from the prim as it is then, after the prim's own update has left (handoff brief 123).
    /// </summary>
    internal interface IPacedOverrideClient
    {
        /// <summary>
        /// Tells the viewer the prim's whole override set when its turn comes: after the prim's update, a few messages a pull. Asked again while it waits, it is the same one message. A kill of the prim before its
        /// turn takes it away.
        /// </summary>
        void QueuePrimOverrides(SceneObjectPart part);
    }
}
