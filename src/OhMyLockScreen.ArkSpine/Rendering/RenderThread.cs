using System.Diagnostics;

namespace OhMyLockScreen.ArkSpine.Rendering;

/// <summary>One serial D3D queue per view. Only the view thread submits work.</summary>
internal sealed class RenderThread
{
    [ThreadStatic] private static RenderThread? _current;
    internal static RenderThread Current => _current ??= new();

    private readonly Queue<Action> _jobs = new();
    private Thread? _thread;
    private int _targets;

    // Keep the same thread (and thread-local graphics device) until the last
    // surface has been released. A new view session can reuse a draining queue.
    internal void Retain()
    {
        lock (_jobs) _targets++;
    }

    internal void Release()
    {
        lock (_jobs)
        {
            _targets--;
            Monitor.Pulse(_jobs);
        }
    }

    internal void Post(Action job)
    {
        lock (_jobs)
        {
            if (_thread == null)
            {
                var thread = new Thread(Run) { IsBackground = true, Name = "ArkSpine.Render" };
                thread.UnsafeStart();
                _thread = thread;
            }
            _jobs.Enqueue(job);
            Monitor.Pulse(_jobs);
        }
    }

    // The app's suspension deferral must include already queued GPU cleanup.
    internal Task DrainAsync()
    {
        lock (_jobs)
        {
            if (_thread == null) return Task.CompletedTask;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _jobs.Enqueue(done.SetResult);
            Monitor.Pulse(_jobs);
            return done.Task;
        }
    }

    private void Run()
    {
        while (true)
        {
            Action job;
            lock (_jobs)
            {
                while (_jobs.Count == 0)
                {
                    if (_targets == 0)
                    {
                        _thread = null;
                        return;
                    }
                    Monitor.Wait(_jobs);
                }
                job = _jobs.Dequeue();
            }
            try { job(); }
            catch (Exception error) { Debug.WriteLine(error); }
        }
    }
}
