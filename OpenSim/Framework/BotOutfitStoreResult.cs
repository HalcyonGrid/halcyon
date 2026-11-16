namespace OpenSim.Framework
{
    /// <summary>
    /// What storing a bot outfit came to. A write that is refused or fails is not "done": the script that asked is told.
    /// </summary>
    public enum BotOutfitStoreResult
    {
        /// <summary>The outfit, with all its attachments, is stored.</summary>
        Stored,

        /// <summary>Nothing was stored (the store refused it, could not be reached or did not say yes); an outfit that was there is as it was.</summary>
        Failed,
    }
}
