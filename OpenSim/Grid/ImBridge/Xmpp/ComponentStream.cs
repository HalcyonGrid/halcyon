using System;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Halcyon.ImBridge.Xmpp
{
    /// <summary>
    /// Placeholder so the contract tests compile and fail for the right reason (brief 41 stage 1 item 2: tests first). Replaced by the real stream in the next commit.
    /// </summary>
    internal sealed class ComponentStream
    {
        public ComponentStream(ComponentOptions options, Func<XElement, Task> handler)
        {
        }

        public bool IsConnected { get { throw new NotImplementedException(); } }

        public Task RunAsync(CancellationToken stopping)
        {
            throw new NotImplementedException();
        }

        public Task<bool> SendAsync(XElement stanza)
        {
            throw new NotImplementedException();
        }
    }
}
