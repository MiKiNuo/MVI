using MiKiNuo.Mvi.Samples.Avalonia.Composition;
using MiKiNuo.Mvi.Samples.Avalonia.Features.CompositionDemo;
using TUnit.Assertions;
using TUnit.Core;
using R3;
using MiKiNuo.Mvi.Runtime.MVI.Mediator;
using MiKiNuo.Mvi.Runtime.MVI.Middleware;
using MiKiNuo.Mvi.Runtime.MVI.Store;

namespace MiKiNuo.Mvi.Tests;

/// <summary>从生成组合句柄验证完整组合的业务行为及隔离。</summary>
public sealed class MviCompositionDemoTests
{
    /// <summary>部分投递失败不撤销明细，业务拒绝不发布成功事实。</summary>
    [Test]
    public async Task OnlyCommittedSelectionsPublishOrderedFactsAsync()
    {
        using MviCompositionScope scope = new();
        using var source = scope.CreateEndpoint(Guid.NewGuid());
        using var details = scope.CreateEndpoint(Guid.NewGuid());
        using var unavailable = scope.CreateEndpoint(Guid.NewGuid());
        using var observer = scope.CreateEndpoint(Guid.NewGuid());
        List<MedicineAdded> facts = [];
        using var rejected = scope.Subscribe<MedicineAdded>(unavailable.InstanceId, _ => throw new InvalidOperationException("队列已满"));
        using var accepted = scope.Subscribe<MedicineAdded>(observer.InstanceId, facts.Add);
        var handler = new MedicationDetailsHandler(details);
        await using MviStore<MedicationDetailsState, SubmitMedicine> store = new(new(), handler, new MedicationDetailsReducer());
        scope.Register<SubmitMedicine, MedicineSelectionResult>(details.InstanceId, handler.DispatchRequestAsync);
        var first = await source.SendAsync(new SubmitMedicine("甲"));
        await Assert.That(first.Added).IsTrue();
        await Assert.That(first.Error).IsNotNull();
        await Assert.That((await source.SendAsync(new SubmitMedicine("甲"))).Added).IsFalse();
        await Assert.That((await source.SendAsync(new SubmitMedicine("乙"))).Added).IsTrue();
        await Assert.That(facts.Count).IsEqualTo(2);
        await Assert.That(facts[0]).IsEqualTo(new MedicineAdded("甲", 1));
        await Assert.That(facts[1]).IsEqualTo(new MedicineAdded("乙", 2));
    }

    /// <summary>明细提交不等待摘要执行，摘要失败独立报告。</summary>
    [Test]
    public async Task AcceptedSummaryCanFailAfterDetailsCommitAsync()
    {
        using MviCompositionScope scope = new();
        using var source = scope.CreateEndpoint(Guid.NewGuid());
        using var details = scope.CreateEndpoint(Guid.NewGuid());
        using var summary = scope.CreateEndpoint(Guid.NewGuid());
        using var stream = new MviErrorStream();
        TaskCompletionSource failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var errors = stream.Errors.Subscribe(_ => failed.TrySetResult());
        var blocker = new FailedSummary();
        var subscriber = new PrescriptionWorkspaceHandler();
        await using MviStore<PrescriptionWorkspaceState, MedicineAdded> workspace = new(new(), subscriber, new PrescriptionWorkspaceReducer(), [blocker], errorStream: stream);
        using var subscription = scope.Subscribe<MedicineAdded>(summary.InstanceId, subscriber.AcceptNotification);
        var handler = new MedicationDetailsHandler(details);
        await using MviStore<MedicationDetailsState, SubmitMedicine> store = new(new(), handler, new MedicationDetailsReducer());
        scope.Register<SubmitMedicine, MedicineSelectionResult>(details.InstanceId, handler.DispatchRequestAsync);
        try
        {
            var result = await source.SendAsync(new SubmitMedicine("甲")).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            await Assert.That(result).IsEqualTo(new MedicineSelectionResult(true, null));
            await Assert.That(store.CurrentState.Names[0]).IsEqualTo("甲");
        }
        finally { blocker.Release.SetResult(); }
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.That(workspace.CurrentState.Version).IsEqualTo(0L);
    }

    private sealed class FailedSummary : IMviMiddleware<PrescriptionWorkspaceState, MedicineAdded>
    {
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <inheritdoc/>
        public async ValueTask InvokeAsync(MedicineAdded intent, IMviMiddlewareContext<PrescriptionWorkspaceState> context, MviNext nextStep, CancellationToken cancellationToken)
        {
            await Release.Task.WaitAsync(cancellationToken);
            throw new InvalidOperationException("摘要更新失败");
        }
    }

