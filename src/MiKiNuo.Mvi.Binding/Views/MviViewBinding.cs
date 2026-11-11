using MiKiNuo.Mvi.Binding.Disposables;

namespace MiKiNuo.Mvi.Binding.Views;

/// <summary>
/// 跨平台 View 绑定的共享事务缝：把订阅安装收敛为原子操作。
/// </summary>
/// <remarks>
/// Avalonia 与 Godot 的 View 适配器各自持有借用状态与平台生命周期，
/// 但「安装失败必须释放半成品订阅并聚合安装与清理异常」这一不变量在此单一实现，
/// 避免两个平台各写一遍回滚逻辑而产生语义漂移。
/// </remarks>
public static class MviViewBinding
{
    /// <summary>
    /// 在新建订阅袋中执行安装；成功返回已提交的袋，失败释放半成品并抛出原始异常。
    /// </summary>
    /// <param name="install">向订阅袋登记本代订阅的安装动作。</param>
    /// <returns>安装成功的订阅袋，所有权移交调用方。</returns>
    /// <remarks>
    /// 安装抛出时先释放已登记的半成品订阅；若清理再次抛出，
    /// 以 <see cref="AggregateException"/> 同时暴露安装异常与清理异常。
    /// 调用方负责在失败时清空自身的借用引用。
    /// </remarks>
    public static MviDisposableBag Install(Action<MviDisposableBag> install)
    {
        ArgumentNullException.ThrowIfNull(install);
        MviDisposableBag pending = new();
        try
        {
            install(pending);
            return pending;
        }
        catch (Exception failure)
        {
            try { pending.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }
}