namespace MiKiNuo.Mvi.Abstractions.MVI.Reducer;
/// <summary>标记纯状态转换方法；分发类型由方法声明的具体变化参数推导。</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class MviReduceAttribute : Attribute;