    /// <summary>明细拒绝重复药品时不增加成功次数。</summary>
    [Test]
    public async Task DuplicateSelectionDoesNotCommitOrCountAsSuccessAsync()
    {
        using GeneratedMviContainer container = new();
        await using PrescriptionComposition workspace = await container.CreatePrescriptionCompositionAsync();
        var search = workspace.MedicineSearch.ViewModel;
        await search.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Search("甲"));
        await search.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品甲"));
        await search.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品甲"));
        await Assert.That(search.State.CompletedSelections).IsEqualTo(1);
        await Assert.That(search.State.Error).IsEqualTo("药品已添加。");
        await Assert.That(workspace.MedicationDetails.ViewModel.State.Names.Length).IsEqualTo(1);
    }

    /// <summary>同一检索业务独立运行并能嵌入两个互不影响的工作区。</summary>
    [Test]
    public async Task ReusableSearchAndWorkspacesStayIndependentAsync()
    {
        using GeneratedMviContainer container = new();
        await using MedicineSearchComposition standalone = await container.CreateMedicineSearchCompositionAsync();
        await using PrescriptionComposition first = await container.CreatePrescriptionCompositionAsync();
        await using PrescriptionComposition second = await container.CreatePrescriptionCompositionAsync();

        await standalone.MedicineSearch.ViewModel.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Search("甲"));
        await standalone.MedicineSearch.ViewModel.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品甲"));
        await first.MedicineSearch.ViewModel.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Search("乙"));
        await first.MedicineSearch.ViewModel.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品乙"));

        await Assert.That(standalone.MedicineSearch.ViewModel.State.CompletedSelections).IsEqualTo(1);
        await Assert.That(first.MedicationDetails.ViewModel.State.Names.Length).IsEqualTo(1);
        await Assert.That(second.MedicationDetails.ViewModel.State.Names.Length).IsEqualTo(0);
        await Assert.That(second.MedicineSearch.ViewModel.State.CompletedSelections).IsEqualTo(0);
    }

    /// <summary>父 MVI 通过范围通知取得摘要，不直接订阅子状态。</summary>
    [Test]
    public async Task ParentReceivesLocalSummaryNotificationAsync()
    {
        using GeneratedMviContainer container = new();
        await using PrescriptionComposition composition = await container.CreatePrescriptionCompositionAsync();
        TaskCompletionSource received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        composition.PrescriptionWorkspace.ViewModel.PropertyChanged += (_, _) =>
        {
            if (composition.PrescriptionWorkspace.ViewModel.State.LastMedicine == "演示药品甲") received.TrySetResult();
        };

        await composition.MedicineSearch.ViewModel.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Search("甲"));
        await composition.MedicineSearch.ViewModel.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品甲"));

        await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>检索选择经中介者完成明细更新并明确回流。</summary>
    [Test]
    public async Task SelectionUpdatesDetailsAsync()
    {
        using GeneratedMviContainer container = new();
        await using PrescriptionComposition composition = await container.CreatePrescriptionCompositionAsync();

        await composition.MedicineSearch.ViewModel.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Search("甲"));
        await Assert.That(composition.MedicineSearch.ViewModel.State.Results.Length).IsEqualTo(1);
        await composition.MedicineSearch.ViewModel.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品甲"));

        await Assert.That(composition.MedicationDetails.ViewModel.State.Names[0]).IsEqualTo("演示药品甲");
        await Assert.That(composition.MedicineSearch.ViewModel.State.CompletedSelections).IsEqualTo(1);
        await Assert.That(composition.MedicineSearch.ViewModel.State.IsBusy).IsFalse();
    }

    /// <summary>生成的检索命令读取同名草稿，选择命令只接收控件传入的点击项。</summary>
    [Test]
    public async Task GeneratedCommandsSeparateDraftAndControlPayloadAsync()
    {
        using GeneratedMviContainer container = new();
        await using MedicineSearchComposition composition = await container.CreateMedicineSearchCompositionAsync();
        MedicineSearchViewModel model = composition.MedicineSearch.ViewModel;

        model.Text = "甲";
        await model.SearchCommand.ExecuteAsync(null);
        await Assert.That(model.State.Results.Length).IsEqualTo(1);

        model.Text = "乙";
        await model.ChooseCommand.ExecuteAsync("演示药品甲");

        await Assert.That(model.State.CompletedSelections).IsEqualTo(1);
        await Assert.That(model.State.Results.Length).IsEqualTo(1);
        await Assert.That(model.Text).IsEqualTo("乙");
    }
}
