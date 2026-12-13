using MiKiNuo.Mvi.Runtime.MVI.Composition;
using MiKiNuo.Mvi.Abstractions.DI;
using MiKiNuo.Mvi.Samples.Avalonia.Composition;
using MiKiNuo.Mvi.Samples.Avalonia.Features.Auth;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using MiKiNuo.Mvi.Samples.Avalonia.Features.CompositionDemo;
using R3;
using TUnit.Assertions;
using TUnit.Core;

namespace MiKiNuo.Mvi.Tests;

/// <summary>
/// 表示 [MviComponent] 生成容器的生命周期与装配回归测试。
/// </summary>
public sealed class DiContainerLifetimeTests
{
    /// <summary>检索实例缺少路由时只向所属应用报告。</summary>
    [Test] public async Task ApplicationOwnsItsErrorStreamAsync()
    {
        using var app = new GeneratedMviContainer();
        using var other = new GeneratedMviContainer();
        List<MviError> reports = [];
        bool ended = false, otherEnded = false;
        using var subscription = app.Errors.Subscribe(reports.Add, _ => ended = true);
        using var isolated = other.Errors.Subscribe(reports.Add, _ => otherEnded = true);
        await using var workspace = await app.CreatePrescriptionWorkspaceComponentAsync();
        await workspace.Children.OfType<IMviComponent<MedicationDetailsViewModel>>().Single().DisposeAsync();
        var search = workspace.Children.OfType<IMviComponent<MedicineSearchViewModel>>().Single();
        search.ViewModel.Text = "甲";
        await search.ViewModel.SearchCommand.ExecuteAsync(null);
        await using (search)
        {
            var failure = await TestCheck.ThrowsAsync<Exception>(() => search.ViewModel.ChooseCommand.ExecuteAsync("演示药品甲").AsTask());
            var report = reports.Single();
            await Assert.That(report.Exception).IsSameReferenceAs(failure);
            await Assert.That(report.InstanceId).IsEqualTo(search.Id);
            await Assert.That(report.ComponentType).IsEqualTo(typeof(MedicineSearchViewModel));
            await Assert.That(report.IntentType).IsEqualTo(typeof(MedicineSearchIntent.Choose));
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

        await using var composition = await container.CreateAppShellComponentAsync();
        var ids = composition.Children.Select(child => child.Id).Append(composition.Id);
        await Assert.That(ids.Distinct().Count()).IsEqualTo(5);
    }

    /// <summary>
    /// 验证实例工厂每次创建独立的 Feature 实例。
    /// </summary>
    [Test]
    public async Task InstanceFactory_Should_CreateIndependentInstancesAsync()
    {
        using GeneratedMviContainer container = new();
        await using var first = await container.CreateAppShellComponentAsync();
        await using var second = await container.CreateAppShellComponentAsync();

        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(ReferenceEquals(first.ViewModel, second.ViewModel)).IsFalse();
        await Assert.That(first.Id).IsNotEqualTo(second.Id);

        await Assert.That(first.Children[0].Id).IsNotEqualTo(second.Children[0].Id);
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
