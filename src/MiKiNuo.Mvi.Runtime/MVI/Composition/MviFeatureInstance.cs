using MiKiNuo.Mvi.Runtime.MVI.Mediator;

namespace MiKiNuo.Mvi.Runtime.MVI.Composition;

/// <summary>组件实例的身份与生命周期。</summary>
public interface IMviComponent : IAsyncDisposable
{
    /// <summary>获取工作区内用于请求定位的实例标识。</summary>
    public Guid InstanceId => Id;
    /// <summary>获取在父组件内唯一的业务键。</summary>
    public string? ComponentKey { get; }
    /// <summary>获取当前实例所属工作区的中介者。</summary>
    public IMviMediator Mediator { get; }
    /// <summary>按父组件声明创建并接入一个新子实例。</summary>
    /// <typeparam name="TComponent">子组件声明类型。</typeparam>
    /// <param name="componentKey">父组件内可选的业务键。</param>
    /// <returns>关闭时自动移除的子实例。</returns>
    public ValueTask<IMviComponent> AddChildAsync<TComponent>(string? componentKey = null);
    /// <summary>获取实例标识。</summary>
    public Guid Id { get; }
    /// <summary>获取实例是否正在关闭或已关闭。</summary>
    public bool IsClosed { get; }
    /// <summary>获取按声明顺序排列的直接子组件。</summary>
    public IReadOnlyList<IMviComponent> Children { get; }
}

/// <summary>提供独立绑定模型的界面组件。</summary>
/// <typeparam name="TViewModel">绑定模型类型。</typeparam>
public interface IMviComponent<out TViewModel> : IMviComponent
{
    /// <summary>获取当前实例的绑定模型。</summary>
    public TViewModel ViewModel { get; }
}

/// <summary>拥有一个完整 Feature 的资源与生命周期。</summary>
public class MviFeatureInstance : IMviComponent
{
    /// <summary>保护实例树和请求准入，不在锁中执行业务回调。</summary>
    private static readonly object OwnershipGate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<object> _resources;
    private readonly List<Action> _stops;
    private Task? _disposeTask;
    private MviMediatorEndpoint? _endpoint;
    private MviFeatureInstance? _owner;
    private readonly Dictionary<Type, Func<ValueTask<MviFeatureInstance>>> _factories = [];
    private readonly HashSet<string> _pendingKeys = [];

    /// <inheritdoc/>
    public string? ComponentKey { get; private set; }

    /// <inheritdoc/>
    public IMviMediator Mediator => _endpoint ?? throw new InvalidOperationException("组件尚未接入工作区。");

    internal bool IsAvailable
    {
        get
        {
            lock (OwnershipGate)
                return !IsClosed && (_owner?.IsAvailable ?? _endpoint?.RequiresParent != true);
        }
    }

    /// <summary>由生成容器登记声明的直接子组件工厂。</summary>
    /// <typeparam name="TComponent">子组件声明类型。</typeparam>
    /// <param name="factory">同一工作区的实例工厂。</param>
    public void RegisterChild<TComponent>(Func<ValueTask<MviFeatureInstance>> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (OwnershipGate) _factories.Add(typeof(TComponent), factory);
    }

    /// <inheritdoc/>
    public async ValueTask<IMviComponent> AddChildAsync<TComponent>(string? componentKey = null)
    {
        Func<ValueTask<MviFeatureInstance>> factory;
        lock (OwnershipGate)
        {
            ObjectDisposedException.ThrowIf(IsClosed, this);
            if (!_factories.TryGetValue(typeof(TComponent), out factory!)) throw new InvalidOperationException("未声明此子组件。");
            if (componentKey is not null && (_resources.OfType<MviFeatureInstance>().Any(child => child.ComponentKey == componentKey && !child.IsClosed) || !_pendingKeys.Add(componentKey)))
                throw new InvalidOperationException($"子组件键重复：{componentKey}。");
            _endpoint!.BeginRequest();
        }
        try
        {
            var child = await factory().ConfigureAwait(false);
            child.ComponentKey = componentKey;
            if (!await Own(child).ConfigureAwait(false)) throw new ObjectDisposedException(nameof(MviFeatureInstance));
            return child;
        }
        finally
        {
            if (componentKey is not null) lock (OwnershipGate) _pendingKeys.Remove(componentKey);
            _endpoint.EndRequest();
        }
    }

    /// <summary>创建实例资源所有者。</summary>
    /// <param name="id">实例身份。</param>
    /// <param name="resources">按创建顺序排列的独占资源。</param>
    /// <param name="stopActions">释放资源前须执行的停止动作（如 Store 停止准入），按声明顺序调用。</param>
    public MviFeatureInstance(Guid id, IReadOnlyList<object> resources, IReadOnlyList<Action>? stopActions = null)
    {
        ArgumentNullException.ThrowIfNull(resources);
        if (id == Guid.Empty) throw new ArgumentException("实例标识不能为空。", nameof(id));
        if (resources.Any(resource => resource is null || resource is MviFeatureInstance))
            throw new ArgumentException("子实例必须通过 Own 接管，资源不能为 null。", nameof(resources));
        Id = id;
        Lifetime = _lifetime.Token;
        _resources = resources.Distinct(ReferenceEqualityComparer.Instance).ToList();
        _stops = stopActions?.ToList() ?? [];
    }

    /// <summary>获取实例身份。</summary>
    public Guid Id { get; }

    /// <summary>获取实例的取消信号。</summary>
    public CancellationToken Lifetime { get; }

    /// <summary>获取实例是否已开始关闭。</summary>
    public bool IsClosed { get { lock (OwnershipGate) return _disposeTask is not null; } }

