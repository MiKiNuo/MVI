namespace MiKiNuo.Mvi.Abstractions.DI;

/// <summary>在界面 ViewModel 或无界面 Handler 上声明组件。</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class MviComponentAttribute(params Type[] children) : Attribute
{
    /// <summary>获取按声明顺序创建的直接子组件类型。</summary>
    public Type[] Children { get; } = children;
}
