using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using MiKiNuo.Mvi.Binding.Command;
using MiKiNuo.Mvi.Platforms.Avalonia.Views;
using MiKiNuo.Mvi.Platforms.Avalonia.Events;
using MiKiNuo.Mvi.Samples.Avalonia.Composition;
using MiKiNuo.Mvi.Samples.Avalonia.Features.Login;
using MiKiNuo.Mvi.Samples.Avalonia.Features.CompositionDemo;
using MiKiNuo.Mvi.Samples.Avalonia.Features.Shell;
using MiKiNuo.Mvi.Runtime.MVI.Composition;
using MiKiNuo.Mvi.Binding.Slot;
using Avalonia.LogicalTree;
using TUnit.Assertions;
using TUnit.Core;
namespace MiKiNuo.Mvi.Tests;
/// <summary>使用真实 Headless 控件和路由事件验证绑定生命周期。</summary>
[NotInParallel("AvaloniaHeadless")]
public sealed class AvaloniaBindingTests
{
    /// <summary>明细提示随当前视图生效，重挂只恢复列表。</summary>
    [Test]
    public async Task DetailsEffectsFollowMountedViewAsync()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));
        using GeneratedMviContainer container = new();
        await using var first = await container.CreatePrescriptionWorkspaceComponentAsync();
        await using var second = await container.CreatePrescriptionWorkspaceComponentAsync();
        bool result = await session.Dispatch(async () =>
        {
            MedicationDetailsView view = new();
            Window window = new() { Content = view };
            window.Show();
            try
            {
                var original = first.Children.OfType<IMviComponent<MedicationDetailsViewModel>>().Single().ViewModel;
                var current = second.Children.OfType<IMviComponent<MedicationDetailsViewModel>>().Single().ViewModel;
                view.Bind(original, container);
                var prompt = view.GetLogicalDescendants().OfType<TextBlock>().First();
                var list = view.GetLogicalDescendants().OfType<ListBox>().Single();
                int changes = 0;
                prompt.PropertyChanged += (_, change) => { if (change.Property == TextBlock.TextProperty && prompt.Text != null) changes++; };
                await original.GetIntentDispatcher().DispatchAsync(new SubmitMedicine("甲"));
                if (prompt.Text != "已添加：甲") return false;
                view.Bind(current, container);
                await original.GetIntentDispatcher().DispatchAsync(new SubmitMedicine("乙"));
                window.Content = null;
                await current.GetIntentDispatcher().DispatchAsync(new SubmitMedicine("丙"));
                window.Content = view;
                if (prompt.Text != null || list.ItemCount != 1) return false;
                await current.GetIntentDispatcher().DispatchAsync(new SubmitMedicine("丁"));
                return changes == 2 && prompt.Text == "已添加：丁" && list.ItemCount == 2;
            }
            finally { window.Close(); }
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        await Assert.That(result).IsTrue();
    }
    /// <summary>真实登录布局重挂后仍显示树中草稿，回车与按钮使用同一个业务命令。</summary>
    [Test]
    public async Task LoginSlotRestoresDraftAsync()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));
        var root = new SampleCompositionRoot(new MiKiNuo.Mvi.Platforms.Avalonia.Threading.AvaloniaMviUiDispatcher());
        using var container = root.Container;
        await using var tree = await root.CreateAsync();
        var login = tree.Children.OfType<IMviComponent<LoginViewModel>>().Single().ViewModel;
        bool result = await session.Dispatch(() =>
        {
            AppShellView shell = new();
            shell.BindComponent(tree, container, root);
            Window window = new() { Content = shell };
            window.Show();
            try
            {
                var name = shell.GetLogicalDescendants().OfType<TextBox>().First();
                name.Text = "tester";
                window.Content = null;
                if (MviEvents.GetEnterCommand(name) is not null) return false;
                window.Content = shell;
                var controls = shell.GetLogicalDescendants().ToArray();
                return controls.OfType<LoginView>().Single().DataContext == login
                    && controls.OfType<TextBox>().First().Text == "tester"
                    && controls.OfType<TextBox>().All(box => MviEvents.GetEnterCommand(box) == login.SubmitCommand)
                    && controls.OfType<Button>().Single(button => Equals(button.Content, "提交")).Command == login.SubmitCommand;
            }
            finally { window.Close(); }
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        await Assert.That(result).IsTrue();
    }

    /// <summary>实际 Enter 事件、换绑、卸载、重挂载均只使用当前命令。</summary>
    [Test] public async Task EnterCommandUsesCurrentBindingAsync()
    {
        await using HeadlessUnitTestSession session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));
        bool result = await session.Dispatch(() =>
        {
            TextBox box = new(); Window window = new() { Content = box }; window.Show();
            int first = 0, second = 0;
            using MviAsyncCommand a = new(static () => true, (_, _) => { first++; return ValueTask.FromResult(MviExecutionResult.Completed); });
            using MviAsyncCommand b = new(static () => true, (_, _) => { second++; return ValueTask.FromResult(MviExecutionResult.Completed); });
            try
            {
                MviEvents.SetEnterCommand(box, a); Enter(box);
                MviEvents.SetEnterCommand(box, b); MviEvents.SetEnterCommand(box, b); Enter(box);
                box.AcceptsReturn = true; Enter(box); box.AcceptsReturn = false;
                box.IsEnabled = false; Enter(box); box.IsEnabled = true;
                window.Content = null; Enter(box); window.Content = box; Enter(box);
                MviEvents.SetEnterCommand(box, null); Enter(box);
                return first == 1 && second == 2;
            }
            finally { window.Close(); }
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        await Assert.That(result).IsTrue();
    }
    /// <summary>安装失败时进入未绑定状态，保留原始和清理异常。</summary>
    [Test] public async Task FailedViewBindingCleansEverythingAsync()
    {
        await using HeadlessUnitTestSession session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));
        bool result = await session.Dispatch(() =>
        {
            UserControl view = new(); Window window = new() { Content = view }; window.Show();
            int cleanup = 0;
            using AvaloniaViewBinding<object> binding = new(view, (_, resources, _) =>
            {
                resources.Add(() => cleanup++);
                resources.Add(() => throw new InvalidOperationException("cleanup"));
                throw new InvalidOperationException("install");
            });
            try
            {
                try { binding.Bind(new object(), new GeneratedMviContainer()); return false; }
                catch (AggregateException error)
                { return cleanup == 1 && error.Flatten().InnerExceptions.Count == 2 && view.DataContext is null && binding.ViewModel is null; }
            }
            finally { window.Close(); }
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        await Assert.That(result).IsTrue();
    }
    private static void Enter(TextBox box) => box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
}
/// <summary>Headless 专属空应用，不启动真实联网示例窗口。</summary>
public sealed class HeadlessTestApp : Application { }
