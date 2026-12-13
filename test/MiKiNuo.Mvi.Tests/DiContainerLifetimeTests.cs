using MiKiNuo.Mvi.Abstractions.DI;
using MiKiNuo.Mvi.Samples.Avalonia.Composition;
using MiKiNuo.Mvi.Samples.Avalonia.Features.Auth;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using MiKiNuo.Mvi.Samples.Avalonia.Features.Login;
using R3;
using TUnit.Assertions;
using TUnit.Core;

namespace MiKiNuo.Mvi.Tests;

/// <summary>
/// 表示 [MviFeature]/[MviComposition] 生成容器的生命周期与装配回归测试。
/// </summary>
public sealed class DiContainerLifetimeTests
{
    /// <summary>独立登录实例缺少路由时只向所属应用报告。</summary>
    [Test] public async Task ApplicationOwnsItsErrorStreamAsync()
    {
        using var app = new GeneratedMviContainer();
        using var other = new GeneratedMviContainer();
        List<MviError> reports = [];
        bool ended = false, otherEnded = false;
        using var subscription = app.Errors.Subscribe(reports.Add, _ => ended = true);
        using var isolated = other.Errors.Subscribe(reports.Add, _ => otherEnded = true);
        using var scope = new MiKiNuo.Mvi.Runtime.MVI.Mediator.MviCompositionScope();
        await using (var login = await app.CreateLoginInstanceAsync(scope.CreateEndpoint(Guid.NewGuid())))
        {
            var failure = await TestCheck.ThrowsAsync<Exception>(() => login.ViewModel.GoRegisterCommand.ExecuteAsync(null).AsTask());
            var report = reports.Single();
            await Assert.That(report.Exception).IsSameReferenceAs(failure);
            await Assert.That(report.InstanceId).IsEqualTo(login.Id);
            await Assert.That(report.ComponentType).IsEqualTo(typeof(LoginViewModel));
            await Assert.That(report.IntentType).IsEqualTo(typeof(LoginIntent.GoRegister));
            await Assert.That(report.Source).IsEqualTo("Handler");
        }
        await Assert.That(ended).IsFalse();
        app.Dispose();
        await Assert.That(ended).IsTrue();
        await Assert.That(otherEnded).IsFalse();
    }
    /// <summary>
    /// 验证容器可解析 [DiService] 注册的作用域服务。
    /// </summary>
    [Test]
    public async Task Container_Should_ResolveScopedServiceAsync()
    {
        using GeneratedMviContainer container = new();

        using var scope = container.CreateScope();
        IAuthService first = scope.Resolve<IAuthService>();
        IAuthService second = scope.Resolve<IAuthService>();

        await Assert.That(ReferenceEquals(first, second)).IsTrue();
        await Assert.That(first).IsTypeOf<HttpAuthService>();
    }

    /// <summary>
    /// 验证组合构建器一次创建全部成员实例，实例身份互不重复。
    /// </summary>
    [Test]
    public async Task Composition_Should_AssembleAllMemberInstancesAsync()
    {
        using GeneratedMviContainer container = new();

        AppComposition composition = await container.CreateAppCompositionAsync();

        await Assert.That(composition.AppShell).IsNotNull();
        await Assert.That(composition.Login).IsNotNull();
        await Assert.That(composition.Register).IsNotNull();
        await Assert.That(composition.ResetPassword).IsNotNull();
        await Assert.That(composition.Home).IsNotNull();

        Guid[] ids =
        [
            composition.AppShell.Id,
            composition.Login.Id,
            composition.Register.Id,
            composition.ResetPassword.Id,
            composition.Home.Id,
        ];
        await Assert.That(ids.Distinct().Count()).IsEqualTo(5);

        await composition.DisposeAsync();
    }

    /// <summary>
    /// 验证实例工厂每次创建独立的 Feature 实例。
    /// </summary>
    [Test]
    public async Task InstanceFactory_Should_CreateIndependentInstancesAsync()
    {
        using GeneratedMviContainer container = new();
        using MiKiNuo.Mvi.Runtime.MVI.Mediator.MviCompositionScope scope = new();

        MiKiNuo.Mvi.Runtime.MVI.Composition.MviFeatureInstance<MiKiNuo.Mvi.Samples.Avalonia.Features.Login.LoginViewModel> first =
            await container.CreateLoginInstanceAsync(scope.CreateEndpoint(Guid.NewGuid()));
        MiKiNuo.Mvi.Runtime.MVI.Composition.MviFeatureInstance<MiKiNuo.Mvi.Samples.Avalonia.Features.Login.LoginViewModel> second =
            await container.CreateLoginInstanceAsync(scope.CreateEndpoint(Guid.NewGuid()));

        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(ReferenceEquals(first.ViewModel, second.ViewModel)).IsFalse();
        await Assert.That(first.Id).IsNotEqualTo(second.Id);

        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    /// <summary>
    /// 验证容器暴露服务描述集合。
    /// </summary>
    [Test]
    public async Task Container_Should_ExposeServiceDescriptorsAsync()
    {
        using GeneratedMviContainer container = new();

        await Assert.That(
            container.ServiceDescriptors.Any(
                static descriptor => descriptor.ServiceType == typeof(IAuthService)
                    && descriptor.Lifetime == ServiceLifetime.Scoped)).IsTrue();
    }
}
