using System;
using System.Runtime.CompilerServices;

namespace Multiplayer.Common;

// Server-loop only. A shared Task can dispatch additional awaiters to the thread pool.
public class InlineCompletion<T> : INotifyCompletion
{
    private Action? continuations;
    private T result = default!;

    public bool IsCompleted { get; private set; }
    public InlineCompletion<T> GetAwaiter() => this;
    public T GetResult() => IsCompleted ? result : throw new InvalidOperationException("Still waiting for a result");

    public void OnCompleted(Action continuation)
    {
        if (IsCompleted) continuation();
        else continuations += continuation;
    }

    public void SetResult(T value)
    {
        if (IsCompleted) throw new InvalidOperationException("Result already set");
        result = value;
        IsCompleted = true;
        var pending = continuations;
        continuations = null;
        pending?.Invoke();
    }
}
