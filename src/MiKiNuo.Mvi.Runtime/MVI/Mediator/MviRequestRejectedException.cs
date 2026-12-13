using MiKiNuo.Mvi.Abstractions.MVI.Intent;

namespace MiKiNuo.Mvi.Runtime.MVI.Mediator;

/// <summary>请求未执行，无法取得业务响应。</summary>
public sealed class MviRequestRejectedException : InvalidOperationException
{
    internal MviRequestRejectedException(MviExecutionResult reason) : base($"请求未执行：{reason}。") => Reason = reason;

    /// <summary>获取并发拒绝或中间件短路原因。</summary>
    public MviExecutionResult Reason { get; }
}
