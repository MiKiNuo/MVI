namespace MiKiNuo.Mvi.Samples.Avalonia.Features.Home;
/// <summary>大厅输入。</summary>
public abstract record HomeIntent : IMviIntent
{
    /// <summary>离开大厅。</summary>
    public sealed record Logout : HomeIntent;
}
