using System.Threading;

namespace CS2MCP
{
    /// <summary>
    /// Decides, once, whether a queued request runs or is given up. The game
    /// thread calls TryBegin before executing it; the listener thread calls
    /// TryAbandon when the client's wait has timed out. Only one can succeed,
    /// so a request reported as "not executed" can never run later.
    /// </summary>
    internal sealed class RequestGate
    {
        private const int Queued = 0;
        private const int Started = 1;
        private const int Abandoned = 2;

        private int m_State = Queued;

        internal bool TryBegin()
        {
            return Interlocked.CompareExchange(ref m_State, Started, Queued) == Queued;
        }

        internal bool TryAbandon()
        {
            return Interlocked.CompareExchange(ref m_State, Abandoned, Queued) == Queued;
        }
    }
}
