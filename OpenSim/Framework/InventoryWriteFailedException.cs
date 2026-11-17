using System;

namespace OpenSim.Framework
{
    /// <summary>
    /// A write the inventory store did not complete: the transaction did not commit, after the deadlock reruns were used up
    /// (handoff brief 36, docs/inventory/write-failures.md). It is not a refusal (a rule, an owner check, a missing row), and it is
    /// told from a failed <em>read</em> (also a plain <see cref="InventoryStorageException"/>, such as "no root") so that the one
    /// 503 "The inventory store did not complete the change." is only ever the answer to a write.
    /// The message is fixed and nothing is attached: no inner exception, no error details, no SQL, no name, no id.
    ///
    /// A write that threw this did not necessarily fail to commit: a connection that drops during the commit may have committed
    /// (the limit is stated in the write-failures page). A caller that must not lose something prefers a duplicate to a loss.
    /// </summary>
    public sealed class InventoryWriteFailedException : InventoryStorageException
    {
        /// <summary>The fixed text of the exception and of the 503 answer.</summary>
        public const string FixedMessage = "The inventory store did not complete the change.";

        public InventoryWriteFailedException()
            : base(FixedMessage)
        {
        }
    }
}
