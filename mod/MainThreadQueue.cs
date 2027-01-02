using System.Collections.Concurrent;
using System.Text.Json;

namespace MelvorBridge;

/// <summary>Thrown by a command that cannot be carried out. Code becomes the error code in the reply.</summary>
public sealed class CommandException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Thrown by a command that wants to be tried again on the next frame (the character is stunned, for example).</summary>
public sealed class RetryException(string reason) : Exception(reason);

/// <summary>
/// Runs work on the game's main thread, the only thread that may touch the game. A job that ran out of time is
/// abandoned before it starts, so a caller that was told "timeout" never sees the command happen later.
/// The result is turned into JSON there too: what a command returns may still read the game (or the request) while
/// it is written out, and must not do that on another thread or after the request is gone.
/// </summary>
public sealed class MainThreadQueue
{
    sealed class Job(Func<object?> work, DateTime deadline)
    {
        public readonly Func<object?> Work = work;
        public readonly DateTime Deadline = deadline;
        public readonly TaskCompletionSource<JsonElement> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? RetryReason;
        int _claimed;
        public bool Claim() => Interlocked.CompareExchange(ref _claimed, 1, 0) == 0;
        public void Release() => Volatile.Write(ref _claimed, 0);
    }

    readonly ConcurrentQueue<Job> _jobs = new();

    public async Task<JsonElement> Run(Func<object?> work, TimeSpan timeout)
    {
        var job = new Job(work, DateTime.UtcNow + timeout);
        _jobs.Enqueue(job);
        while (await Task.WhenAny(job.Done.Task, Task.Delay(100)) != job.Done.Task)
        {
            if (DateTime.UtcNow < job.Deadline || !job.Claim()) continue;
            throw new CommandException("timeout", job.RetryReason
                ?? "The game did not answer in time. It may be loading, computing offline progress or minimised.");
        }
        return await job.Done.Task;
    }

    /// <summary>Called once per frame on the main thread.</summary>
    public void RunPending()
    {
        for (int n = _jobs.Count; n > 0 && _jobs.TryDequeue(out Job? job); n--)
        {
            if (!job.Claim()) continue;
            try { job.Done.SetResult(JsonSerializer.SerializeToElement(job.Work(), HttpServer.Json)); }
            catch (RetryException e)
            {
                job.RetryReason = e.Message;
                job.Release();
                _jobs.Enqueue(job);
            }
            catch (Exception e) { job.Done.SetException(e); }
        }
    }
}
