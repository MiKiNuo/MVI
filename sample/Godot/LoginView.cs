using Godot;
using MiKiNuo.Mvi.Binding.Disposables;
using MiKiNuo.Mvi.Platforms.Godot.Binding;
using MiKiNuo.Mvi.Samples.Avalonia.Features.Login;

namespace MiKiNuo.Mvi.Samples.Godot;

/// <summary>场景提供 UserName、Password、Submit 三个子节点。</summary>
public partial class LoginView : GodotMviControlView<LoginViewModel>
{
    /// <inheritdoc/>
    protected override void OnBind(LoginViewModel model, MviDisposableBag bindings)
    {
        System.ArgumentNullException.ThrowIfNull(model);
        GetNode<LineEdit>("Password").Secret = true;
        BindLineEdit(GetNode<LineEdit>("UserName"), model, nameof(model.UserName),
            () => model.UserName, value => model.UserName = value, model.SubmitCommand, bindings);
        BindLineEdit(GetNode<LineEdit>("Password"), model, nameof(model.Password),
            () => model.Password, value => model.Password = value, model.SubmitCommand, bindings);
        BindButton(GetNode<Button>("Submit"), model.SubmitCommand, bindings);
    }
}
