using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CX_RAI.Services
{
    internal static class SseLineReader
    {
        internal static async Task<string> ReadAsync(StreamReader reader, CancellationToken cancellationToken, Task pendingWork = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task<string> read = reader.ReadLineAsync();
            try
            {
                // A failed tool-result POST must wake a silent SSE read immediately.
                if (pendingWork != null)
                {
                    await TaskCancellation.WaitAsync(Task.WhenAny(read, pendingWork), cancellationToken).ConfigureAwait(false);
                    if (pendingWork.IsCompleted) await pendingWork.ConfigureAwait(false);
                }
                return await TaskCancellation.WaitAsync(read, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                TaskCancellation.Observe(read);
                throw;
            }
        }
    }
}