    /// <inheritdoc/>
    public IReadOnlyList<IMviComponent> Children
    {
        get { lock (OwnershipGate) return _resources.OfType<MviFeatureInstance>().Where(child => !child.IsClosed).ToArray(); }
    }

    internal void AttachEndpoint(MviMediatorEndpoint endpoint)
    {
        lock (OwnershipGate)
        {
            ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
            if (_endpoint is not null) throw new InvalidOperationException("Feature 已接管一个端点。");
            _ = Lifetime.Register(endpoint.Dispose);
            _endpoint = endpoint;
        }
    }

    /// <summary>接管新资源或子实例；关闭后拒收并等待孤儿释放。</summary>
    /// <param name="resource">所有权转交给当前实例的资源。</param>
    /// <param name="stopAction">随所有权一并声明的停止动作（如 Store 停止准入）；无则为 null。</param>
    /// <returns>是否成功接管。</returns>
    public async ValueTask<bool> Own(object resource, Action? stopAction = null)
    {
        ArgumentNullException.ThrowIfNull(resource);
        lock (OwnershipGate)
        {
            if (_resources.Any(existing => ReferenceEquals(existing, resource)))
                throw new InvalidOperationException("资源已经由当前实例拥有。");
            if (resource is MviFeatureInstance child)
            {
                if (child._owner is not null || child.IsClosed)
                    throw new InvalidOperationException("子实例已经被拥有或正在关闭。");
                for (MviFeatureInstance? ancestor = this; ancestor is not null; ancestor = ancestor._owner)
                    if (ReferenceEquals(ancestor, child)) throw new InvalidOperationException("实例树不能形成环。");
            }
            if (!IsClosed)
            {
                if (resource is MviFeatureInstance owned) owned._owner = this;
                _resources.Add(resource);
                if (stopAction is not null) _stops.Add(stopAction);
                return true;
            }
        }

        await ReleaseResourceAsync(resource).ConfigureAwait(false);
        return false;
    }

    /// <summary>取消生命周期并逆序释放所有资源；重复调用等待同一次释放。</summary>
    /// <returns>释放完成的等待任务。</returns>
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        lock (OwnershipGate)
        {
            StartTreeDisposal();
            return new ValueTask(_disposeTask!);
        }
    }

    /// <summary>在结构锁内取得稳定的父先子后快照。</summary>
    /// <param name="node">当前实例。</param>
    /// <param name="tree">结果快照。</param>
    private static void CollectTree(MviFeatureInstance node, List<MviFeatureInstance> tree)
    {
        tree.Add(node);
        foreach (MviFeatureInstance child in node._resources.OfType<MviFeatureInstance>()) CollectTree(child, tree);
    }

    /// <summary>在结构锁内同时关闭整树准入，资源按子先父后等待释放。</summary>
    private void StartTreeDisposal()
    {
        List<MviFeatureInstance> tree = [];
        CollectTree(this, tree);
        for (int index = tree.Count - 1; index >= 0; index--)
        {
            MviFeatureInstance node = tree[index];
            node._disposeTask ??= Task.Run(node.ReleaseAsync);
        }
    }

    private async Task ReleaseAsync()
    {
        List<Exception> failures = [];
        foreach (Action stop in _stops)
        {
            try { stop(); }
            catch (Exception exception) { failures.Add(exception); }
        }
        try { await _lifetime.CancelAsync().ConfigureAwait(false); }
        catch (Exception exception) { failures.Add(exception); }
        if (_endpoint is not null) await _endpoint.WaitForRequestsAsync().ConfigureAwait(false);
        foreach (MviFeatureInstance child in _resources.OfType<MviFeatureInstance>().Reverse())
        {
            Task closing;
            lock (OwnershipGate) closing = child._disposeTask!;
            try { await closing.ConfigureAwait(false); }
            catch (Exception exception) { failures.Add(exception); }
        }
        for (int index = _resources.Count - 1; index >= 0; index--)
        {
            if (_resources[index] is MviFeatureInstance) continue;
            try { await ReleaseResourceAsync(_resources[index]).ConfigureAwait(false); }
            catch (Exception exception) { failures.Add(exception); }
        }

        _lifetime.Dispose();
        lock (OwnershipGate)
        {
            if (_owner is { IsClosed: false }) _owner._resources.Remove(this);
            _owner = null;
        }
        if (failures.Count != 0) throw new AggregateException("实例资源释放失败。", failures);
    }

    private static async ValueTask ReleaseResourceAsync(object resource)
    {
        if (resource is IAsyncDisposable asynchronous)
        {
            await asynchronous.DisposeAsync().ConfigureAwait(false);
        }
        else if (resource is IDisposable synchronous)
        {
            synchronous.Dispose();
        }
    }
}

/// <summary>提供强类型视图模型的 Feature 实例。</summary>
/// <typeparam name="TViewModel">视图模型类型。</typeparam>
public sealed class MviFeatureInstance<TViewModel> : MviFeatureInstance, IMviComponent<TViewModel>
{
    /// <summary>建立视图模型与按创建顺序排列的独占资源的所有权。</summary>
    /// <param name="id">实例身份。</param>
    /// <param name="vm">实例视图模型。</param>
    /// <param name="resources">按创建顺序排列的独占资源，包含需要释放的视图模型。</param>
    /// <param name="stopActions">释放资源前须执行的停止动作（如 Store 停止准入），按声明顺序调用。</param>
    public MviFeatureInstance(Guid id, TViewModel vm, IReadOnlyList<object> resources, IReadOnlyList<Action>? stopActions = null)
        : base(id, resources, stopActions)
    {
        ViewModel = vm;
    }

    /// <summary>获取实例视图模型。</summary>
    public TViewModel ViewModel { get; }
}
