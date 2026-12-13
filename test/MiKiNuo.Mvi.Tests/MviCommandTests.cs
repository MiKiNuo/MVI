using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using System.Collections.Concurrent;
using MiKiNuo.Mvi.Abstractions.MVI.Binding;
using MiKiNuo.Mvi.Binding.Command;
using MiKiNuo.Mvi.Binding.Disposables;
using MiKiNuo.Mvi.Binding.EventBinding;
using MiKiNuo.Mvi.Binding.Threading;
using MiKiNuo.Mvi.Binding.ViewModel;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using R3;
using TUnit.Assertions;
using TUnit.Core;
namespace MiKiNuo.Mvi.Tests;
/// <summary>命令准入、错误观察和取消的实际行为。</summary>
[NotInParallel]
public sealed class MviCommandTests
{
    /// <summary>观察者触发另一故障时不重入，借用者释放不结束流。</summary>
    [Test] public async Task SharedReportsAreSerializedAsync()
    {
        using var stream = new MviErrorStream();
        await using (var store = TestCheck.Store(errorStream: stream)) { }
        using var first = new MviAsyncCommand(() => true, (_, _) => throw new FormatException("first"), errorStream: stream);
        using var second = new MviAsyncCommand(() => true, (_, _) => throw new FormatException("second"), errorStream: stream);
        List<string> order = [];
        using var subscription = stream.Errors.Subscribe(report =>
        {
            order.Add(report.Exception.Message);
            if (report.Exception.Message == "first") second.Execute(null);
            order.Add("exit");
        });
        first.Execute(null);
        await Assert.That(order.SequenceEqual(["first", "exit", "second", "exit"])).IsTrue();
    }

