using MiKiNuo.Mvi.Runtime.MVI.Composition;
using MiKiNuo.Mvi.Samples.Avalonia.Composition;
using MiKiNuo.Mvi.Samples.Avalonia.Features.CompositionDemo;
using TUnit.Assertions;
using TUnit.Core;
using R3;
using MiKiNuo.Mvi.Runtime.MVI.Mediator;
using MiKiNuo.Mvi.Runtime.MVI.Middleware;
using MiKiNuo.Mvi.Runtime.MVI.Store;

namespace MiKiNuo.Mvi.Tests;

/// <summary>从生成组件树验证完整组合的业务行为及隔离。</summary>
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
        await Assert.That(facts[0]).IsEqualTo(new MedicineAdded("甲", 1, details.InstanceId));
        await Assert.That(facts[1]).IsEqualTo(new MedicineAdded("乙", 2, details.InstanceId));
        await using var summary = new MviStore<PrescriptionWorkspaceState, MedicineAdded>(new(), new PrescriptionWorkspaceHandler(), new PrescriptionWorkspaceReducer());
        await summary.DispatchAsync(facts[1]);
        await summary.DispatchAsync(new MedicineAdded("丙", 1, Guid.NewGuid()));
        await summary.DispatchAsync(facts[0]);
        await Assert.That(summary.CurrentState.LastMedicine).IsEqualTo("丙");
    }

    /// <summary>两次点击分别携带目标和数量，第二次必须排队。</summary>
    [Test] public async Task QueueSelectionsAcrossTargetsAsync()
    {
        using MviCompositionScope scope = new();
        using var source = scope.CreateEndpoint(Guid.NewGuid());
        using var first = scope.CreateEndpoint(Guid.NewGuid());
        using var second = scope.CreateEndpoint(Guid.NewGuid());
        var gate = TestCheck.Signal();
        List<int> quantities = [];
        scope.Register<SubmitMedicine, MedicineSelectionResult>(first.InstanceId, async (request, token) =>
        {
            await gate.Task.WaitAsync(token);
            quantities.Add(request.Quantity);
            return new(true, null);
        });
        scope.Register<SubmitMedicine, MedicineSelectionResult>(second.InstanceId, (request, _) =>
        {
            quantities.Add(request.Quantity);
            return ValueTask.FromResult(new MedicineSelectionResult(true, null));
        });
        await using var search = new MviStore<MedicineSearchState, MedicineSearchIntent>(new(), new MedicineSearchHandler(source), new MedicineSearchReducer());
        await search.DispatchAsync(new MedicineSearchIntent.Search(""));
        var one = search.DispatchAsync(new MedicineSearchIntent.Choose("演示药品甲", 2, first.InstanceId));
        var two = search.DispatchAsync(new MedicineSearchIntent.Choose("演示药品乙", 5, second.InstanceId));
        gate.SetResult();
        await one;
        await two;
        await Assert.That(string.Join(",", quantities)).IsEqualTo("2,5");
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
        await using var workspace = await container.CreatePrescriptionWorkspaceComponentAsync();
        var search = MedicineSearch(workspace);
        await search.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Search("甲"));
        await search.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品甲"));
        await search.GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品甲"));
        await Assert.That(search.State.CompletedSelections).IsEqualTo(1);
        await Assert.That(search.State.Error).IsEqualTo("药品已添加。");
        await Assert.That(MedicationDetails(workspace).State.Names.Length).IsEqualTo(1);
    }

    /// <summary>两个处方的检索和明细互不影响。</summary>
    [Test]
    public async Task WorkspacesStayIndependentAsync()
    {
        using GeneratedMviContainer container = new();
        await using var first = await container.CreatePrescriptionWorkspaceComponentAsync();
        await using var second = await container.CreatePrescriptionWorkspaceComponentAsync();

        await MedicineSearch(first).GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Search("乙"));
        await MedicineSearch(first).GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品乙"));

        await Assert.That(MedicationDetails(first).State.Names.Length).IsEqualTo(1);
        await Assert.That(MedicationDetails(second).State.Names.Length).IsEqualTo(0);
        await Assert.That(MedicineSearch(second).State.CompletedSelections).IsEqualTo(0);
    }

    /// <summary>父 MVI 通过范围通知取得摘要，不直接订阅子状态。</summary>
    [Test]
    public async Task ParentReceivesLocalSummaryNotificationAsync()
    {
        using GeneratedMviContainer container = new();
        await using var composition = await container.CreatePrescriptionWorkspaceComponentAsync();
        TaskCompletionSource received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        composition.ViewModel.PropertyChanged += (_, _) =>
        {
            if (composition.ViewModel.State.LastMedicine == "演示药品甲") received.TrySetResult();
        };

        await MedicineSearch(composition).GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Search("甲"));
        await MedicineSearch(composition).GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品甲"));

        await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>检索选择经中介者完成明细更新并明确回流。</summary>
    [Test]
    public async Task SelectionUpdatesDetailsAsync()
    {
        using GeneratedMviContainer container = new();
        await using var composition = await container.CreatePrescriptionWorkspaceComponentAsync();

        await MedicineSearch(composition).GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Search("甲"));
        await Assert.That(MedicineSearch(composition).State.Results.Length).IsEqualTo(1);
        await MedicineSearch(composition).GetIntentDispatcher().DispatchAsync(new MedicineSearchIntent.Choose("演示药品甲"));

        await Assert.That(MedicationDetails(composition).State.Names[0]).IsEqualTo("演示药品甲");
        await Assert.That(MedicineSearch(composition).State.CompletedSelections).IsEqualTo(1);
        await Assert.That(MedicineSearch(composition).State.IsBusy).IsFalse();
    }

    /// <summary>生成的检索命令读取同名草稿，选择命令只接收控件传入的点击项。</summary>
    [Test]
    public async Task GeneratedCommandsSeparateDraftAndControlPayloadAsync()
    {
        using GeneratedMviContainer container = new();
        await using var composition = await container.CreatePrescriptionWorkspaceComponentAsync();
        MedicineSearchViewModel model = MedicineSearch(composition);

        model.Text = "甲";
        await model.SearchCommand.ExecuteAsync(null);
        await Assert.That(model.State.Results.Length).IsEqualTo(1);

        model.Text = "乙";
        await model.ChooseCommand.ExecuteAsync("演示药品甲");

        await Assert.That(model.State.CompletedSelections).IsEqualTo(1);
        await Assert.That(model.State.Results.Length).IsEqualTo(1);
        await Assert.That(model.Text).IsEqualTo("乙");
    }
    private static MedicineSearchViewModel MedicineSearch(IMviComponent workspace) =>
        workspace.Children.OfType<IMviComponent<MedicineSearchViewModel>>().Single().ViewModel;
    private static MedicationDetailsViewModel MedicationDetails(IMviComponent workspace) =>
        workspace.Children.OfType<IMviComponent<MedicationDetailsViewModel>>().Single().ViewModel;
}
