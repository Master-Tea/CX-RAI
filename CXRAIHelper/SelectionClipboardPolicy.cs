using System;

namespace CXRAIHelper
{
    // A selection may use text the user explicitly copied. This policy never writes
    // the clipboard or sends input; every asynchronous result is fenced to its source.
    internal sealed class SelectionClipboardPolicy
    {
        internal sealed class Ticket
        {
            internal long Generation;
            internal IntPtr Window;
            internal uint ProcessId;
            internal uint InitialSequence;
            internal uint CopiedSequence;
            internal int X, Y;
            internal DateTime ExpiresUtc;
        }

        private readonly object _gate = new object();
        private long _generation;
        private Ticket _current;
        private uint _readingSequence;

        internal Ticket Begin(IntPtr window, uint processId, uint sequence, int x, int y, DateTime now)
        {
            lock (_gate)
            {
                _readingSequence = sequence;
                return _current = new Ticket { Generation = ++_generation, Window = window,
                    ProcessId = processId, InitialSequence = sequence, X = x, Y = y,
                    ExpiresUtc = now.AddSeconds(15) };
            }
        }

        internal void Cancel() { lock (_gate) { _current = null; ++_generation; } }

        internal bool IsCurrent(Ticket ticket, IntPtr foreground, DateTime now)
        {
            lock (_gate)
                return ticket != null && _current != null && ticket.Generation == _current.Generation &&
                    foreground != IntPtr.Zero && foreground == ticket.Window && now <= ticket.ExpiresUtc;
        }

        internal Ticket TryRead(IntPtr foreground, uint ownerProcessId, uint sequence, DateTime now)
        {
            lock (_gate)
            {
                var ticket = _current;
                if (!IsCurrent(ticket, foreground, now) || ownerProcessId == 0 ||
                    ownerProcessId != ticket.ProcessId || sequence == 0 ||
                    sequence == ticket.InitialSequence || sequence == _readingSequence)
                    return null;
                _readingSequence = sequence;
                return new Ticket { Generation = ticket.Generation, Window = ticket.Window,
                    ProcessId = ticket.ProcessId, InitialSequence = ticket.InitialSequence,
                    CopiedSequence = sequence, X = ticket.X, Y = ticket.Y, ExpiresUtc = ticket.ExpiresUtc };
            }
        }

        internal bool CanPublish(Ticket ticket, IntPtr foreground, uint sequence, DateTime now)
        {
            lock (_gate)
                return IsCurrent(ticket, foreground, now) &&
                    (ticket.CopiedSequence == 0 || sequence == ticket.CopiedSequence);
        }

        internal bool Complete(Ticket ticket, IntPtr foreground, uint sequence, DateTime now)
        {
            lock (_gate)
            {
                if (!CanPublish(ticket, foreground, sequence, now)) return false;
                _current = null;
                return true;
            }
        }
    }
}
