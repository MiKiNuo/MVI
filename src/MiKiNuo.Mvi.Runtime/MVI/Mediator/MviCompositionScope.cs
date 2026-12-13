namespace MiKiNuo.Mvi.Runtime.MVI.Mediator;

using System.Diagnostics.CodeAnalysis;
using MiKiNuo.Mvi.Abstractions.MVI.Mediator;
using MiKiNuo.Mvi.Runtime.MVI.Composition;

/// <summary>管理组合范围内显式接线的实例通信。</summary>
public sealed class MviCompositionScope : IDisposable
{
    /// <summary>保护接线与生命周期的同步锁。</summary>
    private readonly object _gate = new();
    /// <summary>串行保护短小的同步接纳与注销，不在此执行异步业务链。</summary>
    private readonly object _deliveryGate = new();
    /// <summary>实例生命周期。</summary>
    private readonly Dictionary<Guid, MviMediatorEndpoint> _members = new();
    /// <summary>只注册一次后只读的契约路由。</summary>
    private readonly Dictionary<(Guid Target, Type Request), Route> _routes = new();
    /// <summary>来源请求的目标绑定。</summary>
    private readonly Dictionary<(Guid Source, Type Request), Guid> _bindings = new();
    /// <summary>已使用的实例标识，关闭后禁止复用。</summary>
    private readonly HashSet<Guid> _used = new();
    /// <summary>按注册顺序维护的显式订阅。</summary>
    private readonly List<Subscription> _subscriptions = [];
    /// <summary>范围是否关闭。</summary>
    private bool _disposed;

