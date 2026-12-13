using MiKiNuo.Mvi.Runtime.MVI.Store;
using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Binding.Threading;
using R3;
namespace MiKiNuo.Mvi.Binding.Command;
/// <summary>按命令统计在途操作，并发准入由 Store 决定。</summary>
public sealed class MviAsyncCommand : MviCommandBase, IMviAsyncCommand
{
    private readonly Func<object?, CancellationToken, Action, ValueTask<MviExecutionResult>> _execute;
    internal ErrorTarget Target { get; set; }
    private int _running;
    /// <inheritdoc/>
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    /// <summary>创建使用状态流的命令。</summary>
    /// <param name="canExecute">状态流。</param>
    /// <param name="executeAsync">业务执行委托。</param>
    /// <param name="uiDispatcher">UI 调度器。</param>
    /// <param name="errorStream">借用的错误流。</param>
    public MviAsyncCommand(Observable<bool> canExecute, Func<object?, CancellationToken, ValueTask<MviExecutionResult>> executeAsync, IMviUiDispatcher? uiDispatcher = null, MviErrorStream? errorStream = null)
        : base(canExecute, uiDispatcher)
    {
        Target = new(errorStream);
        ArgumentNullException.ThrowIfNull(executeAsync);
        _execute = (parameter, token, start) => { start(); return executeAsync(parameter, token); };
    }
    /// <summary>创建使用绑定条件的命令，不为每个命令额外订阅整个 Store。</summary>
    /// <param name="canExecute">可执行条件。</param>
    /// <param name="executeAsync">业务执行委托。</param>
    /// <param name="uiDispatcher">UI 调度器。</param>
    /// <param name="errorStream">借用的错误流。</param>
    public MviAsyncCommand(Func<bool> canExecute, Func<object?, CancellationToken, ValueTask<MviExecutionResult>> executeAsync, IMviUiDispatcher? uiDispatcher = null, MviErrorStream? errorStream = null)
        : base(canExecute, uiDispatcher)
    {
        Target = new(errorStream);
        ArgumentNullException.ThrowIfNull(executeAsync);
        _execute = (parameter, token, start) => { start(); return executeAsync(parameter, token); };
    }
    internal MviAsyncCommand(Func<bool> canExecute, Func<object?, CancellationToken, Action, ValueTask<MviExecutionResult>> execute, IMviUiDispatcher uiDispatcher)
        : base(canExecute, uiDispatcher)
    {
        Target = new(null);
        _execute = execute;
    }
    /// <summary>获取当前是否有操作正在执行。</summary>
    public bool IsRunning => Volatile.Read(ref _running) != 0;
    internal Func<bool>? IsBlocked { get; set; }
    internal Action? Unsubscribe { get; set; }
    /// <inheritdoc/>
    protected override void OnDispose()
    {
        PropertyChanged = null;
        Unsubscribe?.Invoke();
    }
    /// <summary>同时检查业务条件与并发范围。</summary>
    /// <param name="parameter">参数。</param>
    /// <returns>是否可执行。</returns>
    public override bool CanExecute(object? parameter) => IsBlocked?.Invoke() != true && base.CanExecute(parameter);
    /// <summary>平台 void 入口：同步构造失败和异步执行失败均被观察。</summary>
    /// <param name="parameter">参数。</param>
    public override void Execute(object? parameter)
    {
        try
        {
            ValueTask<MviExecutionResult> execution = ExecuteAsync(parameter);
            if (!execution.IsCompletedSuccessfully) _ = ObserveAsync(execution);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { if (Target.Stream is null) Target.Report(exception, "Command"); }
    }
    /// <summary>显式异步调用保留异常和取消语义；重复提交返回并发拒绝。</summary>
    /// <param name="parameter">快照构造的 payload。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>完整业务任务。</returns>
    public async ValueTask<MviExecutionResult> ExecuteAsync(object? parameter, CancellationToken cancellationToken = default)
    {
        using var scope = Target.Begin();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfDisposed();
            if (!base.CanExecute(parameter)) return MviExecutionResult.CannotExecute;
            if (IsBlocked?.Invoke() == true) return MviExecutionResult.Dropped;
            bool running = false;
            void Start()
            {
                running = true;
                if (Interlocked.Increment(ref _running) == 1) NotifyRunningChanged();
            }
            try
            {
                return await _execute(parameter, cancellationToken, Start).ConfigureAwait(false);
            }
            finally { if (running) Finish(); }
        }
        catch (Exception error)
        {
            if (Target.Stream is not null) Target.Report(error, "Command");
            throw;
        }
    }
    private async Task ObserveAsync(ValueTask<MviExecutionResult> pending)
    {
        try { await pending.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception exception) { if (Target.Stream is null) Target.Report(exception, "Command"); }
    }
    private void Finish()
    {
        if (Interlocked.Decrement(ref _running) == 0) NotifyRunningChanged();
    }

    private void NotifyRunningChanged()
    {
        try { PostWhileAlive(() => PropertyChanged?.Invoke(this, new(nameof(IsRunning)))); }
        catch (Exception exception) { ReportUiFailure(exception); }
    }
}
