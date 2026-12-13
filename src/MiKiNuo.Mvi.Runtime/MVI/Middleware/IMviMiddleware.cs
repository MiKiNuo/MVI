using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.State;
namespace MiKiNuo.Mvi.Runtime.MVI.Middleware;
/// <summary>仅供中间件读取当前业务状态。</summary>
/// <typeparam name="TState">组件状态。</typeparam>
public interface IMviMiddlewareContext<out TState> where TState : IMviState
{
    /// <summary>获取当前已提交的状态。</summary>
    public TState State { get; }
}

/// <summary>意图管线中的下一个处理步骤。</summary>
/// <returns>后续处理的完成任务。</returns>
public delegate ValueTask MviNext();
/// <summary>在 Handler 前后执行日志、校验或取消等横切处理。</summary>
/// <typeparam name="TState">组件状态。</typeparam>
/// <typeparam name="TIntent">组件意图。</typeparam>
public interface IMviMiddleware<TState, in TIntent>
    where TState : IMviState where TIntent : IMviIntent
{
    /// <summary>执行一次横切处理。可短路，或在本层结束前调用一次 nextStep。</summary>
    /// <param name="intent">输入意图；诊断默认不得记录其值。</param>
    /// <param name="context">本组件状态上下文。</param>
    /// <param name="nextStep">下一步。调用者应等待或返回其任务。Store 会等待已启动的续步完成。若调用 <see cref="ValueTask.AsTask"/>，调用者负责等待或返回转换后的任务并处理其失败。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>处理任务。</returns>
    public ValueTask InvokeAsync(TIntent intent, IMviMiddlewareContext<TState> context, MviNext nextStep, CancellationToken cancellationToken);
}
