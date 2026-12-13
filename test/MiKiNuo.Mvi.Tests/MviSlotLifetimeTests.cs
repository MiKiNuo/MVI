using MiKiNuo.Mvi.Generators.SourceGeneration;
using TUnit.Assertions;
using TUnit.Core;

namespace MiKiNuo.Mvi.Tests;

/// <summary>运行两个平台生成的绑定，只有原生控件使用替身。</summary>
public sealed class MviSlotLifetimeTests
{
    /// <summary>两个位置借用同一直接子组件，卸载不释放业务实例或移除装饰节点。</summary>
    [Test]
    public async Task SlotsBorrowExistingChildAsync()
    {
        await Assert.That(await GeneratorTestHost.RunGeneratorProbeAsync<MviCompositeSlotBindingGenerator>("""
            using System;
            using System.Threading.Tasks;
            using MiKiNuo.Mvi.Binding.Views;
            using MiKiNuo.Mvi.Binding.Slot;
            using MiKiNuo.Mvi.Binding.Disposables;
            using MiKiNuo.Mvi.Binding.ViewRegistry;
            using MiKiNuo.Mvi.Runtime.DI;
            using MiKiNuo.Mvi.Runtime.MVI.Composition;
            using MiKiNuo.Mvi.Abstractions.DI;
            public class Parent { }
            public class Child { }
            public abstract class Host<T> : IMviView<T> where T : class
            {
                private MviDisposableBag bag = new();
                public void Bind(T model, IMviResolver resolver)
                {
                    Unbind();
                    bag = new();
                    OnBindSlots(model, bag, resolver);
                }
                public void Unbind() => bag.Dispose();
                protected abstract void OnBindSlots(T model, MviDisposableBag bindings, IMviResolver resolver);
            }
            namespace MiKiNuo.Mvi.Platforms.Avalonia.Views { public abstract class MviAvaloniaView<TViewModel> : Host<TViewModel> where TViewModel : class { } }
            namespace MiKiNuo.Mvi.Platforms.Godot.Binding { public abstract class GodotMviControlView<TViewModel> : Host<TViewModel> where TViewModel : class { } }
            namespace Godot
            {
                public class Node
                {
                    public Node? Owner;
                    public bool Queued;
                    public Node? GetParent() => Owner;
                    public void AddChild(Node child) => child.Owner = this;
                    public void RemoveChild(Node child) => child.Owner = null;
                    public bool IsQueuedForDeletion() => Queued;
                    public void QueueFree() => Queued = true;
                }
                public static class GodotObject { public static bool IsInstanceValid(Node node) => true; }
            }
            public partial class Desktop : MiKiNuo.Mvi.Platforms.Avalonia.Views.MviAvaloniaView<Parent>
            {
                [MviSlot(typeof(Child))] public Panel Slot = new();
                public class Panel { public object? Content { get; set; } }
            }
            public partial class Scene : MiKiNuo.Mvi.Platforms.Godot.Binding.GodotMviControlView<Parent>
            {
                [MviSlot(typeof(Child))] public Godot.Node Slot = new();
            }
            public class ChildView : Godot.Node, IMviView<Child>
            {
                public Child? Model;
                public void Bind(Child model, IMviResolver resolver) => Model = model;
                public void Unbind() => Model = null;
            }
            public class InstanceProbe : IMviResolver, IMviViewRegistry
            {
                public ChildView? Last;
                public object CreateView(object model) => Last = new();
                public T Resolve<T>() where T : notnull => (T)(object)this;
                public T CreateWith<T>(params object[] args) where T : notnull => throw new NotSupportedException();
                public object Resolve(Type type) => throw new NotSupportedException();
                public IMviScope CreateScope() => throw new NotSupportedException();
                public static async Task<bool> Run()
                {
                    await using var root = new MviFeatureInstance<Parent>(Guid.NewGuid(), new(), []);
                    var child = new MviFeatureInstance<Child>(Guid.NewGuid(), new(), []);
                    await root.Own(child);
                    var registry = new InstanceProbe();
                    var desktop = new Desktop();
                    desktop.BindComponent(root, registry);
                    var first = (ChildView)desktop.Slot.Content!;
                    if (first.Model != child.ViewModel) return false;
                    desktop.Unbind();
                    if (first.Model != null || desktop.Slot.Content != null) return false;
                    var scene = new Scene();
                    var decoration = new Godot.Node();
                    scene.Slot.AddChild(decoration);
                    scene.BindComponent(root, registry);
                    var second = registry.Last!;
                    if (second.Owner != scene.Slot || second.Model != child.ViewModel) return false;
                    scene.Unbind();
                    return second.Queued && second.Owner == null && second.Model == null && decoration.Owner == scene.Slot && !child.IsClosed;
                }
            }
            """, GeneratorTestHost.FrameworkReferences)).IsTrue();
    }
}
