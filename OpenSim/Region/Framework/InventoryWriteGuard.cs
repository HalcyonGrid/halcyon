using System;
using OpenSim.Framework;

namespace OpenSim.Region.Framework
{
    /// <summary>
    /// What a viewer-facing inventory handler does when the store does not complete a write (handoff brief 36; the policy is
    /// docs/inventory/write-failures.md). A failed write throws the plain <see cref="InventoryStorageException"/>; a refusal
    /// (a rule, an owner check, a missing row) is one of its three subclasses, <see cref="InventoryObjectMissingException"/>,
    /// <see cref="InventorySecurityException"/> and <see cref="InventoryRuleException"/>, and is not handled here.
    /// </summary>
    public static class InventoryWriteGuard
    {
        /// <summary>The one text the viewer is shown, here and nowhere else.</summary>
        public const string AlertText = "Your inventory could not be updated. Please try again later.";

        /// <summary>True for the plain exception a failed write throws, false for a refusal or anything else.</summary>
        public static bool IsFailure(Exception e)
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Runs a write. A refusal propagates, as it always has. A failed write is logged once, with the ids in
        /// <paramref name="what"/> and never the exception, the viewer (when there is one) is told with
        /// <see cref="AlertText"/>, and false comes back.
        /// </summary>
        /// <param name="client">The viewer to tell; null when the write was not made for a viewer (nothing is sent).</param>
        /// <param name="what">A verb and the ids, such as "Moving folder {id}": no names, no text a resident wrote.</param>
        /// <param name="write">The write.</param>
        /// <returns>True when the write completed.</returns>
        public static bool Run(IClientAPI client, string what, Action write)
        {
            throw new NotImplementedException();
        }
    }
}
