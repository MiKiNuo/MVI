namespace MiKiNuo.Mvi.Tests;

using MiKiNuo.Mvi.Runtime.MVI.Mediator;
using MiKiNuo.Mvi.Abstractions.MVI.Mediator;
using MiKiNuo.Mvi.Runtime.MVI.Composition;

/// <summary>验证组合范围内的请求与通知。</summary>
public sealed class MviCompositionMediatorTests
{
    /// <summary>指定实例不回退到其他明细，跨处方必须显式选择工作区。</summary>
    [Test]
    public async Task ExplicitTargetNeverFallsBackAsync()
    {
        using MviCompositionScope first = new();
        using MviCompositionScope second = new();
        using var search = first.CreateEndpoint(Guid.NewGuid());
        using var western = first.CreateEndpoint(Guid.NewGuid());
        using var herbal = first.CreateEndpoint(Guid.NewGuid());
        using var foreign = second.CreateEndpoint(Guid.NewGuid());
        first.Register<Query, string>(western.InstanceId, (_, _) => ValueTask.FromResult("西药"));
        first.Register<Query, string>(herbal.InstanceId, (_, _) => ValueTask.FromResult("中药"));
        second.Register<Query, string>(foreign.InstanceId, (_, _) => ValueTask.FromResult("另一张处方"));
        IMviMediator mediator = search;
        await Assert.That(await mediator.SendToAsync(herbal.InstanceId, new Query())).IsEqualTo("中药");
        await TestCheck.ThrowsAsync<MviMediatorRouteNotFoundException>(() => mediator.SendToAsync(foreign.InstanceId, new Query()).AsTask());
        await Assert.That(await mediator.SendAcrossAsync(foreign, new Query())).IsEqualTo("另一张处方");
        herbal.Dispose();
        await TestCheck.ThrowsAsync<MviMediatorRouteNotFoundException>(() => mediator.SendToAsync(herbal.InstanceId, new Query()).AsTask());
    }

    /// <summary>仅有一个明细时才允许自动路由。</summary>
    [Test]
    public async Task OnlyUniqueLocalDetailReceivesAutomaticRequestsAsync()
    {
        using MviCompositionScope scope = new();
        using var search = scope.CreateEndpoint(Guid.NewGuid());
        using var western = scope.CreateEndpoint(Guid.NewGuid());
        using var herbal = scope.CreateEndpoint(Guid.NewGuid());
        await TestCheck.ThrowsAsync<MviMediatorRouteNotFoundException>(() => search.SendAsync(new Query()).AsTask());
        scope.Register<Query, string>(western.InstanceId, (_, _) => ValueTask.FromResult("西药"));
        await Assert.That(await search.SendAsync(new Query())).IsEqualTo("西药");
        scope.Register<Query, string>(herbal.InstanceId, (_, _) => ValueTask.FromResult("中药"));
        await TestCheck.ThrowsAsync<InvalidOperationException>(() => search.SendAsync(new Query()).AsTask());
    }

