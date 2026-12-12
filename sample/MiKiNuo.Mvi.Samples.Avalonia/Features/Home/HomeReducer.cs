namespace MiKiNuo.Mvi.Samples.Avalonia.Features.Home;
/// <summary>大厅的纯状态转换。</summary>
public sealed partial class HomeReducer : MviReducerBase<HomeState>
{
    [MviReduce]
    private static HomeState Change(HomeMutation change) => new(change.DisplayName);
}
