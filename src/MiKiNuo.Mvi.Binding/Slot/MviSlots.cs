using System.Linq;
using MiKiNuo.Mvi.Abstractions.DI;
using MiKiNuo.Mvi.Binding.Disposables;
using MiKiNuo.Mvi.Binding.ViewRegistry;
using MiKiNuo.Mvi.Binding.Views;
using MiKiNuo.Mvi.Runtime.DI;
using MiKiNuo.Mvi.Runtime.MVI.Composition;

namespace MiKiNuo.Mvi.Binding.Slot;

/// <summary>随 View 绑定传递当前组件，不把子模型暴露给父模型。</summary>
public static class MviSlots
{
    /// <summary>绑定组件树中的一个节点。视图注册表默认由服务解析器提供。</summary>
    public static void BindComponent<TModel>(this IMviView<TModel> view, IMviComponent<TModel> component,
        IMviResolver resolver, IMviViewRegistry? registry = null) where TModel : class
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(resolver);
        ObjectDisposedException.ThrowIf(component.IsClosed, component);
        view.Bind(component.ViewModel, new Context(component, resolver, registry));
    }

    /// <summary>供生成的槽位在平台绑定期间挂载子视图，解绑时仅移除该视图。</summary>
    public static void Mount<TChild>(IMviResolver resolver, MviDisposableBag bindings,
        Action<object> attach, Action<object> detach) where TChild : class
    {
        ArgumentNullException.ThrowIfNull(bindings);
        ArgumentNullException.ThrowIfNull(attach);
        ArgumentNullException.ThrowIfNull(detach);
        if (resolver is not Context context)
            throw new InvalidOperationException("含槽位的 View 必须使用 BindComponent 绑定组件实例。");
        ObjectDisposedException.ThrowIf(context.Parent.IsClosed, context.Parent);
        var child = context.Parent.Children.OfType<IMviComponent<TChild>>().Single(node => !node.IsClosed);
        var registry = context.Registry ?? context.Resolve<IMviViewRegistry>();
        var view = (IMviView<TChild>)registry.CreateView(child.ViewModel);
        bindings.Add(() =>
        {
            try { view.Unbind(); }
            finally { detach(view); }
        });
        view.BindComponent(child, context.Services, registry);
        attach(view);
    }

    private sealed record Context(IMviComponent Parent, IMviResolver Services, IMviViewRegistry? Registry) : IMviResolver
    {
        public TService Resolve<TService>() where TService : notnull => Services.Resolve<TService>();
        public object Resolve(Type serviceType) => Services.Resolve(serviceType);
        public TService CreateWith<TService>(params object[] args) where TService : notnull => Services.CreateWith<TService>(args);
        public IMviScope CreateScope() => Services.CreateScope();
    }
}
