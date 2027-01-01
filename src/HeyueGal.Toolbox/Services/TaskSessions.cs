using System.Collections.Concurrent;

namespace HeyueGal.Toolbox.Services;

internal sealed class TaskSessions
{
    internal sealed record Input(string Value,bool Remember,bool UseSaved);
    private sealed record Prompt(string Id, TaskCompletionSource<Input> Reply);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _slot = new(1, 1);
    private volatile Prompt _current;

    internal (string Id, CancellationToken Token) Start()
    {
        var source = new CancellationTokenSource();
        string id;
        do { id = Guid.NewGuid().ToString("N")[..8]; } while (!_active.TryAdd(id, source));
        return (id, source.Token);
    }

    internal void Finish(string id)
    {
        if (_active.TryRemove(id, out var source))
            lock (source) source.Dispose();
    }

    internal void Cancel(string id)
    {
        if (string.IsNullOrEmpty(id) || !_active.TryGetValue(id, out var source)) return;
        lock (source)
        {
            if (_active.TryGetValue(id, out var active) && active == source) source.Cancel();
        }
    }

    internal bool Busy => !_active.IsEmpty;

    internal void CancelAll()
    {
        foreach (var id in _active.Keys) Cancel(id);
    }

    internal async Task<string> AskAsync(CancellationToken token, Action<string> show) =>
        (await AskInputAsync(token,show))?.Value;

    internal async Task<Input> AskInputAsync(CancellationToken token, Action<string> show)
    {
        await _slot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            var prompt = new Prompt(Guid.NewGuid().ToString("N"), new(TaskCreationOptions.RunContinuationsAsynchronously));
            _current = prompt;
            show(prompt.Id);
            var value = await prompt.Reply.Task.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return value;
        }
        finally
        {
            _current = null;
            _slot.Release();
        }
    }

    internal bool Answer(string promptId, string value, bool remember=false, bool useSaved=false)
    {
        var prompt = _current;
        return prompt != null && (string.IsNullOrEmpty(promptId) || prompt.Id == promptId) && prompt.Reply.TrySetResult(new(value,remember,useSaved));
    }
}
