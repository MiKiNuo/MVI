namespace MiKiNuo.Mvi.Abstractions.MVI.Mediator;

/// <summary>从处理方法的具体请求或通知参数推导组件路由。</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class MviRouteHandlerAttribute : Attribute
{
    /// <summary>获取或设置消息并发策略。</summary>
    public Intent.MviConcurrency Concurrency { get; set; }
    /// <summary>获取或设置组件内并发组。</summary>
    public string? Group { get; set; }
}
