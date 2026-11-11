using MiKiNuo.Mvi.Runtime.MVI.Mediator;
using TUnit.Assertions;
using MiKiNuo.Mvi.Abstractions.MVI.Mediator;
using TUnit.Core;
namespace MiKiNuo.Mvi.Tests;
/// <summary>
/// 经组合范围验证中介者请求路由行为。
/// </summary>
public sealed class MviMediatorTests
{
    /// <summary>
    /// 验证注册处理器后可按请求类型路由并返回响应。
    /// </summary>
    [Test]
    public async Task SendAsync_Should_RouteToRegisteredHandlerAsync()
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint source = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint target = scope.CreateEndpoint(Guid.NewGuid());
        scope.Register<PingRequest, PongResponse>(target.InstanceId, new PingHandler().HandleAsync);
        scope.Bind<PingRequest>(source.InstanceId, target.InstanceId);
        PongResponse response = await source.SendAsync<PongResponse>(new PingRequest("hello"));
        await Assert.That(response.Message).IsEqualTo("pong:hello");
    }
    /// <summary>
    /// 验证委托注册可用。
    /// </summary>
    [Test]
    public async Task SendAsync_Should_SupportDelegateRegistrationAsync()
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint source = scope.CreateEndpoint(Guid.NewGuid());
        using MviMediatorEndpoint target = scope.CreateEndpoint(Guid.NewGuid());
        scope.Register<PingRequest, PongResponse>(target.InstanceId,
            (request, _) => ValueTask.FromResult(new PongResponse("direct:" + request.Message)));
        scope.Bind<PingRequest>(source.InstanceId, target.InstanceId);
        PongResponse response = await source.SendAsync<PongResponse>(new PingRequest("x"));
        await Assert.That(response.Message).IsEqualTo("direct:x");
    }
    /// <summary>
    /// 验证未绑定请求类型抛出路由未找到异常。
    /// </summary>
    [Test]
    public async Task SendAsync_Should_Throw_WhenRouteNotRegisteredAsync()
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint source = scope.CreateEndpoint(Guid.NewGuid());
        await Assert.That(async () =>
            await source.SendAsync<PongResponse>(new PingRequest("x")))
            .Throws<MviMediatorRouteNotFoundException>();
    }
    /// <summary>
    /// 验证同一目标请求类型重复注册立即失败。
    /// </summary>
    [Test]
    public async Task Register_Should_Throw_WhenRouteDuplicatedAsync()
    {
        using MviCompositionScope scope = new();
        using MviMediatorEndpoint target = scope.CreateEndpoint(Guid.NewGuid());
        scope.Register<PingRequest, PongResponse>(target.InstanceId, new PingHandler().HandleAsync);
        await Assert.That(() => scope.Register<PingRequest, PongResponse>(target.InstanceId, new PingHandler().HandleAsync))
            .Throws<InvalidOperationException>();
    }
    /// <summary>
    /// 表示测试用 Ping 请求。
    /// </summary>
    /// <param name="Message">消息内容。</param>
    private sealed record PingRequest(string Message) : IMviRequest<PongResponse>;
    /// <summary>
    /// 表示测试用 Pong 响应。
    /// </summary>
    /// <param name="Message">消息内容。</param>
    private sealed record PongResponse(string Message);
    /// <summary>
    /// 表示测试用 Ping 处理器。
    /// </summary>
    private sealed class PingHandler : IMviRequestHandler<PingRequest, PongResponse>
    {
        /// <summary>
        /// 处理 Ping 请求。
        /// </summary>
        /// <param name="request">请求对象。</param>
        /// <param name="cancellationToken">取消标记。</param>
        /// <returns>Pong 响应。</returns>
        public async ValueTask<PongResponse> HandleAsync(
            PingRequest request,
            CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            return new PongResponse("pong:" + request.Message);
        }
    }
}