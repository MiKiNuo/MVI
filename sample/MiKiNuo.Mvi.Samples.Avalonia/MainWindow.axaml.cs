using R3;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using MiKiNuo.Mvi.Binding.Slot;
using MiKiNuo.Mvi.Runtime.MVI.Composition;
using MiKiNuo.Mvi.Platforms.Avalonia.Threading;
using MiKiNuo.Mvi.Samples.Avalonia.Composition;
using MiKiNuo.Mvi.Samples.Avalonia.Features.Shell;
namespace MiKiNuo.Mvi.Samples.Avalonia;
/// <summary>单一应用窗口，缓存页面 View 并在关闭前等待组合释放。</summary>
public sealed partial class MainWindow : Window
{
    private readonly SampleCompositionRoot _root = new(new AvaloniaMviUiDispatcher());
    private IMviComponent<AppShellViewModel>? _composition;
    private ContentControl _content = null!;
    private bool _closing;
    private bool _closed;
    /// <summary>加载窗口并连接平台生命周期。</summary>
    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        _root.Container.Errors.Subscribe(error => System.Diagnostics.Trace.TraceError(
            $"{error.ComponentType?.Name} {error.Source} {error.Exception.GetType().Name} secondary={error.IsSecondary}"));
        _content = this.FindControl<ContentControl>("RootContent") ?? throw new InvalidOperationException("缺少 RootContent。");
        Opened += InitializeAsync;
        Closing += CloseAsync;
    }
    private async void InitializeAsync(object? sender, EventArgs args)
    {
        try
        {
            _composition = await _root.CreateAsync();
            if (_closing) { await _composition.DisposeAsync(); return; }
            AppShellView shell = new();
            shell.BindComponent(_composition, _root.Container, _root);
            _content.Content = shell;
        }
        catch (Exception exception) { _content.Content = new TextBlock { Text = "初始化失败：" + exception.Message, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap }; }
    }
    private async void CloseAsync(object? sender, WindowClosingEventArgs args)
    {
        if (_closed) return;
        args.Cancel = true;
        if (_closing) return;
        _closing = true; _content.Content = null;
        try
        {
            if (_composition is not null)
            {
                await _composition.DisposeAsync();
            }
        }
        catch (Exception exception) { System.Diagnostics.Trace.TraceError(exception.ToString()); }
        finally { _root.Container.Dispose(); _closed = true; Close(); }
    }
}