    /// <summary>创建独占的实例端点。</summary>
    /// <param name="instanceId">不复用的实例标识。</param>
    /// <returns>实例端点。</returns>
    /// <param name="requiresParent">子组件在归属生效前不参与路由。</param>
    public MviMediatorEndpoint CreateEndpoint(Guid instanceId, bool requiresParent = false)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_used.Add(instanceId)) throw new InvalidOperationException("实例标识不能重复使用。");
            MviMediatorEndpoint endpoint = new(this, instanceId) { RequiresParent = requiresParent };
            _members.Add(instanceId, endpoint);
            return endpoint;
        }
    }

    /// <summary>注册目标实例的请求处理器。</summary>
    /// <typeparam name="TRequest">请求类型。</typeparam>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="target">目标实例。</param>
    /// <param name="handler">业务响应处理器。</param>
    public void Register<TRequest, TResponse>(Guid target, Func<TRequest, CancellationToken, ValueTask<TResponse>> handler)
        where TRequest : notnull, IMviRequest<TResponse>
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate)
        {
            GetMember(target);
            if (!_routes.TryAdd((target, typeof(TRequest)), CreateRoute(handler)))
                throw new InvalidOperationException("目标请求处理器重复注册。");
        }
    }

    /// <summary>绑定来源请求到明确目标。</summary>
    /// <typeparam name="TRequest">请求类型。</typeparam>
    /// <param name="source">来源实例。</param>
    /// <param name="target">目标实例。</param>
    public void Bind<TRequest>(Guid source, Guid target)
    {
        lock (_gate)
        {
            GetMember(source);
            GetMember(target);
            var key = (source, typeof(TRequest));
            if (_bindings.TryGetValue(key, out Guid previous) && !_members.ContainsKey(previous)) _bindings[key] = target;
            else _bindings.Add(key, target);
        }
    }

    /// <summary>订阅通知；回调只能同步接纳本地意图，拒绝接纳时须抛出异常。</summary>
    /// <typeparam name="TNotification">通知类型。</typeparam>
    /// <param name="target">目标实例。</param>
    /// <param name="accept">同步接纳回调，不得等待业务副作用。</param>
    /// <returns>用于退订的句柄。</returns>
    public IDisposable Subscribe<TNotification>(Guid target, Action<TNotification> accept)
        where TNotification : IMviNotification
    {
        ArgumentNullException.ThrowIfNull(accept);
        lock (_gate)
        {
            GetMember(target);
            Subscription subscription = new(this, target, typeof(TNotification), notification => accept((TNotification)notification));
            _subscriptions.Add(subscription);
            return subscription;
        }
    }

    /// <summary>向快照订阅逐项投递，回调在接线锁外执行。</summary>
    /// <typeparam name="TNotification">通知类型。</typeparam>
    /// <param name="source">来源实例。</param>
    /// <param name="notification">通知契约。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>接纳报告。</returns>
    internal ValueTask<MviNotificationReport> PublishAsync<TNotification>(Guid source, TNotification notification, CancellationToken cancellationToken)
        where TNotification : IMviNotification
    {
        ArgumentNullException.ThrowIfNull(notification);
        Subscription[] snapshot;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(!GetMember(source).IsAvailable, this);
            snapshot = _subscriptions.Where(subscription => subscription.NotificationType == typeof(TNotification) && subscription.Target != source && _members[subscription.Target].IsAvailable).ToArray();
        }
        List<MviNotificationDelivery> deliveries = new(snapshot.Length);
        foreach (Subscription subscription in snapshot)
        {
            lock (_deliveryGate)
            {
            Action<IMviNotification>? accept;
            lock (_gate)
            {
                if (cancellationToken.IsCancellationRequested || !_members.TryGetValue(source, out var sender) || !sender.IsAvailable)
                {
                    deliveries.Add(new(subscription.Target, MviNotificationDeliveryStatus.NotAttempted));
                    continue;
                }
                if (!_members.TryGetValue(subscription.Target, out var receiver) || !receiver.IsAvailable)
                {
                    deliveries.Add(new(subscription.Target, MviNotificationDeliveryStatus.Closed));
                    continue;
                }
                accept = subscription.Accept;
                if (accept is null)
                {
                    deliveries.Add(new(subscription.Target, MviNotificationDeliveryStatus.NotAttempted));
                    continue;
                }
            }
            try
            {
                accept(notification);
                deliveries.Add(new(subscription.Target, MviNotificationDeliveryStatus.Accepted));
            }
            catch (Exception exception)
            {
                deliveries.Add(new(subscription.Target, MviNotificationDeliveryStatus.Failed, exception));
            }
            }
        }
        return ValueTask.FromResult(new MviNotificationReport(deliveries.AsReadOnly()));
    }

    /// <summary>撤销订阅并释放回调引用。</summary>
    /// <param name="subscription">订阅句柄。</param>
    private void Unsubscribe(Subscription subscription)
    {
        lock (_deliveryGate)
        lock (_gate)
        {
            _subscriptions.Remove(subscription);
            subscription.Accept = null;
        }
    }

    /// <summary>取得仍存活的实例处理器。</summary>
    /// <param name="id">实例标识。</param>
    /// <returns>实例生命周期。</returns>
    private MviMediatorEndpoint GetMember(Guid id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_members.TryGetValue(id, out MviMediatorEndpoint? member)) throw new ObjectDisposedException("实例端点", "实例不存在或已关闭。");
        return member;
    }

    internal void AttachOwner(MviFeatureInstance instance)
    {
        lock (_gate)
        {
            MviMediatorEndpoint endpoint = GetMember(instance.Id);
            if (endpoint.Owner is not null) throw new InvalidOperationException("端点已由 Feature 接管。");
            instance.AttachEndpoint(endpoint);
            endpoint.Owner = instance;
        }
    }

    /// <summary>发送已绑定的请求。</summary>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="source">来源实例。</param>
    /// <param name="request">请求契约。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>业务响应。</returns>
    /// <param name="explicitTarget">指定实例时跳过自动匹配。</param>
    /// <param name="componentKey">按业务键限定候选范围。</param>
    [SuppressMessage("Reliability", "CA2000", Justification = "链接 CTS 的所有权转移给处理器完成 continuation，处理器完成后必定释放。")]
    internal async ValueTask<TResponse> SendAsync<TResponse>(Guid source, IMviRequest<TResponse> request, CancellationToken cancellationToken, Guid? explicitTarget = null, string? componentKey = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        Route route;
        MviMediatorEndpoint destination;
        CancellationTokenSource lifetime;
        lock (_gate)
        {
            MviMediatorEndpoint origin = GetMember(source);
            ObjectDisposedException.ThrowIf(!origin.IsAvailable, origin);
            Guid target;
            if (explicitTarget.HasValue) target = explicitTarget.Value;
            else if (componentKey is not null || !_bindings.TryGetValue((source, request.GetType()), out target))
            {
                Guid? candidate = null;
                foreach (var key in _routes.Keys)
                {
                    if (key.Request != request.GetType() || key.Target == source || !_members[key.Target].IsAvailable) continue;
                    if (componentKey is not null && _members[key.Target].Owner?.ComponentKey != componentKey) continue;
                    if (candidate.HasValue) throw new InvalidOperationException($"请求 {key.Request} 有多个接收方，请指定目标实例。");
                    candidate = key.Target;
                }
                target = candidate ?? throw new MviMediatorRouteNotFoundException(request.GetType(), typeof(TResponse));
            }
            if (!_routes.TryGetValue((target, request.GetType()), out Route? found)) throw new MviMediatorRouteNotFoundException(request.GetType(), typeof(TResponse));
            destination = GetMember(target);
            if (!destination.IsAvailable) throw new MviMediatorRouteNotFoundException(request.GetType(), typeof(TResponse));
            route = found;
            destination.BeginRequest();
            try { lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, origin.Lifetime.Token, destination.Lifetime.Token); }
            catch { destination.EndRequest(); throw; }
        }
        Task<TResponse> handlerTask;
        CancellationToken handlerToken;
        try
        {
            handlerToken = lifetime.Token;
            handlerToken.ThrowIfCancellationRequested();
            handlerTask = InvokeAsync(route, request, handlerToken).AsTask();
        }
        catch
        {
            lifetime.Dispose();
            destination.EndRequest();
            throw;
        }
        // CTS 寿命与调用方等待解耦：处理器完成后才释放，迟到异常在此观察。
        _ = handlerTask.ContinueWith(
            task =>
            {
                _ = task.Exception;
                lifetime.Dispose();
                destination.EndRequest();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return await handlerTask.WaitAsync(handlerToken).ConfigureAwait(false);
    }

    /// <summary>移除实例和相关接线。</summary>
    /// <param name="id">实例标识。</param>
    [SuppressMessage("Reliability", "CA2000", Justification = "本方法实现端点 Dispose；移除后在 finally 释放端点的 CTS。")]
    internal void Remove(Guid id)
    {
        CancellationTokenSource? lifetime = null;
        try
        {
            lock (_deliveryGate)
            lock (_gate)
            {
                if (!_members.Remove(id, out MviMediatorEndpoint? endpoint)) return;
                endpoint.Owner = null;
                lifetime = endpoint.Lifetime;
                foreach (var key in _bindings.Keys.Where(key => key.Source == id).ToArray()) _bindings.Remove(key);
                foreach ((Guid Target, Type Request) key in _routes.Keys.Where(key => key.Target == id).ToArray()) _routes.Remove(key);
                foreach (Subscription subscription in _subscriptions.Where(subscription => subscription.Target == id).ToArray())
                    Unsubscribe(subscription);
            }
            lifetime.Cancel();
        }
        finally { lifetime?.Dispose(); }
    }

    /// <summary>释放范围内全部端点与接线。</summary>
    public void Dispose()
    {
        CancellationTokenSource[] lifetimes;
        lock (_deliveryGate)
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            lifetimes = _members.Values.Select(endpoint => endpoint.Lifetime).ToArray();
            foreach (MviMediatorEndpoint endpoint in _members.Values) endpoint.Owner = null;
            _members.Clear();
            _bindings.Clear();
            _routes.Clear();
            foreach (Subscription subscription in _subscriptions) subscription.Accept = null;
            _subscriptions.Clear();
        }
        CloseMembers(lifetimes);
    }

    /// <summary>取消并释放全部生命周期，回调失败不阻止其他实例关闭。</summary>
    /// <param name="lifetimes">待关闭的生命周期。</param>
    private static void CloseMembers(CancellationTokenSource[] lifetimes)
    {
        List<Exception> errors = [];
        foreach (CancellationTokenSource lifetime in lifetimes)
        {
            try { lifetime.Cancel(); }
            catch (AggregateException exception) { errors.Add(exception); }
            finally { lifetime.Dispose(); }
        }
        if (errors.Count != 0) throw new AggregateException("实例取消回调失败。", errors);
    }

    /// <summary>将类型化处理器包装为擦除类型的路由。</summary>
    /// <typeparam name="TRequest">请求类型。</typeparam>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="handler">处理委托。</param>
    /// <returns>类型擦除的路由。</returns>
    private static Route CreateRoute<TRequest, TResponse>(
        Func<TRequest, CancellationToken, ValueTask<TResponse>> handler)
        where TRequest : notnull, IMviRequest<TResponse>
    {
        return new Route(
            typeof(TResponse),
            async (request, cancellationToken) =>
                await handler((TRequest)request, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>调用路由并核验响应类型。</summary>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="route">已注册路由。</param>
    /// <param name="request">请求对象。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>响应对象。</returns>
    private static async ValueTask<TResponse> InvokeAsync<TResponse>(
        Route route,
        IMviRequest<TResponse> request,
        CancellationToken cancellationToken)
    {
        if (route.ResponseType != typeof(TResponse))
        {
            throw new InvalidOperationException(
                $"中介者路由响应类型不匹配：请求 {request.GetType().FullName} 注册为 {route.ResponseType.FullName}，调用期望 {typeof(TResponse).FullName}。");
        }

        object? response = await route.Handler(request, cancellationToken).ConfigureAwait(false);
        if (response is TResponse typedResponse)
        {
            return typedResponse;
        }

        if (response is null && default(TResponse) is null)
        {
            return default!;
        }

        throw new InvalidOperationException(
            $"中介者处理器返回类型不匹配：请求 {request.GetType().FullName} 期望 {typeof(TResponse).FullName}。");
    }

    /// <summary>类型擦除的请求路由。</summary>
    /// <param name="ResponseType">响应类型。</param>
    /// <param name="Handler">类型擦除的处理委托。</param>
    private sealed record Route(
        Type ResponseType,
        Func<object, CancellationToken, ValueTask<object?>> Handler);

    /// <summary>范围拥有的订阅句柄。</summary>
    private sealed class Subscription : IDisposable
    {
        /// <summary>所属范围。</summary>
        private readonly MviCompositionScope _scope;
        /// <summary>初始化订阅。</summary>
        /// <param name="scope">所属范围。</param>
        /// <param name="target">目标实例。</param>
        /// <param name="notificationType">通知类型。</param>
        /// <param name="accept">接纳回调。</param>
        public Subscription(MviCompositionScope scope, Guid target, Type notificationType, Action<IMviNotification> accept)
        {
            _scope = scope;
            Target = target;
            NotificationType = notificationType;
            Accept = accept;
        }
        /// <summary>获取目标实例。</summary>
        public Guid Target { get; }
        /// <summary>获取通知类型。</summary>
        public Type NotificationType { get; }
        /// <summary>获取或设置仍有效的接纳回调。</summary>
        public Action<IMviNotification>? Accept { get; set; }
        /// <summary>幂等退订。</summary>
        public void Dispose() => _scope.Unsubscribe(this);
    }
}
