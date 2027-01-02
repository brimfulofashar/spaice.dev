using spaice.dev.App.Base;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Trouble;

namespace spaice.dev.Changes;

/// <summary>
/// Shows what an agent changes while it is still at work. Its folder is looked at in the background: a moment after each
/// of its steps, and now and then during a long one, since a command can change files too.
/// </summary>
[Part]
public sealed class LiveEdits(AppData data, TaskFolders folders, Hooks hooks)
{
    /// <summary>Follows the folders of these tasks, until it is disposed.</summary>
    public Watch Follow(params WorkTask[] tasks) => new(this, tasks);

    /// <summary>Looks at the folders once. Returns whether something in them is different.</summary>
    private async Task<bool> Look(WorkTask[] tasks)
    {
        var found = false;
        foreach (var t in tasks)
            if (folders.FolderOf(t) is { } folder && await Task.Run(() => Safely(folder.Glance, false)))
            {
                t.Edited = folder.IsDirty;
                foreach (var x in hooks.Of<IFollowsTasks>()) x.Edited(t.Project, live: true);
                found = true;
            }
        if (found) data.CommitSoon();
        return found;
    }

    /// <summary>One run of an agent being followed.</summary>
    public sealed class Watch : IAsyncDisposable
    {
        /// <summary>How long after a step its folder is looked at, and the longest time between two looks, in milliseconds.</summary>
        private const int Soon = 500, Latest = 30_000;

        private readonly Task _following;
        private TaskCompletionSource _woken = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _next = Environment.TickCount64 + Soon, _earliest;
        private int _apart = Soon;
        private bool _over;

        internal Watch(LiveEdits edits, WorkTask[] tasks) => _following = Follow(edits, tasks);

        /// <summary>The agent did something: the files are looked at a moment later, since it is told before it is done.</summary>
        public void Stir()
        {
            _apart = Soon;
            _next = Math.Min(_next, Math.Max(_earliest, Environment.TickCount64 + Soon));
            _woken.TrySetResult();
        }

        private async Task Follow(LiveEdits edits, WorkTask[] tasks)
        {
            while (!_over)
            {
                if (_next - Environment.TickCount64 is > 0 and var wait)
                {
                    await Task.WhenAny(Task.Delay((int)wait), _woken.Task);
                    if (_woken.Task.IsCompleted) _woken = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    continue;
                }
                var began = Environment.TickCount64;
                if (await edits.Look(tasks)) _apart = Soon;
                var now = Environment.TickCount64;
                // In a large project a look takes longer: they take a tenth of the time at most.
                _earliest = now + Math.Min((now - began) * 10, Latest);
                _apart = Math.Min(_apart * 2, Latest);
                _next = Math.Max(_earliest, now + _apart);
            }
        }

        /// <summary>Done when nothing looks at the folders any more.</summary>
        public async ValueTask DisposeAsync()
        {
            _over = true;
            _woken.TrySetResult();
            await _following;
        }
    }
}
