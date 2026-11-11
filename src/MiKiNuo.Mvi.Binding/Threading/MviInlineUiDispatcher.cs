namespace MiKiNuo.Mvi.Binding.Threading;

/// <summary>
/// 表示同步执行的 <see cref="IMviUiDispatcher"/>。
/// </summary>
/// <remarks>
/// <para>
/// <c>Post</c> 直接在<b>调用线程</b>同步执行回调，不做任何线程 marshaling，也不依赖静态可变状态。
/// 仅当调用线程本身就是 UI 线程，或处于无 UI 的 headless/测试/后台 worker 场景时才安全。
/// </para>
/// <para>
/// 本类型是未显式注入平台调度器时的缺省回退。真实多线程 UI 应用<b>必须</b>注入平台调度器
/// （如 Avalonia/Godot 实现）；否则后台线程触发的投影会经此缺省直接写 UI，造成跨线程访问。
/// </para>
/// </remarks>
public sealed class MviInlineUiDispatcher : IMviUiDispatcher
{
    /// <summary>
    /// 获取全局共享的同步调度器实例。
    /// </summary>
    public static MviInlineUiDispatcher Instance { get; } = new();

    private MviInlineUiDispatcher()
    {
    }

    /// <summary>
    /// 在调用线程同步执行操作（不 marshaling 到独立 UI 线程）。
    /// </summary>
    /// <param name="action">需要在调用线程上执行的操作。</param>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
    }
}
