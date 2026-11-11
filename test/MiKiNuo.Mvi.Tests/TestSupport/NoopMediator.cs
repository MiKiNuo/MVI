using System.Threading;
using System.Threading.Tasks;
using MiKiNuo.Mvi.Runtime.MVI.Mediator;
using MiKiNuo.Mvi.Abstractions.MVI.Mediator;

namespace MiKiNuo.Mvi.Tests.TestSupport;

/// <summary>
/// 表示空操作中介者测试桩，所有请求返回默认响应。
/// </summary>
internal sealed class NoopMediator : IMviMediator
{
    /// <summary>
    /// 始终返回 TResponse 默认实例；不派发任何请求。
    /// </summary>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="request">请求对象（忽略）。</param>
    /// <param name="cancellationToken">取消标记（忽略）。</param>
    /// <returns>默认响应实例。</returns>
    public ValueTask<TResponse> SendAsync<TResponse>(
        IMviRequest<TResponse> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<TResponse>(default(TResponse)!);
    }

    /// <summary>
    /// 不投递任何通知，返回空接纳报告。
    /// </summary>
    /// <typeparam name="TNotification">通知类型。</typeparam>
    /// <param name="notification">通知对象（忽略）。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>空投递报告。</returns>
    public ValueTask<MviNotificationReport> PublishAsync<TNotification>(
        TNotification notification,
        CancellationToken cancellationToken = default)
        where TNotification : IMviNotification
    {
        ArgumentNullException.ThrowIfNull(notification);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new MviNotificationReport(Array.Empty<MviNotificationDelivery>()));
    }
}
