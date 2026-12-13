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
public sealed class MviCommandTests
{
    /// <summary>命令条件不满足时不调用派发委托。</summary>
    [Test] public async Task DisabledCommandDoesNotDispatchAsync()
    {
        using MviAsyncCommand command = new(static () => false, (_, _) => throw new InvalidOperationException());
        await Assert.That(await command.ExecuteAsync(null)).IsEqualTo(MviExecutionResult.CannotExecute);
    }

    /// <summary>错误仍排队到 UI，逐个隔离观察者且不保存参数。</summary>
    [Test] public async Task FailureObserversAreIsolatedOnUiAsync()
    {
        QueueUiDispatcher ui = new();
        InvalidOperationException expected = new("failure");
        using MviAsyncCommand command = new(static () => true, (_, _) => throw expected, ui);
        CommandExceptionEventArgs? reported = null;
        command.UnhandledException += (_, _) => throw new InvalidOperationException("observer");
        command.UnhandledException += (_, error) => reported = error;
        command.Execute("password");
        await Assert.That(reported).IsNull();
        ui.Drain();
        await Assert.That(reported!.Exception).IsSameReferenceAs(expected);
        await Assert.That(reported.Parameter).IsNull();
        Exception actual = await TestCheck.ThrowsAsync<InvalidOperationException>(() => command.ExecuteAsync("password").AsTask());
        await Assert.That(actual).IsSameReferenceAs(expected);
    }

    /// <summary>取消不会进入 UI 错误事件，显式调用仍抛取消。</summary>
    [Test] public async Task CancellationIsNotReportedAsync()
    {
        QueueUiDispatcher ui = new();
        OperationCanceledException expected = new();
        using MviAsyncCommand command = new(static () => true, (_, _) => ValueTask.FromException<MviExecutionResult>(expected), ui);
        int reports = 0;
        command.UnhandledException += (_, _) => reports++;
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

    /// <summary>平台入口的错误投递再次被拒时，原始异常和拒投原因进入 R3 诊断。</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task PlatformExecutionReportsOriginalAndUiFailureWhenErrorPostIsRejectedAsync(bool asynchronous)
    {
        NotificationUiDispatcher ui = new() { RejectAll = true };
        TaskCompletionSource<MviExecutionResult> business = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<AggregateException> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InvalidOperationException failure = new("business");
        Action<Exception> previous = ObservableSystem.GetUnhandledExceptionHandler();
        ObservableSystem.RegisterUnhandledExceptionHandler(exception =>
        {
            if (exception is AggregateException aggregate) reported.TrySetResult(aggregate);
            throw new InvalidOperationException("diagnostic observer");
        });
        try
        {
            using MviAsyncCommand command = new(static () => true,
                (_, _) => asynchronous ? new ValueTask<MviExecutionResult>(business.Task) : throw failure, ui);
            int events = 0;
            command.UnhandledException += (_, _) => events++;
            command.Execute("secret");
            if (asynchronous) business.SetException(failure);
            AggregateException aggregate = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(aggregate.InnerExceptions[0]).IsSameReferenceAs(failure);
            await Assert.That(aggregate.InnerExceptions[1].Message).IsEqualTo("post");
            await Assert.That(command.IsRunning).IsFalse();
            await Assert.That(events).IsEqualTo(0);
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
        InvalidOperationException expected = new("sync");
        using MviAsyncCommand command = new(static () => true, (_, _) => throw expected);
        CommandExceptionEventArgs? reported = null;
        command.UnhandledException += (_, error) => reported = error;
        command.Execute("secret");
        await Assert.That(reported!.Exception).IsSameReferenceAs(expected);
        await Assert.That(reported.Parameter).IsNull();
        await Assert.That(command.IsRunning).IsFalse();
    }
    /// <summary>异步失败通过同一个通道报告。</summary>
    [Test] public async Task AsynchronousFailureIsReportedAsync()
    {
        TaskCompletionSource release = TestCheck.Signal();
        TaskCompletionSource<CommandExceptionEventArgs> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InvalidOperationException expected = new("async");
        using MviAsyncCommand command = new(static () => true, async (_, _) => { await release.Task; throw expected; });
        command.UnhandledException += (_, _) => throw new InvalidOperationException("observer");
        command.UnhandledException += (_, error) => reported.TrySetResult(error);
        try
        {
            command.Execute("password"); release.TrySetResult();
            CommandExceptionEventArgs error = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(error.Exception).IsSameReferenceAs(expected);
            await Assert.That(error.Parameter).IsNull();
        }
        finally { release.TrySetResult(); }
    }
    /// <summary>按钮和原生事件重复触发同一个命令时只运行一次。</summary>
    [Test] public async Task RunningCommandRejectsDuplicateExecutionAsync()
    {
        TaskCompletionSource release = TestCheck.Signal(); int calls = 0;
        using MviAsyncCommand command = new(static () => true, async (_, _) => { calls++; await release.Task; return MviExecutionResult.Completed; });
        Task first = command.ExecuteAsync(null).AsTask();
        try
        {
            await command.ExecuteAsync(null); command.Execute(null);
            await Assert.That(calls).IsEqualTo(1);
            await Assert.That(command.CanExecute(null)).IsFalse();
        }
        finally { release.TrySetResult(); await first; }
        await Assert.That(command.CanExecute(null)).IsTrue();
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
