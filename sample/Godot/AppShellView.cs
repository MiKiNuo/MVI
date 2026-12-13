using Godot;
using MiKiNuo.Mvi.Binding.Slot;
using MiKiNuo.Mvi.Platforms.Godot.Binding;
using MiKiNuo.Mvi.Samples.Avalonia.Features.Login;
using MiKiNuo.Mvi.Samples.Avalonia.Features.Shell;

namespace MiKiNuo.Mvi.Samples.Godot;

/// <summary>登录场景的展示位置，绑定根组件时挂载已有登录实例。</summary>
public partial class AppShellView : GodotMviControlView<AppShellViewModel>
{
    [MviSlot(typeof(LoginViewModel))] private readonly Control _login = new();

    /// <summary>初始化场景容器。</summary>
    public AppShellView() => AddChild(_login);
}
