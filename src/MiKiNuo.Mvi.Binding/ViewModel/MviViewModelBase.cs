using System.ComponentModel;
using System.Runtime.CompilerServices;
using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.State;
using MiKiNuo.Mvi.Binding.Command;
using MiKiNuo.Mvi.Binding.Disposables;
using MiKiNuo.Mvi.Binding.EventBinding;
using MiKiNuo.Mvi.Binding.Threading;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using R3;
namespace MiKiNuo.Mvi.Binding.ViewModel;
/// <summary>
/// UI 绑定模型：只保存本地输入与只读状态投影；业务必须通过 Intent 进入 Store。
/// 不从基类构造函数调用虚方法，投影的全部写入和通知在 UI 调度器上执行。
/// </summary>
/// <typeparam name="TState">业务状态。</typeparam>
/// <typeparam name="TIntent">用户意图。</typeparam>
public abstract class MviViewModelBase<TState, TIntent> : MviComponent, INotifyPropertyChanged
    where TState : IMviState where TIntent : IMviIntent
{
    private readonly MviDisposableBag _resources = new();
    private readonly List<MviCommandBase> _commands = [];
    private readonly List<string?> _notifications = [];
    private Dictionary<string, PendingEdit>? _pendingEdits;
    private class PendingEdit(Action<TState> restore)
    {
        internal Action<TState> Restore { get; } = restore;
    }
    private sealed class PendingEdit<TValue>(TValue value, Action<TState> restore) : PendingEdit(restore)
    {
        internal TValue Value { get; } = value;
    }
    private int _disposed;
    private bool _initialized;
    private bool _bindingsReady;
    private bool _applying;
    private TState _state;
    /// <summary>只初始化依赖；生成的派生构造函数在自身初始化后调用 InitializeBindings。</summary>
    /// <param name="store">借用的 Store，不由 ViewModel 释放。</param>
    /// <param name="uiDispatcher">平台 UI 调度器；为 <c>null</c> 时回退到调用线程同步执行的内联调度器，真实 UI 应用必须显式注入平台调度器。</param>
    protected MviViewModelBase(IMviStore<TState, TIntent> store, IMviUiDispatcher? uiDispatcher = null)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
        if (store is MviStore<TState, TIntent> concrete) Target = concrete.Target;
        _state = store.CurrentState;
        UiDispatcher = uiDispatcher ?? MviInlineUiDispatcher.Instance;
    }
    /// <summary>获取只读业务状态快照；直接使用 State.X 进行 UI 绑定。</summary>
    public TState State => _state;
    /// <summary>获取借用的 Store；业务代码不应在 ViewModel 内处理它。</summary>
    protected IMviStore<TState, TIntent> Store { get; }
    /// <summary>获取 UI 调度器。</summary>
    public IMviUiDispatcher UiDispatcher { get; }
    /// <summary>声明一个随当前视图绑定释放的本地行为。</summary>
    /// <typeparam name="TEffect">接收的结果类型。</typeparam>
    /// <param name="bindings">本次绑定的资源集合。</param>
    /// <param name="behavior">在界面线程执行的行为。</param>
    public void BindEffect<TEffect>(MviDisposableBag bindings, Action<TEffect> behavior)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        ArgumentNullException.ThrowIfNull(behavior);
        if (Store is not MviStore<TState, TIntent> store) return;
        int detached = 0;
        var subscription = store.SubscribeEffects((value, intent) =>
        {
            if (value is not TEffect effect) return;
            try
            {
                UiDispatcher.Post(() =>
                {
                    if (Volatile.Read(ref detached) != 0 || Volatile.Read(ref _disposed) != 0) return;
                    try { behavior(effect); }
                    catch (Exception error) { Target.Report(error, "Binding", intent); }
                });
            }
            catch (Exception error) { Target.Report(error, "Binding", intent); }
        });
        bindings.Add(() =>
        {
            Interlocked.Exchange(ref detached, 1);
            subscription.Dispose();
        });
    }
    /// <summary>获取当前是否在应用状态，生成的输入 setter 用来抑制回声。</summary>
    protected bool IsApplyingState => _applying;
    /// <summary>属性变更通知；一轮投影先完成所有写入，再发送通知。</summary>
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>启动生成式命令和投影；仅在构造或 UI 线程初始化期间调用一次。</summary>
    protected void InitializeBindings()
    {
        if (_initialized) throw new InvalidOperationException("绑定已初始化。");
        _initialized = true;
        try
        {
            InitializeGeneratedCommands();
            _resources.Add(Store.States.Subscribe(this, static (state, model) => model.QueueProjection(state)));
            _bindingsReady = true;
        }
        catch (Exception failure)
        {
            try { Dispose(); } catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }
    /// <summary>验证命令和订阅已成功初始化；不保证 UI 首次投影已完成。</summary>
    /// <exception cref="InvalidOperationException">派生构造函数尚未成功调用 InitializeBindings。</exception>
    public void VerifyBindingsInitialized()
    {
        if (!_bindingsReady) throw new InvalidOperationException("请在派生构造函数完成自身初始化后调用 InitializeBindings。");
    }
    /// <summary>由生成器安装命令。</summary>
    protected virtual void InitializeGeneratedCommands() { }
    /// <summary>登记生成命令的通知和所有权。</summary>
    /// <typeparam name="TCommand">命令类型。</typeparam>
    /// <param name="command">新建命令。</param>
    /// <returns>原命令。</returns>
    protected TCommand OwnCommand<TCommand>(TCommand command) where TCommand : MviCommandBase
    {
        if (command is MviAsyncCommand asyncCommand && Target.Stream is not null) asyncCommand.Target = Target;
        _commands.Add(command);
        _resources.Add(command);
        return command;
    }
    /// <summary>绑定生成命令与 Store 的防重范围。</summary>
    protected MviAsyncCommand CreateCommand(Type intentType, Func<bool> canExecute,
        Func<object?, CancellationToken, Action, ValueTask<MviExecutionResult>> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        MviAsyncCommand command = new(canExecute, execute, UiDispatcher);
        if (Store is MviStore<TState, TIntent> store && store.DropKey(intentType) is { } key)
        {
            command.IsBlocked = () => store.IsBusy(key);
            void Changed(object changed)
            {
                if (!Equals(key, changed)) return;
                try { command.NotifyCanExecuteChanged(); }
                catch (Exception error) { command.Target.Report(error, "Binding"); }
            }
            store.DropChanged += Changed;
            command.Unsubscribe = () => store.DropChanged -= Changed;
        }
        return OwnCommand(command);
    }
    /// <summary>生成命令在 Store 确认接纳后启动进度并清理输入。</summary>
    protected ValueTask<MviExecutionResult> DispatchCommandAsync(TIntent intent, CancellationToken token, Action admitted)
    {
        ArgumentNullException.ThrowIfNull(admitted);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Store is MviStore<TState, TIntent> store) return store.DispatchCore(intent, token, false, admitted);
        return AwaitAdmissionAsync(Store.DispatchAsync(intent, token), admitted);
    }
    private async ValueTask<MviExecutionResult> AwaitAdmissionAsync(ValueTask<MviExecutionResult> pending, Action admitted)
    {
        var result = await pending.ConfigureAwait(true);
        if (result is MviExecutionResult.Completed or MviExecutionResult.ShortCircuited)
            if (Volatile.Read(ref _disposed) == 0) admitted();
        return result;
    }
    private void QueueProjection(TState state) => UiDispatcher.Post(() =>
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _applying = true;
        try
        {
            _state = state;
            _notifications.Add(nameof(State));
            ApplyStateCore(state);
        }
        finally
        {
            FlushPropertyChanges();
            _applying = false;
            foreach (MviCommandBase command in _commands) command.NotifyCanExecuteChanged();
        }
    });
    /// <summary>只投影明确声明的状态属性；本地输入不受业务回显覆盖。</summary>
    /// <param name="state">完整状态快照。</param>
    protected virtual void ApplyStateCore(TState state) { }
    /// <summary>更新 UI 线程拥有的属性缓冲，生成 setter 调用此方法。</summary>
    /// <typeparam name="TValue">属性类型。</typeparam>
    /// <param name="field">缓冲引用。</param>
    /// <param name="value">新值。</param>
    /// <param name="propertyName">属性名称。</param>
    /// <returns>是否发生变化。</returns>
    protected bool SetProperty<TValue>(ref TValue field, TValue value, [CallerMemberName] string? propertyName = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (EqualityComparer<TValue>.Default.Equals(field, value)) return false;
        field = value;
        if (_applying) { if (!_notifications.Contains(propertyName)) _notifications.Add(propertyName); }
        else
        {
            RaisePropertyChanged(propertyName);
            foreach (MviCommandBase command in _commands) command.NotifyCanExecuteChanged();
        }
        return true;
    }
    private void FlushPropertyChanges()
    {
        string?[] pending = _notifications.ToArray();
        _notifications.Clear();
        foreach (string? name in pending) RaisePropertyChanged(name);
    }
    private void RaisePropertyChanged(string? name)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }
        catch (Exception error) { Target.Report(error, "Binding"); }
    }
    /// <summary>以该属性最近的编辑值去重，只有最新编辑可以恢复投影。</summary>
    /// <typeparam name="TValue">投影属性类型。</typeparam>
    /// <param name="value">控件提交的值。</param>
    /// <param name="committed">当前投影值。</param>
    /// <param name="createIntent">用本次编辑构造意图。</param>
    /// <param name="restore">从当前状态恢复属性。</param>
    /// <param name="propertyName">投影属性名称。</param>
    protected void ProposeStateChange<TValue>(TValue value, TValue committed, Func<TValue, TIntent> createIntent,
        Action<TState> restore, [CallerMemberName] string propertyName = "")
    {
        ArgumentNullException.ThrowIfNull(createIntent);
        ArgumentNullException.ThrowIfNull(restore);
        if (_applying) return;
        var previous = _pendingEdits?.GetValueOrDefault(propertyName) is PendingEdit<TValue> edit ? edit.Value : committed;
        if (EqualityComparer<TValue>.Default.Equals(previous, value)) return;
        DispatchEdit(createIntent(value), propertyName, new PendingEdit<TValue>(value, restore));
    }
    /// <summary>可写状态投影请求修改：派发意图后把控件恢复为已提交值，不重复派发。</summary>
    /// <param name="intent">请求修改的意图。</param>
    /// <param name="propertyName">需要恢复显示的投影属性名称。</param>
    /// <param name="restore">按已提交状态恢复该投影属性的动作。</param>
    protected void ProposeStateChange(TIntent intent, string propertyName, Action<TState> restore)
        => DispatchEdit(intent, propertyName, new PendingEdit(restore));

    private void DispatchEdit(TIntent intent, string propertyName, PendingEdit edit)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        (_pendingEdits ??= [])[propertyName] = edit;
        var dispatch = DispatchIntentAsync(intent);
        if (dispatch.IsCompletedSuccessfully)
        {
            dispatch.GetAwaiter().GetResult();
            RestoreProjection(propertyName, edit);
            return;
        }
        _ = RestoreAfterDispatchAsync(dispatch, propertyName, edit);
    }
    private async Task RestoreAfterDispatchAsync(ValueTask<MviExecutionResult> dispatch, string propertyName, PendingEdit edit)
    {
        try { await dispatch.ConfigureAwait(false); }
        catch (Exception error) { if (Target.Stream is null) Target.Report(error, "Binding"); }
        RestoreProjection(propertyName, edit);
    }
    private void RestoreProjection(string propertyName, PendingEdit edit) => UiDispatcher.Post(() =>
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        // 回执排进 UI 队列后，用户仍可能再次编辑同一属性。
        if (!_pendingEdits!.TryGetValue(propertyName, out var current) || !ReferenceEquals(current, edit)) return;
        _pendingEdits.Remove(propertyName);
        // 恢复与通知期间抑制控件回声，避免恢复通知引发再次派发。
        _applying = true;
        try
        {
            edit.Restore(_state);
            // 即使已提交值未变化也通知，让控件放弃被拒绝的编辑。
            if (!_notifications.Contains(propertyName)) _notifications.Add(propertyName);
            FlushPropertyChanges();
            foreach (MviCommandBase command in _commands) command.NotifyCanExecuteChanged();
        }
        finally { _applying = false; }
    });
    /// <summary>生成的命令从唯一的意图入口进入运行时。</summary>
    /// <param name="intent">快照意图。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>完整业务任务。</returns>
    protected ValueTask<MviExecutionResult> DispatchAsync(TIntent intent, CancellationToken cancellationToken = default)
        => DispatchIntentAsync(intent, cancellationToken);
    /// <summary>校验跨平台入口的意图类型并转入 Store。</summary>
    /// <param name="intent">平台输入。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>处理任务。</returns>
    protected override ValueTask<MviExecutionResult> DispatchCoreAsync(IMviIntent intent, CancellationToken cancellationToken)
        => intent is TIntent typed ? Store.DispatchAsync(typed, cancellationToken)
            : throw new ArgumentException("意图不属于当前组件。", nameof(intent));
    /// <summary>派生模型拥有的额外资源清理钩子。</summary>
    protected virtual void OnDispose() { }
    /// <summary>使排队的投影失效并清理所有订阅；不销毁借用的 Store。</summary>
    public override void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        List<Exception> errors = [];
        try { _resources.Dispose(); } catch (Exception exception) { errors.Add(exception); }
        try { OnDispose(); } catch (Exception exception) { errors.Add(exception); }
        // 不在非 UI 线程清空投影列表；生命周期标志使已排队的 UI 回调失效。
        PropertyChanged = null;
        base.Dispose();
        GC.SuppressFinalize(this);
        if (errors.Count != 0) throw new AggregateException("ViewModel 清理失败。", errors);
    }
}
