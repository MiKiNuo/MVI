namespace MiKiNuo.Mvi.Abstractions.MVI.Intent;
/// <summary>将一个类型化业务方法注册到生成的意图分派入口；分发类型由方法声明的具体意图参数推导。</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class MviHandleAttribute : Attribute;
