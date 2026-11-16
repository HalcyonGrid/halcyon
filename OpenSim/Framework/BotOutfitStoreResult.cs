namespace OpenSim.Framework
{
    /// <summary>
    /// What storing a bot outfit came to. A write that is refused or fails is not "done": the script that asked is told.
    /// </summary>
    public enum BotOutfitStoreResult
    {
        /// <summary>The outfit, with all its attachments, is stored.</summary>
        Stored,

        /// <summary>
        /// The name is a new one and the owner already has as many outfits as the limit allows. Nothing was stored. An outfit
        /// that is replaced adds none, so it is never refused for this.
        /// </summary>
        LimitReached,

        /// <summary>Nothing was stored (the store refused it, could not be reached or did not say yes); an outfit that was there is as it was.</summary>
        Failed,
    }
}
