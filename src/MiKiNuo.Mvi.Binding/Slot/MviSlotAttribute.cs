namespace MiKiNuo.Mvi.Binding.Slot;

/// <summary>指定此位置展示的直接子组件模型类型，不创建业务实例。</summary>
/// <param name="viewModelType">子组件 ViewModel 类型。</param>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class MviSlotAttribute(Type viewModelType) : Attribute
{
    /// <summary>获取子组件模型类型。</summary>
    public Type ViewModelType { get; } = viewModelType ?? throw new ArgumentNullException(nameof(viewModelType));
}