    /// <summary>仅无人等待的投递失败进入全局兜底。</summary>
    [Test] public async Task OnlyPostedFailureFallsBackAsync()
    {
        var failure = new FormatException();
        var reported = TestCheck.Signal();
        Action<Exception> previous = ObservableSystem.GetUnhandledExceptionHandler();
        ObservableSystem.RegisterUnhandledExceptionHandler(error => { if (ReferenceEquals(error, failure)) reported.TrySetResult(); });
        try
        {
            await using var store = TestCheck.Store(new((_, _) => throw failure));
            await TestCheck.ThrowsAsync<FormatException>(() => store.DispatchAsync(new CounterIntent.Run()).AsTask());
            await Assert.That(reported.Task.IsCompleted).IsFalse();
            await Assert.That(store.TryPost(new CounterIntent.Run())).IsTrue();
            await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { ObservableSystem.RegisterUnhandledExceptionHandler(previous); }
    }
    /// <summary>同一调用跨层只报告一次，独立调用可复用同一异常。</summary>
    [Test] public async Task SharedStreamReportsEachDispatchOnceAsync()
    {
        using var stream = new MviErrorStream();
        List<MviError> reports = [];
        var failure = new FormatException();
        await using var store = TestCheck.Store(new((_, _) => throw failure), errorStream: stream);
        using var command = new MviAsyncCommand(() => true, (_, token) => store.DispatchAsync(new CounterIntent.Run(), token), errorStream: stream);
        command.Execute(null);
        using var subscription = stream.Errors.Subscribe(reports.Add);
        command.Execute(null);
        await TestCheck.ThrowsAsync<FormatException>(() => command.ExecuteAsync(null).AsTask());
        await Assert.That(reports.Count).IsEqualTo(2);
        await Assert.That(reports.All(error => error.Source == "Handler" && error.IntentType == typeof(CounterIntent.Run))).IsTrue();
    }

    /// <summary>命令条件不满足时不调用派发委托。</summary>
    [Test] public async Task DisabledCommandDoesNotDispatchAsync()
    {
        using MviAsyncCommand command = new(static () => false, (_, _) => throw new InvalidOperationException());
        await Assert.That(await command.ExecuteAsync(null)).IsEqualTo(MviExecutionResult.CannotExecute);
    }

    /// <summary>错误不排队到 UI，逐个隔离观察者且不保存参数。</summary>
    [Test] public async Task FailureObserversAreIsolatedWithoutUiAsync()
    {
        QueueUiDispatcher ui = new();
        using var stream = new MviErrorStream();
        InvalidOperationException expected = new("failure");
        using MviAsyncCommand command = new(static () => true, (_, _) => throw expected, ui, stream);
        MviError? reported = null;
        using var broken = stream.Errors.Subscribe(_ => throw new InvalidOperationException("observer"));
        using var subscription = stream.Errors.Subscribe(error => reported = error);
        command.Execute("password");
        await Assert.That(reported).IsNotNull();
        ui.Drain();
        await Assert.That(reported!.Exception).IsSameReferenceAs(expected);
        Exception actual = await TestCheck.ThrowsAsync<InvalidOperationException>(() => command.ExecuteAsync("password").AsTask());
        await Assert.That(actual).IsSameReferenceAs(expected);
    }

    /// <summary>取消不会进入 UI 错误事件，显式调用仍抛取消。</summary>
    [Test] public async Task CancellationIsNotReportedAsync()
    {
        QueueUiDispatcher ui = new();
        using var stream = new MviErrorStream();
        OperationCanceledException expected = new();
        using MviAsyncCommand command = new(static () => true, (_, _) => ValueTask.FromException<MviExecutionResult>(expected), ui, stream);
        int reports = 0;
        using var subscription = stream.Errors.Subscribe(_ => reports++);
        command.Execute("password");
        OperationCanceledException actual = await TestCheck.ThrowsAsync<OperationCanceledException>(() => command.ExecuteAsync(null).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        ui.Drain();
        await Assert.That(actual).IsSameReferenceAs(expected);
        await Assert.That(reports).IsEqualTo(0);
    }

    /// <summary>并发请求合并为一个投递，回调开始后允许重入，释放后不通知。</summary>
    [Test] public async Task NotificationsCoalesceAndAllowReentryAsync()
    {
        NotificationUiDispatcher ui = new();
        using MviAsyncCommand command = new(static () => true, (_, _) => ValueTask.FromResult(MviExecutionResult.Completed), ui);
        int notifications = 0;
        command.CanExecuteChanged += (_, _) =>
        {
            if (++notifications == 1) command.NotifyCanExecuteChanged();
        };
        Parallel.For(0, 32, _ => command.NotifyCanExecuteChanged());
        await Assert.That(ui.Queue.Count).IsEqualTo(1);
        await Assert.That(notifications).IsEqualTo(0);
        ui.RunNext();
        await Assert.That(notifications).IsEqualTo(1);
        await Assert.That(ui.Queue.Count).IsEqualTo(1);
        ui.RunNext();
        await Assert.That(notifications).IsEqualTo(2);
        command.NotifyCanExecuteChanged();
        command.Dispose();
        ui.RunNext();
        command.NotifyCanExecuteChanged();
        await Assert.That(notifications).IsEqualTo(2);
        await Assert.That(ui.Queue.Count).IsEqualTo(0);
    }

    /// <summary>投递失败不会使 pending 永久卡住。</summary>
    [Test] public async Task NotificationPostFailureCanRecoverAsync()
    {
        NotificationUiDispatcher ui = new() { FailNext = true };
        using MviAsyncCommand command = new(static () => true, (_, _) => ValueTask.FromResult(MviExecutionResult.Completed), ui);
        int notifications = 0;
        command.CanExecuteChanged += (_, _) => notifications++;
        await TestCheck.ThrowsAsync<InvalidOperationException>(() => { command.NotifyCanExecuteChanged(); return Task.CompletedTask; });
        command.NotifyCanExecuteChanged();
        await Assert.That(ui.Queue.Count).IsEqualTo(1);
        ui.RunNext();
        await Assert.That(notifications).IsEqualTo(1);
    }

    /// <summary>命令开始和结束时拒投，仍保留业务成功、异常和取消语义。</summary>
    [Test]
    [Arguments("success")]
    [Arguments("failure")]
    [Arguments("cancel")]
    public async Task ExecutionPreservesBusinessOutcomeWhenNotificationsAreRejectedAsync(string outcome)
    {
        NotificationUiDispatcher ui = new() { FailNext = true };
        TaskCompletionSource<MviExecutionResult> business = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InvalidOperationException failure = new("business");
        using CancellationTokenSource cancellation = new();
        List<Exception> reported = [];
        Action<Exception> previous = ObservableSystem.GetUnhandledExceptionHandler();
        ObservableSystem.RegisterUnhandledExceptionHandler(exception => reported.Add(exception));
        try
        {
            int calls = 0;
            using MviAsyncCommand command = new(static () => true, (_, _) =>
            {
                calls++;
                return new ValueTask<MviExecutionResult>(business.Task);
            }, ui);
            Task execution = command.ExecuteAsync(null).AsTask();
            await Assert.That(calls).IsEqualTo(1);
            await Assert.That(command.IsRunning).IsTrue();
            ui.FailNext = true;

            switch (outcome)
            {
                case "failure":
                    business.SetException(failure);
                    Exception actual = await TestCheck.ThrowsAsync<InvalidOperationException>(() => execution);
                    await Assert.That(actual).IsSameReferenceAs(failure);
                    break;
                case "cancel":
                    cancellation.Cancel();
                    business.SetCanceled(cancellation.Token);
                    OperationCanceledException canceled = await TestCheck.ThrowsAsync<OperationCanceledException>(() => execution);
                    await Assert.That(canceled.CancellationToken).IsEqualTo(cancellation.Token);
                    break;
                default:
                    business.SetResult(MviExecutionResult.Completed);
                    await execution;
                    break;
            }

            await Assert.That(command.IsRunning).IsFalse();
            await Assert.That(command.CanExecute(null)).IsTrue();
            await Assert.That(reported.Select(exception => exception.Message).SequenceEqual(["post", "post"])).IsTrue();
        }
        finally { ObservableSystem.RegisterUnhandledExceptionHandler(previous); }
    }

    /// <summary>没有错误流时平台入口直接将业务异常交给 R3。</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task PlatformExecutionFallsBackToR3Async(bool asynchronous)
    {
        NotificationUiDispatcher ui = new() { RejectAll = true };
        TaskCompletionSource<MviExecutionResult> business = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Exception> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InvalidOperationException failure = new("business");
        Action<Exception> previous = ObservableSystem.GetUnhandledExceptionHandler();
        ObservableSystem.RegisterUnhandledExceptionHandler(exception =>
        {
            if (ReferenceEquals(exception, failure)) reported.TrySetResult(exception);
            throw new InvalidOperationException("diagnostic observer");
        });
        try
        {
            using MviAsyncCommand command = new(static () => true,
                (_, _) => asynchronous ? new ValueTask<MviExecutionResult>(business.Task) : throw failure, ui);
            command.Execute("secret");
            if (asynchronous) business.SetException(failure);
            Exception actual = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(actual).IsSameReferenceAs(failure);
            await Assert.That(command.IsRunning).IsFalse();
        }
        finally { ObservableSystem.RegisterUnhandledExceptionHandler(previous); }
    }

    private sealed class NotificationUiDispatcher : IMviUiDispatcher
    {
        internal readonly ConcurrentQueue<Action> Queue = new();
        internal bool RejectAll;
        internal bool FailNext;
        /// <summary>记录待执行回调，或模拟一次平台投递失败。</summary>
        public void Post(Action action)
        {
            if (RejectAll || FailNext) { FailNext = false; throw new InvalidOperationException("post"); }
            Queue.Enqueue(action);
        }
        internal void RunNext()
        {
            if (!Queue.TryDequeue(out Action? action)) throw new InvalidOperationException("No UI callback");
            action();
        }
    }

    /// <summary>void 入口观察同步构造异常且不保存敏感参数。</summary>
    [Test] public async Task SynchronousFailureIsReportedWithoutPayloadAsync()
    {
        using var stream = new MviErrorStream();
        InvalidOperationException expected = new("sync");
        using MviAsyncCommand command = new(static () => true, (_, _) => throw expected, errorStream: stream);
        MviError? reported = null;
        using var subscription = stream.Errors.Subscribe(error => reported = error);
        command.Execute("secret");
        await Assert.That(reported!.Exception).IsSameReferenceAs(expected);
        await Assert.That(command.IsRunning).IsFalse();
    }
    /// <summary>异步失败通过同一个通道报告。</summary>
    [Test] public async Task AsynchronousFailureIsReportedAsync()
    {
        TaskCompletionSource release = TestCheck.Signal();
        TaskCompletionSource<MviError> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stream = new MviErrorStream();
        InvalidOperationException expected = new("async");
        using MviAsyncCommand command = new(static () => true, async (_, _) => { await release.Task; throw expected; }, errorStream: stream);
        using var broken = stream.Errors.Subscribe(_ => throw new InvalidOperationException("observer"));
        using var subscription = stream.Errors.Subscribe(error => reported.TrySetResult(error));
        try
        {
            command.Execute("password"); release.TrySetResult();
            MviError error = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(error.Exception).IsSameReferenceAs(expected);
        }
        finally { release.TrySetResult(); }
    }
    /// <summary>默认并行命令只在首个开始和最后一个结束时通知进度。</summary>
    [Test] public async Task RunningCommandTracksParallelExecutionsAsync()
    {
        TaskCompletionSource first = TestCheck.Signal(), second = TestCheck.Signal();
        using MviAsyncCommand command = new(static () => true, async (gate, _) =>
        {
            await (Task)gate!;
            return MviExecutionResult.Completed;
        });
        List<bool> progress = [];
        command.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(command.IsRunning)) progress.Add(command.IsRunning);
        };
        var one = command.ExecuteAsync(first.Task);
        var two = command.ExecuteAsync(second.Task);
        first.SetResult();
        await one;
        await Assert.That(command.CanExecute(null)).IsTrue();
        await Assert.That(command.IsRunning).IsTrue();
        second.SetResult();
        await two;
        await Assert.That(progress.SequenceEqual([true, false])).IsTrue();
    }
    /// <summary>显式异步调用把异常交还给调用方。</summary>
    [Test] public async Task AwaitedExecutionPreservesExceptionAsync()
    {
        using MviAsyncCommand command = new(static () => true, (_, _) => throw new InvalidOperationException("await"));
        await TestCheck.ThrowsAsync<InvalidOperationException>(() => command.ExecuteAsync(null).AsTask());
    }
    /// <summary>释放后的命令不会执行新的任务。</summary>
    [Test] public async Task DisposedCommandCannotExecuteAsync()
    {
        int calls = 0;
        MviAsyncCommand command = new(static () => true, (_, _) => { calls++; return ValueTask.FromResult(MviExecutionResult.Completed); });
        command.Dispose(); command.Execute(null);
        await TestCheck.ThrowsAsync<ObjectDisposedException>(() => command.ExecuteAsync(null).AsTask());
        await Assert.That(calls).IsEqualTo(0);
    }
}
