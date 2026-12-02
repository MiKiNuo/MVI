namespace MiKiNuo.Mvi.Abstractions.MVI.Mediator;

/// <summary>声明 Feature Handler 在组合内发送的请求契约，适用于经辅助方法或接口值发送的请求。</summary>
/// <param name="requestType">实现 <see cref="IMviRequest{TResponse}"/> 的具体请求类型。</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class MviConsumesRequestAttribute(Type requestType) : Attribute
{
    /// <summary>获取消费的请求契约类型。</summary>
    public Type RequestType { get; } = requestType;
}
