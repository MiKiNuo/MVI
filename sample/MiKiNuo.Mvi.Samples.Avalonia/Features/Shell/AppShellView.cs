using Avalonia.Controls;
using Avalonia;
using Avalonia.Data.Converters;
using MiKiNuo.Mvi.Binding.Disposables;
using MiKiNuo.Mvi.Binding.Slot;
using MiKiNuo.Mvi.Platforms.Avalonia.Slot;
using MiKiNuo.Mvi.Platforms.Avalonia.Views;

namespace MiKiNuo.Mvi.Samples.Avalonia.Features.Shell;

/// <summary>只将当前页面的槽位接入可视树。</summary>
public sealed partial class AppShellView : MviAvaloniaView<AppShellViewModel>
{
    [MviSlot(typeof(Login.LoginViewModel))] private readonly MviSlotHost _login = new();
    [MviSlot(typeof(Register.RegisterViewModel))] private readonly MviSlotHost _register = new();
    [MviSlot(typeof(ResetPassword.ResetPasswordViewModel))] private readonly MviSlotHost _reset = new();
    [MviSlot(typeof(Home.HomeViewModel))] private readonly MviSlotHost _home = new();

    /// <inheritdoc/>
    protected override void OnBind(AppShellViewModel viewModel, MviDisposableBag bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        bindings.Add(this.Bind(ContentProperty, new global::Avalonia.Data.Binding("State.CurrentPage")
        {
            Converter = new FuncValueConverter<ShellPage, Control>(page => page switch
            {
                ShellPage.Login => _login,
                ShellPage.Register => _register,
                ShellPage.ResetPassword => _reset,
                ShellPage.Home => _home,
                _ => throw new ArgumentOutOfRangeException(nameof(page))
            })
        }));
    }
}
