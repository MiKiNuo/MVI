namespace MiKiNuo.Mvi.Abstractions.MVI.Mediator;

/// <summary>
/// 表示 Handler 处理方法与请求契约的声明式映射。
/// </summary>
/// <remarks>
/// 标注在 MviIntentHandler 子类的处理方法上，声明本 Feature 是该请求契约的提供方，
/// 组合构建器据此在组合范围内注册路由处理器并把消费方绑定到本实例。
/// 无参标记从消息参数推导路由，可按需接收上下文和取消令牌。
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class MviRouteHandlerAttribute : Attribute
{
    /// <summary>从处理方法推导消息类型。</summary>
    public MviRouteHandlerAttribute() { }
    /// <summary>保留显式声明的旧路由入口。</summary>
    /// <param name="requestType">请求类型。</param>
    public MviRouteHandlerAttribute(Type requestType) => RequestType = requestType;
    /// <summary>获取或设置消息并发策略。</summary>
    public Intent.MviConcurrency Concurrency { get; set; }
    /// <summary>获取或设置组件内并发组。</summary>
    public string? Group { get; set; }
    /// <summary>
    /// 获取请求契约类型。
    /// </summary>
    public Type? RequestType { get; }
}
