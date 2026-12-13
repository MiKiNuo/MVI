namespace MiKiNuo.Mvi.Abstractions.MVI.Intent;

/// <summary>命令或意图的执行结果，不代表业务是否成功。</summary>
public enum MviExecutionResult
{
    /// <summary>处理流程正常完成。</summary>
    Completed,
    /// <summary>命令条件不满足，未派发。</summary>
    CannotExecute,
    /// <summary>并发策略拒绝本次操作。</summary>
    Dropped,
    /// <summary>中间件正常结束而未进入处理器。</summary>
    ShortCircuited
}
