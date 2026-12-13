using System.Collections.Immutable;
using MiKiNuo.Mvi.Abstractions.DI;
using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.Mediator;
using MiKiNuo.Mvi.Abstractions.MVI.Mutation;
using MiKiNuo.Mvi.Abstractions.MVI.Reducer;
using MiKiNuo.Mvi.Abstractions.MVI.State;
using MiKiNuo.Mvi.Runtime.MVI.Intent;
using MiKiNuo.Mvi.Runtime.MVI.Mediator;
using MiKiNuo.Mvi.Runtime.MVI.Reducer;
namespace MiKiNuo.Mvi.Samples.Avalonia.Features.CompositionDemo;
/// <summary>不可变的已选明细。</summary>
public sealed record MedicationDetailsState : IMviState
{
    /// <summary>获取已选择名称。</summary>
    public ImmutableArray<string> Names { get; init; } = [];
    /// <summary>获取各明细提交时的数量。</summary>
    public ImmutableDictionary<string, int> Quantities { get; init; } = ImmutableDictionary<string, int>.Empty;
    /// <summary>获取初始状态。</summary>
    public static MedicationDetailsState Initial { get; } = new();
}
/// <summary>新增名称的内部状态转换。</summary>
/// <param name="Name">本次追加到明细列表的名称。</param>
/// <param name="Quantity">本次追加数量。</param>
public sealed record MedicationDetailsMutation(string Name, int Quantity) : IMviMutation<MedicationDetailsState>;
/// <summary>纯粹更新不可变明细列表。</summary>
public sealed partial class MedicationDetailsReducer : MviReducerBase<MedicationDetailsState>
{
    [MviReduce]
    private static MedicationDetailsState Add(MedicationDetailsState state, MedicationDetailsMutation change)
        => state with { Names = state.Names.Add(change.Name), Quantities = state.Quantities.Add(change.Name, change.Quantity) };
}
/// <summary>直接处理明细请求，不读取其他组件 Store。</summary>
public sealed partial class MedicationDetailsHandler(MviMediatorEndpoint endpoint) : MviIntentHandler<MedicationDetailsState, SubmitMedicine>
{
    [MviRouteHandler(Concurrency = MviConcurrency.Sequential)]
    private async ValueTask<MedicineSelectionResult> AddAsync(SubmitMedicine request, IIntentContext<MedicationDetailsState> context, CancellationToken token)
    {
        if (context.State.Names.Contains(request.Name)) return new(false, "药品已添加。");
        if (request.Quantity <= 0) return new(false, "数量必须为正数。");
        context.Reduce(new MedicationDetailsMutation(request.Name, request.Quantity));
        MedicineAdded added = new(request.Name, context.State.Names.Length, endpoint.InstanceId);
        var report = await endpoint.PublishAsync(added, token).ConfigureAwait(false);
        context.Emit(added);
        return new(true, report.Deliveries.Any(static delivery => delivery.Status != MviNotificationDeliveryStatus.Accepted)
            ? "明细已更新，但摘要未全部接纳；请重新查询摘要。" : null);
    }
}
