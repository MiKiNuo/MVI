namespace MiKiNuo.Mvi.Abstractions.MVI.Intent;
/// <summary>将一个类型化业务方法注册到生成的意图分派入口；分发类型由方法声明的具体意图参数推导。</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class MviHandleAttribute : Attribute
{
    /// <summary>同一范围内的调度策略。</summary>
    public MviConcurrency Concurrency { get; set; }
    /// <summary>实例内共享的组名，默认按意图类型隔离。</summary>
    public string? Group { get; set; }
}

/// <summary>意图并发策略。</summary>
public enum MviConcurrency
{
    /// <summary>在执行容量内并行。</summary>
    Parallel,
    /// <summary>已有操作时拒绝新操作。</summary>
    Drop,
    /// <summary>取消旧操作并阻止过期提交。</summary>
    Latest,
    /// <summary>按接纳顺序逐个执行。</summary>
    Sequential
}
