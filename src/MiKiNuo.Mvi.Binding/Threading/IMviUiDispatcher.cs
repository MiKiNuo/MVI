namespace MiKiNuo.Mvi.Binding.Threading;

/// <summary>
/// 表示 MVI 框架内的 UI 线程调度抽象。
/// </summary>
/// <remarks>
/// <para>
/// 平台无关的 <c>Post</c> 契约由各平台实现（如 Avalonia <c>Dispatcher.UIThread</c>、Godot 主线程帧队列），
/// Application 层只依赖此抽象以避免反向引用平台程序集。所有实现必须遵守以下统一语义：
/// </para>
/// <list type="bullet">
/// <item><description>
/// <b>执行上下文</b>：操作必须在本实现指定的 UI 执行上下文上运行，不得在其他线程执行。
/// 平台调度器异步 marshaling 到平台 UI 线程；<see cref="MviInlineUiDispatcher"/> 同步在调用线程执行，
/// 因此仅当调用线程本身就是 UI 线程（或无 UI 的 headless/测试场景）时才安全。
/// </description></item>
/// <item><description>
/// <b>返回时机</b>：除内联实现外，<c>Post</c> 入队后立即返回，不等待操作执行完成。
/// </description></item>
/// <item><description>
/// <b>顺序</b>：同一生产者投递的操作按 FIFO 顺序执行；操作内部可再次 <c>Post</c>（允许重入）。
/// </description></item>
/// <item><description>
/// <b>背压</b>：有界实现队列满时必须抛出 <see cref="InvalidOperationException"/> 显式失败，
/// 不得静默丢弃或无界积压。
/// </description></item>
/// </list>
/// <para>
/// 真实 UI 应用必须注入平台调度器；依赖内联缺省会在后台线程直接写 UI，造成跨线程访问。
/// </para>
/// </remarks>
public interface IMviUiDispatcher
{
    /// <summary>
    /// 将操作投递到本实现指定的 UI 执行上下文。
    /// </summary>
    /// <param name="action">需要在 UI 线程上执行的操作；不得为 <c>null</c>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> 为 <c>null</c>。</exception>
    /// <exception cref="InvalidOperationException">有界实现的待执行队列已满。</exception>
    public void Post(Action action);
}
