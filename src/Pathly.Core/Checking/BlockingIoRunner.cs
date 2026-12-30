using Microsoft.Win32.SafeHandles;
using Pathly.Core.Native;

namespace Pathly.Core.Checking;

/// <summary>
/// Runs blocking calls that may hang (network shares, removable media) on dedicated background threads, never on
/// the thread pool. A slot is held until its thread really ends, so hung calls can't accumulate threads.
/// </summary>
public sealed class BlockingIoRunner(int maxThreads)
{
    private readonly SemaphoreSlim _slots = new(maxThreads, maxThreads);

    /// <exception cref="TimeoutException">The call, or the wait for a free thread, exceeded the timeout.</exception>
    public async Task<T> RunAsync<T>(Func<T> work, TimeSpan timeout, CancellationToken ct, TimeSpan? slotTimeout = null)
    {
        if (!await _slots.WaitAsync(slotTimeout ?? timeout * 3, ct).ConfigureAwait(false)) throw new TimeoutException();

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        SafeWaitHandle? handle = null;
        var thread = new Thread(() =>
        {
            const uint threadTerminate = 0x0001; // the right CancelSynchronousIo requires
            Volatile.Write(ref handle, NativeMethods.OpenThread(threadTerminate, false, NativeMethods.GetCurrentThreadId()));
            try { completion.TrySetResult(work()); }
            catch (Exception e) { completion.TrySetException(e); }
            finally { _slots.Release(); }
        }) { IsBackground = true, Name = "Pathly slow I/O" };

        try { thread.Start(); }
        catch { _slots.Release(); throw; }

        try
        {
            return await completion.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            Abandon(completion.Task, () => Volatile.Read(ref handle));
            _ = completion.Task.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default); // observe a late failure
            throw;
        }
    }

    /// <summary>Keeps asking Windows to abort the call until its thread ends. The request itself can block while the
    /// network stack is busy, so the caller never waits for it. At most one such thread exists per occupied slot.</summary>
    private static void Abandon(Task call, Func<SafeWaitHandle?> handle) => new Thread(() =>
    {
        while (!call.IsCompleted)
        {
            if (handle() is { IsInvalid: false } h) NativeMethods.CancelSynchronousIo(h);
            Thread.Sleep(250);
        }
    }) { IsBackground = true, Name = "Pathly I/O cancel" }.Start();
}
