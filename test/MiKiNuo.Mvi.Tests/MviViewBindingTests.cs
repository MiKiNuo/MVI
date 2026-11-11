using MiKiNuo.Mvi.Binding.Disposables;
using MiKiNuo.Mvi.Binding.Views;
using TUnit.Assertions;
using TUnit.Core;
namespace MiKiNuo.Mvi.Tests;
/// <summary>View 绑定共享事务缝：原子安装与失败回滚不变量。</summary>
public sealed class MviViewBindingTests
{
    /// <summary>安装成功移交已提交订阅袋，订阅未被提前释放。</summary>
    [Test] public async Task InstallSuccessCommitsBagAsync()
    {
        int released = 0;
        MviDisposableBag bag = MviViewBinding.Install(b => b.Add(() => released++));
        await Assert.That(released).IsEqualTo(0);
        bag.Dispose();
        await Assert.That(released).IsEqualTo(1);
    }

    /// <summary>安装失败释放已登记的半成品订阅并保留原始异常。</summary>
    [Test] public async Task InstallFailureRollsBackPartialSubscriptionsAsync()
    {
        int released = 0;
        InvalidOperationException failure = new("install");
        InvalidOperationException actual = await TestCheck.ThrowsAsync<InvalidOperationException>(() =>
        {
            MviViewBinding.Install(b => { b.Add(() => released++); throw failure; });
            return Task.CompletedTask;
        });
        await Assert.That(actual).IsSameReferenceAs(failure);
        await Assert.That(released).IsEqualTo(1);
    }

    /// <summary>安装与清理同时失败时聚合两者，不吞没清理异常。</summary>
    [Test] public async Task InstallAndCleanupFailureAggregateBothAsync()
    {
        InvalidOperationException failure = new("install");
        InvalidOperationException cleanup = new("cleanup");
        AggregateException actual = await TestCheck.ThrowsAsync<AggregateException>(() =>
        {
            MviViewBinding.Install(b => { b.Add(() => throw cleanup); throw failure; });
            return Task.CompletedTask;
        });
        await Assert.That(actual.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(actual.InnerExceptions[0]).IsSameReferenceAs(failure);
        AggregateException cleanupAggregate = (AggregateException)actual.InnerExceptions[1];
        await Assert.That(cleanupAggregate.InnerExceptions[0]).IsSameReferenceAs(cleanup);
    }
}