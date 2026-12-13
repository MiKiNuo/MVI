using System;
using System.Collections.Generic;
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
/// <summary>版本化明细事实。</summary>
/// <param name="Name">已加入明细的演示名称。</param>
/// <param name="Version">本次明细提交对应的递增版本。</param>
/// <param name="Source">提交明细的实例。</param>
public sealed record MedicineAdded(string Name, long Version, Guid Source) : IMviNotification;
/// <summary>父组件自己的摘要，不持有子组件状态。</summary>
/// <param name="LastMedicine">最近一次接纳的演示名称；尚未接纳时为空。</param>
/// <param name="Version">摘要已接纳的最新明细版本；初始为零。</param>
public sealed record PrescriptionWorkspaceState(string? LastMedicine = null, long Version = 0) : IMviState
{
    internal ImmutableDictionary<Guid, long> Versions { get; init; } = ImmutableDictionary<Guid, long>.Empty;
    /// <summary>获取初始状态。</summary>
    public static PrescriptionWorkspaceState Initial { get; } = new();
}
/// <summary>更新摘要的内部转换。</summary>
/// <param name="Change">用于更新父组件摘要的版本化明细事实。</param>
public sealed record PrescriptionWorkspaceMutation(MedicineAdded Change) : IMviMutation<PrescriptionWorkspaceState>;
/// <summary>只接受比当前更新的摘要版本。</summary>
public sealed partial class PrescriptionWorkspaceReducer : MviReducerBase<PrescriptionWorkspaceState>
{
    [MviReduce]
    private static PrescriptionWorkspaceState Update(PrescriptionWorkspaceState state, PrescriptionWorkspaceMutation change)
    {
        var fact = change.Change;
        if (fact.Version <= state.Versions.GetValueOrDefault(fact.Source)) return state;
        return new(fact.Name, fact.Version) { Versions = state.Versions.SetItem(fact.Source, fact.Version) };
    }
}
/// <summary>通过范围内通知接纳本地摘要更新。</summary>
public sealed partial class PrescriptionWorkspaceHandler : MviIntentHandler<PrescriptionWorkspaceState, MedicineAdded>
{
    [MviRouteHandler]
    private static void Update(MedicineAdded notification, IIntentContext<PrescriptionWorkspaceState> context)
    {
        context.Reduce(new PrescriptionWorkspaceMutation(notification));
    }
}
