using MiKiNuo.Mvi.Generators.SourceGeneration;
using TUnit.Assertions;
using TUnit.Core;
namespace MiKiNuo.Mvi.Tests;
/// <summary>多生成器协作必须得到可编译且行为正确的单一对象图。</summary>
public sealed class GeneratedFeatureTests
{
    /// <summary>可选参数重载不能改变已选定的输入构造函数。</summary>
    [Test] public async Task ExplicitInputsUseSelectedConstructorAsync()
    {
        string source = FeatureSource.Replace("record TestIntent(string Text, string Password) : IMviIntent;", """
            record TestIntent(string Text, string Password, bool Exact = true) : IMviIntent
            {
                public TestIntent(object text, string password) : this("selected", password, false) { }
            }
            """) + """
            public static class InstanceProbe
            {
                public static async Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    await using var instance = await container.CreateTestComponentAsync();
                    instance.ViewModel.Text = "other";
                    await instance.ViewModel.SubmitCommand.ExecuteAsync(null);
                    return instance.ViewModel.State.Text == "selected:";
                }
            }
            """;
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(source)).IsTrue();
    }

    /// <summary>默认及自定义构造均返回已就绪绑定。</summary>
    [Test]
    [Arguments("")]
    [Arguments("public TestViewModel(MiKiNuo.Mvi.Runtime.MVI.Store.IMviStore<TestState, TestIntent> store) : base(store) { Text = \"ready\"; InitializeBindings(); }")]
    [Arguments("public TestViewModel(MiKiNuo.Mvi.Runtime.MVI.Store.IMviStore<TestState, TestIntent> store) : this(store, true) { } private TestViewModel(MiKiNuo.Mvi.Runtime.MVI.Store.IMviStore<TestState, TestIntent> store, bool initialize) : base(store) { InitializeBindings(); }")]
    public async Task ConstructorsReturnReadyBindingsAsync(string constructor)
    {
        string source = FeatureSource.Replace("[MviBind] public partial string Text", constructor + "\n[MviBind] public partial string Text") + """
            public static class InstanceProbe
            {
                public static async System.Threading.Tasks.Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    await using var composition = await container.CreateTestComponentAsync();
                    composition.ViewModel.VerifyBindingsInitialized();
                    return composition.ViewModel.SubmitCommand != null;
                }
            }
            """;
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(source)).IsTrue();
    }

    /// <summary>首次同步投影能够读取已安装命令。</summary>
    [Test]
    public async Task InitialSynchronousProjectionCanReadInstalledCommandAsync()
    {
        string source = FeatureSource.Replace("[MviBind] public partial string Text", """
            public bool Observed;
            public TestViewModel(MiKiNuo.Mvi.Runtime.MVI.Store.IMviStore<TestState, TestIntent> store) : base(store)
            {
                PropertyChanged += (_, _) =>
                {
                    if (SubmitCommand == null) throw new Exception("missing command");
                    try { VerifyBindingsInitialized(); }
                    catch (InvalidOperationException) { Observed = true; }
                };
                InitializeBindings();
            }
            [MviBind] public partial string Text
            """) + """
            public static class InstanceProbe
            {
                public static async System.Threading.Tasks.Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    await using var composition = await container.CreateTestComponentAsync();
                    composition.ViewModel.VerifyBindingsInitialized();
                    return composition.ViewModel.Observed;
                }
            }
            """;
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(source)).IsTrue();
    }

    /// <summary>遗漏初始化时命令与工厂明确失败并回滚。</summary>
    [Test]
    public async Task MissingInitializationFailsGetterAndFactoryAndRollsBackAsync()
    {
        string source = FeatureSource.Replace("[MviBind] public partial string Text", """
            public static bool GetterRejected, Disposed;
            public TestViewModel(MiKiNuo.Mvi.Runtime.MVI.Store.IMviStore<TestState, TestIntent> store) : base(store)
            {
                try { _ = SubmitCommand; }
                catch (InvalidOperationException e) { GetterRejected = e.Message.Contains("InitializeBindings"); }
            }
            protected override void OnDispose() { Disposed = true; }
            [MviBind] public partial string Text
            """) + """
            public static class InstanceProbe
            {
                public static async System.Threading.Tasks.Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    try { await container.CreateTestComponentAsync(); return false; }
                    catch (System.InvalidOperationException e)
                    {
                        return e.Message.Contains("InitializeBindings") && FeatureTest.TestViewModel.GetterRejected
                            && FeatureTest.TestViewModel.Disposed;
                    }
                }
            }
            """;
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(source)).IsTrue();
    }

    internal const string FeatureSource = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using MiKiNuo.Mvi.Abstractions.DI;
        using MiKiNuo.Mvi.Abstractions.MVI.Binding;
        using MiKiNuo.Mvi.Abstractions.MVI.Intent;
        using MiKiNuo.Mvi.Abstractions.MVI.Mutation;
        using MiKiNuo.Mvi.Abstractions.MVI.Reducer;
        using MiKiNuo.Mvi.Abstractions.MVI.State;
        using MiKiNuo.Mvi.Binding.Command;
        using MiKiNuo.Mvi.Binding.ViewModel;
        using MiKiNuo.Mvi.Runtime.MVI.Intent;
        using MiKiNuo.Mvi.Runtime.MVI.Reducer;
        namespace FeatureTest
        {
            public sealed record TestState(string Text = "", int Count = 0) : IMviState
            { public static TestState Initial { get; } = new(); }
            public sealed record TestIntent(string Text, string Password) : IMviIntent;
            public sealed record TestMutation(string Text) : IMviMutation<TestState>;
            public sealed partial class TestReducer : MviReducerBase<TestState>
            {
                [MviReduce]
                private static TestState Apply(TestState state, TestMutation mutation)
                    => state with { Text = mutation.Text, Count = state.Count + 1 };
            }
            public sealed partial class TestHandler : MviIntentHandler<TestState, TestIntent>
            {
                [MviHandle]
                private static ValueTask SubmitAsync(TestIntent intent, IIntentContext<TestState> context, CancellationToken token)
                { context.Reduce(new TestMutation(intent.Text + ":" + intent.Password)); return ValueTask.CompletedTask; }
            }
            [MviComponent]
            public sealed partial class TestViewModel : MviViewModelBase<TestState, TestIntent>
            {
                [MviBind] public partial string Text { get; set; }
                [MviBind(Sensitive = true)] public partial string Password { get; set; }
                [MviCommand(typeof(TestIntent), nameof(Text), nameof(Password))]
                public partial IMviAsyncCommand SubmitCommand { get; }
            }
        }
        """;
    /// <summary>所有新契约和构造函数在同一编译轮次成立。</summary>
    [Test] public async Task FrameworkGeneratorsCompileTogetherAsync()
    {
        var (_, errors) = GeneratorTestHost.CompileFramework(FeatureSource);
        await Assert.That(string.Join("\n", errors)).IsEqualTo("");
    }
    /// <summary>真实生成的两个实例身份与状态相互隔离，快照在清理之前完成。</summary>
    [Test] public async Task GeneratedCompositionRunsWithoutForwardingMethodsAsync()
    {
        string source = FeatureSource + """
            public static class InstanceProbe
            {
                public static async System.Threading.Tasks.Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    await using var first = await container.CreateTestComponentAsync();
                    await using var second = await container.CreateTestComponentAsync();
                    first.ViewModel.Text = "alpha";
                    first.ViewModel.Password = "captured";
                    await first.ViewModel.SubmitCommand.ExecuteAsync(null);
                    return first.ViewModel.State.Text == "alpha:captured"
                        && first.ViewModel.Password == ""
                        && second.ViewModel.State.Count == 0
                        && first.Id != second.Id;
                }
            }
            """;
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(source)).IsTrue();
    }
    /// <summary>不同命名空间下同名 ViewModel 不发生 hintName 冲突。</summary>
    [Test] public async Task SameSimpleTypeNamesHaveDistinctGeneratedFilesAsync()
    {
        string source = FeatureSource + """
            namespace Other
            {
                public sealed partial class TestViewModel : MiKiNuo.Mvi.Binding.ViewModel.MviViewModelBase<FeatureTest.TestState, FeatureTest.TestIntent>
                { [MiKiNuo.Mvi.Abstractions.MVI.Binding.MviBind] public partial string Draft { get; set; } }
            }
            """;
        // 单独验证 ViewModel：两个默认 ViewModel 对同一 Feature 本就应由 DI 报歧义。
        var (result, success) = GeneratorTestHost.RunGeneratorAndCompile<MviViewModelGenerator>(source
            .Replace("[MviComponent]", "")
            .Replace("public sealed partial class TestHandler : MviIntentHandler<TestState, TestIntent>", "public abstract partial class TestHandler : MviIntentHandler<TestState, TestIntent>")
            .Replace("public sealed partial class TestReducer : MviReducerBase<TestState>", "public abstract partial class TestReducer : MviReducerBase<TestState>"), GeneratorTestHost.FrameworkReferences);
        await Assert.That(result.GeneratedTrees.Length).IsEqualTo(2);
        await Assert.That(success).IsTrue();
    }
    /// <summary>纯 Reducer 不能用实例方法捕获服务依赖。</summary>
    [Test] public async Task InstanceReducerMethodProducesDiagnosticAsync()
    {
        var (_, errors) = GeneratorTestHost.CompileFramework(FeatureSource.Replace("private static TestState Apply", "private TestState Apply"));
        await Assert.That(errors.Any(error => error.Id == "MVI0201")).IsTrue();
    }
    /// <summary>不存在的输入参数在声明处报错。</summary>
    [Test] public async Task MissingInputPropertyProducesDiagnosticAsync()
    {
        var (_, errors) = GeneratorTestHost.CompileFramework(FeatureSource.Replace("nameof(Text), nameof(Password)", "\"Missing\", nameof(Password)"));
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>敏感状态投影被拒绝，不能悄悄把密码放入可观察状态。</summary>
    [Test] public async Task SensitiveStateProjectionProducesDiagnosticAsync()
    {
        var (_, errors) = GeneratorTestHost.CompileFramework(FeatureSource.Replace("[MviBind] public partial string Text { get; set; }", "[MviBind(Sensitive = true)] public partial string Text { get; }"));
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>声明状态来源的可写属性必须具有输入 Intent。</summary>
    [Test] public async Task WritableStateWithoutIntentIsRejectedAsync()
    {
        var (_, errors) = GeneratorTestHost.CompileFramework(FeatureSource.Replace("[MviBind] public partial string Text", "[MviBind(nameof(TestState.Text))] public partial string Text"));
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>省略来源时按同名同类型草稿自动构造，并沿用敏感清理规则。</summary>
    [Test] public async Task OmittedSourcesDeriveFromSameNamedDraftsAsync()
    {
        string source = FeatureSource.Replace("[MviCommand(typeof(TestIntent), nameof(Text), nameof(Password))]", "[MviCommand(typeof(TestIntent))]") + """
            public static class InstanceProbe
            {
                public static async System.Threading.Tasks.Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    await using var composition = await container.CreateTestComponentAsync();
                    composition.ViewModel.Text = "alpha";
                    composition.ViewModel.Password = "captured";
                    await composition.ViewModel.SubmitCommand.ExecuteAsync(null);
                    return composition.ViewModel.State.Text == "alpha:captured"
                        && composition.ViewModel.Password == "";
                }
            }
            """;
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(source)).IsTrue();
    }
    /// <summary>显式空输入不能隐式读取密码。</summary>
    [Test] public async Task EmptyInputsNeverReadDraftsAsync()
    {
        string source = FeatureSource.Replace("nameof(Text), nameof(Password)", "new string[0]");
        var (_, errors) = GeneratorTestHost.CompileFramework(source);
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>参数类型必须完全一致，不使用隐式转换。</summary>
    [Test] public async Task ImplicitConversionIsNotAutoMatchedAsync()
    {
        string source = FeatureSource
            .Replace("public sealed record TestIntent(string Text, string Password) : IMviIntent;", "public sealed record TestIntent(string Text, object Password) : IMviIntent;")
            .Replace("[MviCommand(typeof(TestIntent), nameof(Text), nameof(Password))]", "[MviCommand(typeof(TestIntent))]");
        var (_, errors) = GeneratorTestHost.CompileFramework(source);
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>参数名区分大小写，不按属性顺序猜测。</summary>
    [Test] public async Task CaseMismatchIsNotAutoMatchedAsync()
    {
        string source = FeatureSource
            .Replace("public sealed record TestIntent(string Text, string Password) : IMviIntent;", "public sealed record TestIntent(string text, string Password) : IMviIntent;")
            .Replace("intent.Text + \":\" + intent.Password", "intent.text + \":\" + intent.Password")
            .Replace("[MviCommand(typeof(TestIntent), nameof(Text), nameof(Password))]", "[MviCommand(typeof(TestIntent))]");
        var (_, errors) = GeneratorTestHost.CompileFramework(source);
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>存在多个完全匹配的公开构造时报错。</summary>
    [Test] public async Task MultipleMatchingConstructorsAreRejectedAsync()
    {
        string source = FeatureSource
            .Replace("public sealed record TestIntent(string Text, string Password) : IMviIntent;",
                "public sealed record TestIntent(string Text, string Password) : IMviIntent { public TestIntent(string Password, string Text) : this(Text, Password) { } }")
            .Replace("[MviCommand(typeof(TestIntent), nameof(Text), nameof(Password))]", "[MviCommand(typeof(TestIntent))]");
        var (_, errors) = GeneratorTestHost.CompileFramework(source);
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>省略来源且没有同名草稿时报错，不回退到控件传参。</summary>
    [Test] public async Task OmittedSourcesWithoutDraftMatchAreRejectedAsync()
    {
        string source = FeatureSource
            .Replace("public sealed record TestIntent(string Text, string Password) : IMviIntent;", "public sealed record TestIntent(string Keyword, string Password) : IMviIntent;")
            .Replace("intent.Text + \":\" + intent.Password", "intent.Keyword + \":\" + intent.Password")
            .Replace("[MviCommand(typeof(TestIntent), nameof(Text), nameof(Password))]", "[MviCommand(typeof(TestIntent))]");
        var (_, errors) = GeneratorTestHost.CompileFramework(source);
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>显式 PayloadType 优先，新增同名草稿不改变控件传入的值。</summary>
    [Test] public async Task ExplicitPayloadIgnoresSameNamedDraftAsync()
    {
        string source = FeatureSource
            .Replace("public sealed record TestIntent(string Text, string Password) : IMviIntent;", "public sealed record TestIntent(string Text) : IMviIntent;")
            .Replace("context.Reduce(new TestMutation(intent.Text + \":\" + intent.Password));", "context.Reduce(new TestMutation(intent.Text));")
            .Replace("[MviCommand(typeof(TestIntent), nameof(Text), nameof(Password))]", "[MviCommand(typeof(TestIntent), PayloadType = typeof(string))]") + """
            public static class InstanceProbe
            {
                public static async System.Threading.Tasks.Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    await using var composition = await container.CreateTestComponentAsync();
                    composition.ViewModel.Text = "draft";
                    await composition.ViewModel.SubmitCommand.ExecuteAsync("clicked");
                    return composition.ViewModel.State.Text == "clicked" && composition.ViewModel.Text == "draft";
                }
            }
            """;
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(source)).IsTrue();
    }
    /// <summary>显式空来源不能回退到同名草稿。</summary>
    [Test]
    [Arguments("PayloadType = null")]
    [Arguments("null")]
    public async Task NullCommandSourceCannotFallBackToDraftsAsync(string declaration)
    {
        string source = FeatureSource.Replace("nameof(Text), nameof(Password)", declaration);
        var (_, errors) = GeneratorTestHost.CompileFramework(source);
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }

    /// <summary>控件参数不能与属性列表混用。</summary>
    [Test] public async Task InputsAndPayloadCannotMixAsync()
    {
        string source = FeatureSource.Replace("[MviCommand(typeof(TestIntent), nameof(Text), nameof(Password))]", "[MviCommand(typeof(TestIntent), nameof(Text), nameof(Password), PayloadType = typeof(string))]");
        var (_, errors) = GeneratorTestHost.CompileFramework(source);
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>状态投影不会被自动匹配，必须显式指定。</summary>
    [Test] public async Task StateProjectionIsNotAutoMatchedAsync()
    {
        string source = FeatureSource
            .Replace("[MviBind] public partial string Text { get; set; }", "[MviBind(nameof(TestState.Text))] public partial string Text { get; }")
            .Replace("[MviCommand(typeof(TestIntent), nameof(Text), nameof(Password))]", "[MviCommand(typeof(TestIntent))]");
        var (_, errors) = GeneratorTestHost.CompileFramework(source);
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>展示计算属性不会被自动匹配，必须显式指定。</summary>
    [Test] public async Task ComputedPropertyIsNotAutoMatchedAsync()
    {
        string source = FeatureSource
            .Replace("public sealed record TestIntent(string Text, string Password) : IMviIntent;", "public sealed record TestIntent(string Text, string Display) : IMviIntent;")
            .Replace("intent.Text + \":\" + intent.Password", "intent.Text + \":\" + intent.Display")
            .Replace("[MviBind(Sensitive = true)] public partial string Password { get; set; }", "[MviBind(Sensitive = true)] public partial string Password { get; set; }\n                public string Display => Password;")
            .Replace("[MviCommand(typeof(TestIntent), nameof(Text), nameof(Password))]", "[MviCommand(typeof(TestIntent))]");
        var (_, errors) = GeneratorTestHost.CompileFramework(source);
        await Assert.That(errors.Any(error => error.Id == "MVI0200")).IsTrue();
    }
    /// <summary>同一 Feature 有两个 Reducer 时必须拒绝而不是按扫描顺序选择。</summary>
    [Test] public async Task AmbiguousReducerIsRejectedAsync()
    {
        string source = FeatureSource + """
            namespace FeatureTest
            {
                public sealed class OtherReducer : MiKiNuo.Mvi.Runtime.MVI.Reducer.MviReducerBase<TestState>
                { public override TestState Reduce(TestState state, MiKiNuo.Mvi.Abstractions.MVI.Mutation.IMviMutation<TestState> mutation) => state; }
            }
            """;
        var (_, errors) = GeneratorTestHost.CompileFramework(source);
        await Assert.That(errors.Any(error => error.Id == "MVI0202")).IsTrue();
    }
}
