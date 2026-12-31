using MiKiNuo.Mvi.Abstractions.MVI.Intent;

namespace MiKiNuo.Mvi.Runtime.MVI.Store;

/// <summary>在 Store 的同一把锁内分配和归还名额。每个串行队列共用一个执行名额。</summary>
internal sealed class MviExecutionCapacity(object gate, int maxConcurrent, int notificationCapacity, int sequentialCapacity) : IDisposable
{
    private readonly SemaphoreSlim _slots = new(maxConcurrent, maxConcurrent);
    private readonly Dictionary<object, LinkedList<TaskCompletionSource>> _queues = new();
    private int _waiting;

    internal readonly record struct Reservation(Task? Slot, LinkedListNode<TaskCompletionSource>? Turn, bool WaitingNotification);

    internal Reservation Reserve(object key, MviConcurrency policy, bool notification, CancellationToken token)
    {
        var queue = policy == MviConcurrency.Sequential ? _queues.GetValueOrDefault(key) : null;
        if (queue is not null && queue.Count - 1 >= sequentialCapacity) throw new MviCapacityExceededException();

        bool waiting = queue is not null || !_slots.Wait(0, token);
        if (waiting && !notification && queue is null) throw new MviCapacityExceededException();
        Task? slot = null;
        if (waiting && notification)
        {
            if (_waiting >= notificationCapacity) throw new MviCapacityExceededException();
            _waiting++;
            // 已接纳的通知先取得名额再检查取消，确保退出时能成对归还。
            if (queue is null) slot = _slots.WaitAsync(CancellationToken.None);
        }

        LinkedListNode<TaskCompletionSource>? turn = null;
        if (policy == MviConcurrency.Sequential)
        {
            if (queue is null)
            {
                queue = new();
                _queues.Add(key, queue);
            }
            turn = queue.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            if (turn == queue.First) turn.Value.SetResult();
        }
        return new(slot, turn, waiting && notification);
    }

    internal async ValueTask WaitForTurnAsync(Reservation reservation, CancellationToken token)
    {
        try
        {
            if (reservation.Turn is { } turn) await turn.Value.Task.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            if (reservation.WaitingNotification)
            {
                lock (gate) _waiting--;
            }
        }
    }

    internal void Release(object key, Reservation reservation)
    {
        if (reservation.Turn is { } node)
        {
            var queue = _queues[key];
            bool running = node == queue.First;
            queue.Remove(node);
            if (queue.First is not null)
            {
                if (running) queue.First.Value.SetResult();
                return;
            }
            _queues.Remove(key);
        }
        _slots.Release();
    }

    public void Dispose() => _slots.Dispose();
}
