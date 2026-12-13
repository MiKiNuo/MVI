using Avalonia.Controls;
using Avalonia.Data;
using MiKiNuo.Mvi.Binding.Disposables;
using MiKiNuo.Mvi.Platforms.Avalonia.Views;

namespace MiKiNuo.Mvi.Samples.Avalonia.Features.CompositionDemo;

/// <summary>明细列表从状态恢复，滚动和提示只响应本次新增。</summary>
public sealed class MedicationDetailsView : MviAvaloniaView<MedicationDetailsViewModel>
{
    private readonly TextBlock _prompt = new();
    private readonly ListBox _items = new();

    /// <summary>声明列表与提示布局。</summary>
    public MedicationDetailsView()
    {
        DockPanel.SetDock(_prompt, Dock.Top);
        _items.Bind(ItemsControl.ItemsSourceProperty, new ReflectionBinding("State.Names"));
        Content = new DockPanel { Children = { _prompt, _items } };
    }

    /// <summary>声明当前绑定的两个独立行为。</summary>
    protected override void OnBind(MedicationDetailsViewModel viewModel, MviDisposableBag bindings)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(bindings);
        viewModel.BindEffect<MedicineAdded>(bindings, added => _items.ScrollIntoView(checked((int)added.Version - 1)));
        viewModel.BindEffect<MedicineAdded>(bindings, added => _prompt.Text = $"已添加：{added.Name}");
        bindings.Add(() => _prompt.Text = null);
    }
}
