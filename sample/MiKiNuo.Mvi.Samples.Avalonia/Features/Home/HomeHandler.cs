using MiKiNuo.Mvi.Samples.Avalonia.Features.Shell;
namespace MiKiNuo.Mvi.Samples.Avalonia.Features.Home;
/// <summary>处理大厅意图，并通过原有中介契约请求导航。</summary>
/// <param name="mediator">范围内中介者。</param>
public sealed partial class HomeHandler(IMviMediator mediator) : MviIntentHandler<HomeState, HomeIntent>
{
    [MviRouteHandler]
    private static void Show(HomeEnteredNotification intent, IIntentContext<HomeState> context)
    { context.Reduce(new HomeMutation(intent.DisplayName)); }
    [MviHandle(Concurrency = MviConcurrency.Drop)]
    private async ValueTask Logout(HomeIntent.Logout intent, IIntentContext<HomeState> context, CancellationToken token)
    { context.Reduce(new HomeMutation(string.Empty)); await mediator.SendAsync(new NavigateToPageRequest(ShellPage.Login), token); }
}