    /// <summary>端点注销必须等待已准入的同步接纳回调退出。</summary>
    [Test]
    public async Task EndpointCloseWaitsForAdmittedNotificationAsync()
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint origin = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint target = scope.CreateEndpoint(Guid.NewGuid());
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim release = new();
        using ManualResetEventSlim closed = new();
        using IDisposable subscription = scope.Subscribe<Changed>(target.InstanceId, _ => { entered.Set(); release.Wait(TimeSpan.FromSeconds(5)); });
        Task publishing = Task.Run(async () => await origin.PublishAsync(new Changed()));
        await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(5)));
        Task closing = Task.Run(() => { target.Dispose(); closed.Set(); });
        bool premature = await Task.Run(() => closed.Wait(TimeSpan.FromMilliseconds(100)));
        release.Set();
        await Task.WhenAll(publishing, closing);
        await Assert.That(premature).IsFalse();
    }

    /// <summary>投递期间取消后其余订阅明确标记为未尝试。</summary>
    [Test]
    public async Task CancellationStopsRemainingNotificationsAsync()
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint origin = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint first = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint second = scope.CreateEndpoint(Guid.NewGuid());
        using CancellationTokenSource cancellation = new();
        int received = 0;
        using IDisposable a = scope.Subscribe<Changed>(first.InstanceId, _ => cancellation.Cancel());
        using IDisposable b = scope.Subscribe<Changed>(second.InstanceId, _ => received++);
        MviNotificationReport report = await origin.PublishAsync(new Changed(), cancellation.Token);
        await Assert.That(received).IsEqualTo(0);
        await Assert.That(report.Deliveries[1].Status).IsEqualTo(MviNotificationDeliveryStatus.NotAttempted);
    }

    /// <summary>表示已发生的变化。</summary>
    private sealed record Changed : IMviNotification;

    /// <summary>工厂创建的目标必须等待请求清理完毕，发送方仍可提前结束等待。</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task GeneratedFeatureDrainsIncomingRequestsBeforeReleasingDependenciesAsync(bool sendBeforeAttach)
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint sender = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint target = scope.CreateEndpoint(Guid.NewGuid());
        using var dependency = new RequestResource();
        var cleaning = TestCheck.Signal();
        var release = TestCheck.Signal();
        bool disposedDuringCleanup = true;
        scope.Register<Query, string>(target.InstanceId, async (_, token) =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            finally
            {
                cleaning.TrySetResult();
                await release.Task;
                disposedDuringCleanup = dependency.Disposed;
            }
            return string.Empty;
        });
        scope.Bind<Query>(sender.InstanceId, target.InstanceId);
        Task<string>? waiting = sendBeforeAttach ? sender.SendAsync(new Query()).AsTask() : null;
        await using MviFeatureInstance feature = new(target.InstanceId, [target]);
        target.AttachTo(feature);
        await feature.Own(dependency);
        waiting ??= sender.SendAsync(new Query()).AsTask();
        Task closing = feature.DisposeAsync().AsTask();
        try
        {
            await cleaning.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await TestCheck.ThrowsAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
            await TestCheck.ThrowsAsync<MviMediatorRouteNotFoundException>(() => sender.SendAsync(new Query()).AsTask());
            await Assert.That(closing.IsCompleted).IsFalse();
            await Assert.That(dependency.Disposed).IsFalse();
        }
        finally { release.TrySetResult(); }
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(disposedDuringCleanup).IsFalse();
        await Assert.That(dependency.Disposed).IsTrue();
    }

    private sealed class RequestResource : IDisposable
    {
        internal bool Disposed { get; private set; }
        /// <summary>记录目标依赖已经释放。</summary>
        public void Dispose() => Disposed = true;
    }
    /// <summary>同类型请求按来源绑定到明确实例。</summary>
    [Test]
    public async Task RequestsFollowInstanceBindingsAsync()
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint source = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint first = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint second = scope.CreateEndpoint(Guid.NewGuid());
        scope.Register<Query, string>(first.InstanceId, (_, _) => ValueTask.FromResult("一"));
        scope.Register<Query, string>(second.InstanceId, (_, _) => ValueTask.FromResult("二"));
        scope.Bind<Query>(source.InstanceId, second.InstanceId);
        await Assert.That(await source.SendAsync(new Query())).IsEqualTo("二");
        second.Dispose();
        await TestCheck.ThrowsAsync<MviMediatorRouteNotFoundException>(() => source.SendAsync(new Query()).AsTask());
        scope.Bind<Query>(source.InstanceId, first.InstanceId);
        await Assert.That(await source.SendAsync(new Query())).IsEqualTo("一");
    }

    /// <summary>关闭目标会结束忽略取消的处理器等待。</summary>
    [Test]
    public async Task ClosingTargetCancelsPendingRequestAsync()
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint source = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint target = scope.CreateEndpoint(Guid.NewGuid());
        TaskCompletionSource<string> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        scope.Register<Query, string>(target.InstanceId, (_, _) => new ValueTask<string>(response.Task));
        scope.Bind<Query>(source.InstanceId, target.InstanceId);
        Task<string> pending = source.SendAsync(new Query()).AsTask();
        target.Dispose();
        try
        {
            await Assert.That(async () => await pending.WaitAsync(TimeSpan.FromSeconds(2))).Throws<OperationCanceledException>();
        }
        finally
        {
            response.TrySetResult("迟到结果");
        }
    }

    /// <summary>调用方放弃等待后处理器 token 仍可用，处理器完成后 CTS 才释放。</summary>
    [Test]
    public async Task AbandonedWaitKeepsHandlerTokenAliveUntilCompletionAsync()
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint source = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint target = scope.CreateEndpoint(Guid.NewGuid());
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource<string> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observed = default;
        scope.Register<Query, string>(target.InstanceId, async (_, token) =>
        {
            observed = token;
            entered.TrySetResult(true);
            return await gate.Task.ConfigureAwait(false);
        });
        scope.Bind<Query>(source.InstanceId, target.InstanceId);
        Task<string> pending = source.SendAsync(new Query(), cancellation.Token).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();
        await Assert.That(async () => await pending.WaitAsync(TimeSpan.FromSeconds(2))).Throws<OperationCanceledException>();
        _ = observed.WaitHandle;
        gate.TrySetResult("迟到结果");
        bool disposed = false;
        for (int attempt = 0; attempt < 100 && !disposed; attempt++)
        {
            try
            {
                _ = observed.WaitHandle;
                await Task.Delay(10);
            }
            catch (ObjectDisposedException)
            {
                disposed = true;
            }
        }
        await Assert.That(disposed).IsTrue();
    }

    /// <summary>处理器迟到异常必须被观察，不得成为未观察任务异常。</summary>
    [Test]
    public async Task LateHandlerExceptionIsObservedAsync()
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint source = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint target = scope.CreateEndpoint(Guid.NewGuid());
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource<string> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        scope.Register<Query, string>(target.InstanceId, async (_, _) =>
        {
            entered.TrySetResult(true);
            await gate.Task.ConfigureAwait(false);
            throw new InvalidOperationException("迟到异常");
        });
        scope.Bind<Query>(source.InstanceId, target.InstanceId);
        Task<string> pending = source.SendAsync(new Query(), cancellation.Token).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();
        await Assert.That(async () => await pending.WaitAsync(TimeSpan.FromSeconds(2))).Throws<OperationCanceledException>();
        bool unobserved = false;
        EventHandler<UnobservedTaskExceptionEventArgs> observer = (_, e) => { unobserved = true; e.SetObserved(); };
        TaskScheduler.UnobservedTaskException += observer;
        try
        {
            gate.TrySetResult("触发迟到异常");
            await Task.Delay(100);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Assert.That(unobserved).IsFalse();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= observer;
        }
    }

    /// <summary>通知只投递本范围非自身订阅者并隔离接纳失败。</summary>
    [Test]
    public async Task NotificationsAreScopedAndIsolateFailuresAsync()
    {
        using MviCompositionScope scope = new();
        using MviCompositionScope other = new();
        using MviMediatorEndpoint source = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint failing = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint target = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint outsider = other.CreateEndpoint(Guid.NewGuid());
        int accepted = 0;
        using IDisposable self = scope.Subscribe<Notice>(source.InstanceId, _ => throw new Exception("自身不得接收"));
        using IDisposable foreign = other.Subscribe<Notice>(outsider.InstanceId, _ => throw new Exception("范围不得泄漏"));
        using IDisposable bad = scope.Subscribe<Notice>(failing.InstanceId, _ => throw new InvalidOperationException("容量不足"));
        using IDisposable good = scope.Subscribe<Notice>(target.InstanceId, _ => accepted++);
        MviNotificationReport report = await source.PublishAsync(new Notice());
        await Assert.That(accepted).IsEqualTo(1);
        await Assert.That(report.Deliveries.Count).IsEqualTo(2);
        await Assert.That(report.Deliveries[0].Status).IsEqualTo(MviNotificationDeliveryStatus.Failed);
        await Assert.That(report.Deliveries[0].Exception).IsTypeOf<InvalidOperationException>();
        await Assert.That(report.Deliveries[1].TargetInstanceId).IsEqualTo(target.InstanceId);
        await Assert.That(report.Deliveries[1].Status).IsEqualTo(MviNotificationDeliveryStatus.Accepted);
    }

    /// <summary>通知契约。</summary>
    private sealed record Notice : IMviNotification;

    /// <summary>查询契约。</summary>
    private sealed record Query : IMviRequest<string>;
}
