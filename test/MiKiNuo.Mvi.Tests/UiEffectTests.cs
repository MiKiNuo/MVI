using MiKiNuo.Mvi.Binding.Disposables;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using R3;
using TUnit.Assertions;
using TUnit.Core;

namespace MiKiNuo.Mvi.Tests;

/// <summary>验证从业务提交到界面行为的交付边界。</summary>
public sealed class UiEffectTests
{
    /// <summary>相同结果不依赖状态变化，定位失败不阻断提示。</summary>
    [Test]
    public async Task EffectsFollowProjectionAsync()
    {
        using MviErrorStream errors = new();
        List<MviError> reports = [];
        using var observer = errors.Errors.Subscribe(reports.Add);
        await using var store = TestCheck.Store(new((context, _) =>
        {
            context.Reduce(new CounterMutation.Rename("新增"));
            context.Emit("新增");
            return ValueTask.CompletedTask;
        }), errorStream: errors);
        QueueUiDispatcher dispatcher = new();
        using ProjectionViewModel model = new(store, dispatcher);
        using MviDisposableBag bindings = new();
        List<string> calls = [];
        model.BindEffect<string>(bindings, _ =>
        {
            calls.Add("定位" + model.Label);
            throw new InvalidOperationException("定位失败");
        });
        model.BindEffect<string>(bindings, name => calls.Add("提示" + name));
        await store.DispatchAsync(new CounterIntent.Run());
        await store.DispatchAsync(new CounterIntent.Run());
        await Assert.That(calls.Count).IsEqualTo(0);
        dispatcher.Drain();
        await Assert.That(string.Join(',', calls)).IsEqualTo("定位新增,提示新增,定位新增,提示新增");
        await Assert.That(reports.Count).IsEqualTo(2);
        await Assert.That(reports[0].IntentType).IsEqualTo(typeof(CounterIntent.Run));
        await Assert.That(store.CurrentState.Label).IsEqualTo("新增");
    }
}
