using System.Threading;
using System.Threading.Tasks;

namespace CX_RAI.Services
{
    internal static class TaskCancellation
    {
        internal static async Task<T> WaitAsync<T>(Task<T> pending, CancellationToken cancellationToken)
        {
            var cancelled = new TaskCompletionSource<bool>();
            using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
            {
                if (cancellationToken.IsCancellationRequested ||
                    !pending.IsCompleted && await Task.WhenAny(pending, cancelled.Task).ConfigureAwait(false) != pending)
                {
                    Observe(pending);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                return await pending.ConfigureAwait(false);
            }
        }

        internal static void Observe(Task pending)
        {
            _ = pending.ContinueWith(task => { var ignored = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
