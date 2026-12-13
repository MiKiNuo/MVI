# MiKiNuo.Mvi

基于 .NET 10、R3、Source Generator 和编译期 DI 的组合式 MVI 框架，提供 Avalonia 与 Godot 平台适配。

## V2 设计目标

让开发者专注业务。新人照着一个小示例就能写出第一个组件，接手已有代码时也能看出操作从哪里发起、业务规则在哪里、谁能改变状态。

- **少写重复代码。** 框架生成能唯一推导的绑定和分发代码，业务规则和状态转换由开发者显式编写。
- **按需扩展。** 常见场景有清晰的默认写法。特殊需求可以局部扩展，不要求其他组件增加配置或理解扩展机制。
- **让职责边界清楚可查。** 框架对能可靠识别的越界写法给出编译诊断，指出问题和正确的代码位置。不把复杂性从一个组件转移到另一个层或工具类。

## 第一个组件：登录

创建 .NET 10 控制台项目 `LoginDemo`，引用同版本的 `MiKiNuo.Mvi.Binding`，将以下代码放入 `Program.cs`。示例只演示输入和提交，不连接认证服务；真实应用应在 Handler 中等待认证结果。

```csharp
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

using var app = new LoginDemo.Composition.GeneratedMviContainer();
await using var login = await app.CreateLoginComponentAsync();
var model = login.ViewModel;
model.UserName = "alice";
model.Password = "demo";
var result = await model.SubmitCommand.ExecuteAsync(null);
Console.WriteLine($"{result}: {model.State.Message}, 密码长度 {model.Password.Length}");

public sealed record LoginState(string Message) : IMviState
{
    public static LoginState Initial { get; } = new("");
}
public sealed record Submit(string UserName, string Password) : IMviIntent
{
    public override string ToString() => nameof(Submit);
}
public sealed record Notice(string Message) : IMviMutation<LoginState>;

public sealed partial class LoginHandler : MviIntentHandler<LoginState, Submit>
{
    [MviHandle(Concurrency = MviConcurrency.Drop)]
    private static void Login(Submit input, IIntentContext<LoginState> context) =>
        context.Reduce(new Notice(input.UserName.Length > 0 && input.Password.Length > 0
            ? "已提交" : "请输入用户名和密码"));
}
public sealed partial class LoginReducer : MviReducerBase<LoginState>
{
    [MviReduce] private static LoginState Show(Notice notice) => new(notice.Message);
}
[MviComponent]
public sealed partial class LoginViewModel : MviViewModelBase<LoginState, Submit>
{
    [MviBind] public partial string UserName { get; set; }
    [MviBind(Sensitive = true)] public partial string Password { get; set; }
    [MviCommand(typeof(Submit))] public partial IMviAsyncCommand SubmitCommand { get; }
}
```

运行应输出 `Completed: 已提交, 密码长度 0`。改为空密码仍会完成处理，但提示输入不完整。需要页面导航或多实例时再看[组件组合](#组件组合与平台生命周期)。

## 迁移清单（破坏性变更）

- `[MviHandle]`、`[MviReduce]` 从方法参数推导消息类型。命令从同名同类型草稿取值；控件传参改为 `PayloadType = typeof(string)` 等显式声明，不能混用属性列表。
- 默认 `Parallel`，防重必须在处理方法上指定 `Drop`，跨命令互斥使用相同 `Group`。敏感草稿在接纳后清空。
- `ExecuteAsync`、`DispatchAsync` 的接口、实现和委托都改为 `ValueTask<MviExecutionResult>`。不要把 `Completed` 当业务成功；`ICommand.Execute` 仍为 `void`，`TryPost` 只表示接纳。
- 删除旧错误事件订阅，改用 `app.Errors.Subscribe(...)`；独立调用方可共享由自己释放的 `MviErrorStream`。
- 删除 `[MviFeature]`、`[MviComposition]` 清单和槽位工厂。界面组件在 ViewModel、无界面组件在 Handler 上标记 `[MviComponent]`。父组件列出子类型，使用 `Create…ComponentAsync()` 创建根，槽位只挂载已有实例。没有兼容转发。

## NuGet 发布

推送 `v*.*.*` tag 后，GitHub Actions 自动构建、串行测试、打包并发布 NuGet。版本以 tag 去掉单个 `v` 前缀为准，例如 `v2.0.0` 发布 `2.0.0`，`v2.0.0-preview.4` 发布 `2.0.0-preview.4`。同次发布的六个包使用相同版本，发布前会验证包内容、符号、哈希和独立消费者。

仓库 Actions secret 沿用 `NUGET_API_KEY`，其 NuGet.org 权限需要覆盖 `eng/packages.json` 中的全部包名，包括新增的 Abstractions、Generators、Runtime、Binding 包。先提交并推送待发布代码，再创建并推送所需 tag：

```powershell
git tag v2.0.0-preview.4
git push origin v2.0.0-preview.4
```

Actions 中手动运行 **Publish NuGet** 时，填写不带 `v` 的版本；`publish_to_nuget` 默认关闭，只打包和上传产物。**Publish Preview NuGet** 保留手动预览入口，版本为 `0.0.0-<preview_suffix>.<yyyyMMdd>.<run_number>`，默认也只打包；勾选 `publish_to_nuget` 才发布。

每次成功打包都会上传对应版本的 `.nupkg`、`.snupkg`、`release-manifest.json` 和 `SHA256SUMS` artifact；失败日志单独上传。本地安装 Python 3.12 和 .NET 10 SDK 后，可运行相同打包验证：

```powershell
python tools/release.py pack --version 2.0.0-preview.4
```

产物位于 `artifacts/packages/<version>/`，本地打包不会发布到 NuGet.org。

## 当前架构

```text
View → ViewModel → Intent → Middleware → Handler → Service / Mediator
                                            ↓
                                         Mutation
                                            ↓
View ← ViewModel ← States ← State ← Store + Reducer
```

- **Intent** 捕获用户或组件输入；**Handler** 编排业务和异步外部调用。
- **Mutation** 描述本组件的状态变化；**Reducer** 只根据旧 State 和 Mutation 返回新 State，不执行 I/O，也不原地修改旧对象。
- **Store** 是业务状态提交入口；Handler 通过 `IIntentContext<TState>.Reduce` 或 `TryReduce` 提交 Mutation。
- **ViewModel** 负责状态投影、输入草稿和命令；**View** 负责平台绑定与展示。
- **Middleware** 包裹 Intent 处理，负责日志、校验等横切逻辑；**Mediator** 协调不同 Feature。

当前协议使用 `MviStore<TState, TIntent>`、`MviReducerBase<TState>` 和 `MviViewModelBase<TState, TIntent>`。不使用旧版三泛型 Store 或 EffectDispatcher 协议。

### View 开发约束

View 只声明布局、样式、属性绑定、事件与 Command 的对应关系、行为和子组件槽位。除平台必需的初始化及绑定接入外，不在 View 中手写事件处理方法，也不把交互逻辑拆到同一个 View 的其他 `partial` 文件中。

例如，Avalonia 登录页的回车键和提交按钮复用同一个命令，无需在 View 中处理 `KeyDown` 或 `Click`：

```xml
<TextBox Text="{Binding UserName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"
         mvi:MviEvents.EnterCommand="{Binding SubmitCommand}" />
<Button Content="提交" Command="{Binding SubmitCommand}" />
```

- **平台已有能力优先。** 能用原生属性、样式或命令绑定表达的交互，直接声明。焦点全选、拖拽预览等额外行为由平台内置或自定义的 UI Behavior 实现，即使只用在一个页面也不写回 View。
- **Behavior 只处理控件交互。** 可以保存拖拽起点等临时数据。向 ViewModel 提交输入只用绑定属性和 Command，不直接派发 Intent，不访问 Store、业务 Service、Mediator 或其他组件。Behavior 不加入组件树。
- **框架管理订阅。** 平台适配和自定义 Behavior 将清理动作交给本次绑定。框架在换绑、离树或解绑时清理旧订阅，重新挂载后恢复绑定。验收时确认一次操作只触发一次命令，旧 ViewModel 不再收到事件。

这些是组件开发和评审规则，不代表 V2 已提供所有平台行为或自动拦截全部违规写法。

### 一次性界面动作

重新打开页面仍应显示的内容用 State。已有业务状态的变化足以触发动作时，Behavior 只响应绑定后的变化，不把首次回填当成新事件。例如，添加药品后可根据 `CompletedSelections` 的增加全选搜索文本，无需再为同一动作发送 UI Effect。

无法从业务状态自然区分的临时动作使用 UI Effect。例如，连续两次保存成功都要显示提示，即使两次提交的业务数据相同。Handler 表达“保存成功”，View 声明行为绑定，Behavior 决定如何提示。View 和 ViewModel 不手写消费回调。

同一个 UI Effect 可以触发多个 Behavior，每个有效绑定响应一次。框架先完成对应的 State 投影，再交付信号；状态未变化时不等待新的通知。需要等待控件布局时，由平台 Behavior 处理。框架统一报告 UI 异常，单个行为失败不影响其他行为或已提交的业务结果。

UI Effect 仅在当前组件实例内生效。框架使用实例私有的 R3 事件流管理 UI 线程调度、订阅和释放，不缓存、不持久化、不回放。未挂载时错过的提示不补发。跨组件通信只走 Mediator，必须可靠保留的结果不能只通过 UI Effect 表达。

### ViewModel 开发约束

ViewModel 只描述界面能展示什么、能编辑什么、能发出哪些操作。优先用 `[MviBind]` 和 `[MviCommand]` 声明绑定。手写展示逻辑只允许只读计算属性和私有的纯展示辅助方法。构造、初始化和释放绑定不属于业务操作。

| 要写的代码 | 放在哪里 |
| --- | --- |
| 输入草稿、状态投影、命令声明、按钮可用条件 | ViewModel |
| 焦点、滚动、原生事件参数转换 | 平台原生能力、绑定适配或 UI Behavior |
| 提交校验、防重复提交、异步调用、通过 Mediator 协调组件 | Handler |
| 独立业务规则、网络或存储访问 | 由 Handler 调用的领域对象或 Service |
| 从已提交数据推导业务值、根据 Mutation 生成新状态 | 分别放在 State 的只读属性和 Reducer 中 |

例如，登录按钮可以根据草稿和忙碌状态决定是否可点。以下声明可替换 `LoginViewModel` 中原有的提交命令：

```csharp
public bool CanSubmit => !State.IsBusy && HasText(UserName) && HasText(Password);

private static bool HasText(string value) => !string.IsNullOrWhiteSpace(value);

[MviCommand(typeof(LoginIntent.Submit), nameof(UserName), nameof(Password),
    CanExecuteProperty = nameof(CanSubmit))]
public partial IMviAsyncCommand SubmitCommand { get; }
```

`CanSubmit` 只控制按钮可用性。即使其他入口绕过按钮，`LoginHandler` 也必须校验输入并防止重复提交。不要在 ViewModel 中另写 `SubmitAsync` 调用登录服务。

`[MviCommand]` 仍显式指定 Intent 类型。省略输入来源时，生成器只按名称大小写和类型完全一致的本地输入草稿匹配唯一公开构造函数，无匹配或多解时报 `MVI0200`。状态投影、展示计算属性必须用 `nameof(...)` 显式指定；控件传入的命令参数必须显式声明 `PayloadType`，且不能与属性列表同时使用。显式声明错误时不回退到其他来源。

**评审时逐项检查，任一项不满足就退回修改：**

- 展示计算只读取草稿、状态投影和显式参数。同样的输入得到同样的结果，重复读取不写数据、不发消息、不触发 I/O。
- ViewModel 不持有平台控件或其他组件实例，不直接调用业务 Service、Mediator 或其他组件，不修改 State 及其内部集合。
- 操作通过 Command 或可写状态绑定产生 Intent。不得把业务流程藏进 getter、私有方法、其他 `partial` 文件或静态工具类。`static` 本身不保证纯度，也不是展示辅助方法的必要条件。

V2 的 `MVI0200` 检查绑定声明，`MVI0021` 拦截部分可静态识别的跨 Store 访问，`MVI0034` 与 `MVI0035` 拦截可静态确定的业务调用和草稿或状态修改。通过编译不代表满足上述全部约束。

### Handler 开发约束

Handler 编排业务，Store 持有组件的业务状态。评审时检查三件事：

- **业务任务有明确的完成时间。** 使用 `await` 等待异步工作，或直接返回代表完整操作的任务。不要用 `async void` 或 `_ = LoginAsync(...)` 让登录在派发结束后继续运行。
- **上下文只用于本次调用。** 可以像 [LoginHandler](sample/MiKiNuo.Mvi.Samples.Avalonia/Features/Login/LoginHandler.cs) 那样把 `context` 传给 `NavigateAsync` 并返回其任务。不要把上下文存入实例或静态字段、属性。
- **字段不保存业务进度。** 忙碌状态、错误信息等放在 State。Handler 可以持有注入的 Service 和 Mediator、不可变配置、同步锁及资源管理对象，不能持有其他组件的 Store 或 ViewModel。

[ADR 0013](docs/adr/0013-handler-boundaries.md) 说明编译检查与人工评审的分工。`MVI0031`–`MVI0033` 拦截可静态确定的 `async void`、任务丢弃以及上下文或业务任务留存；辅助方法是否暗中启动未等待的操作仍由评审核对。

### Reducer 开发约束

每个 `[MviReduce]` 方法必须是静态同步方法，声明具体的 Mutation 并返回对应的 State；需要旧值时保留 State 参数。允许调用纯计算辅助方法，禁止依赖注入、异步操作、网络或数据库访问，也不得原地修改旧 State 及其内部对象。即使只给同名属性赋值，也由开发者显式编写转换规则。

不依赖旧值的方法可省略旧 State 参数，例如恢复初始状态。签名与示例见 [ADR 0023](docs/adr/0023-reducer-method-signatures.md)。

### 状态边界

业务状态由 Store 持有。`CurrentState` 提供最近提交的快照，`States` 是不暴露写入能力的 R3 `Observable<TState>`；新订阅者取得最近已发布状态。框架不深拷贝 State，调用方必须保证整个对象图不会被原地修改。

推荐使用只读 record、`init` 属性和 `System.Collections.Immutable` 集合，并由 Reducer 用 `with` 创建新值。`record` 本身不代表深度不可变：其中的 `List<T>`、数组和可变对象仍可能破坏历史快照。

分析器 **MVI0204** 对 State 公开 setter、可写字段及常见可变集合发出警告。该检查不证明任意对象图深度不可变，也不保证 Reducer 无副作用；只读集合接口背后的可变对象、自定义方法和嵌套对象仍需业务约束及测试。

样例中的 `UserName`、`Password` 是 ViewModel 本地输入草稿，并非 Store 业务状态。清空草稿不等于擦除托管内存中的字符串。需要可回放的逐键编辑时，应显式声明对应 Intent 和状态投影，不能直接修改 State。

### 并发、取消和释放

- Handler 可以并发执行；Reducer 提交在 Store 锁内串行完成。不能假设 Intent 的完成顺序等于派发顺序。
- 每层 Middleware 可以短路，或在本层执行期间调用一次 `nextStep()`。本层结束后再调用会被拒绝。Store 会等待已启动的续步退出，再释放派发名额。即使中间件只调用 `nextStep().AsTask()` 而未等待，也不会丢失下游异常。
- `TryReduce(guard, mutation)` 在同一个锁内判断当前状态并提交，适用于忙碌保护等原子检查。不要先读取 `context.State` 再假定后续提交仍基于同一版本。
- 锁不会跨越异步等待或观察者回调；状态按提交顺序发布，重入派发不会打乱该发布顺序。
- `DispatchAsync` 等待该 Handler 的完整工作，执行容量满时立即拒绝。`TryPost` 仅报告有界队列是否接纳；已接纳通知等待执行容量，不因直接派发暂时占满容量而被丢弃，业务失败通过 `Errors` 观察。
- Handler 返回后 Context 失效。调用方取消时仍允许 Handler 在 `finally` 中提交清理 Mutation；Store 停止后拒绝继续提交。
- `DisposeAsync` 停止准入、取消尚未执行的通知并等待在途工作真正结束。接纳不等于终态必达；Handler 不得等待同一 Store 的排队通知完成或等待自身 Store 释放。无法强制终止不响应取消的服务；宿主关闭时应异步等待，不在 UI 线程调用 `.Wait()` 或 `.Result`。

### Intent 并发策略

Handler 声明并发策略，框架负责调度。默认允许并发（`Parallel`）。重复登录可用 `Drop` 拒绝新操作，连续检索可用 `Latest` 取消旧操作并阻止过期结果提交，逐条添加明细可用 `Sequential` 按接纳顺序串行执行。

默认按 Intent 类型分别调度。需要互斥的不同操作可在同一组件实例内声明为一组。同组策略冲突时编译报错。框架不自动修改 `State.IsBusy`。示例和适用边界见 [ADR 0014](docs/adr/0014-intent-concurrency.md)。

生成的 Command 沿用 Handler 的策略，不在 ViewModel 重复配置。只有 `Drop` 在执行期间联动禁用同组命令。所有策略都保留显式的 `CanExecute` 条件。View 可绑定只读的 `SubmitCommand.IsRunning` 显示登录进度，不必为加载动画新增业务状态。

### 命令接纳与输入快照

所有并发策略都在提交时捕获输入。命令被接纳后才清空声明需要清理的草稿，不覆盖提交后的新输入。未接纳时保留草稿，接纳后业务失败不自动恢复密码。排队的 Intent 使用提交时的输入，Handler 执行时仍须依据当前业务状态判断操作是否允许。程序调用必须能区分未接纳与执行完成，见 [ADR 0016](docs/adr/0016-command-admission.md)。

`IMviAsyncCommand.ExecuteAsync` 和 `Store.DispatchAsync` 统一返回 `ValueTask<MviExecutionResult>`。`Completed` 表示处理流程正常完成，不保证业务成功。`CannotExecute` 表示命令条件不满足，`Dropped` 表示并发策略拒绝本次操作，`ShortCircuited` 表示中间件主动结束流程，Handler 未执行。取消和异常不转成枚举值。详见 [ADR 0017](docs/adr/0017-execution-result.md)。

### Middleware 开发约束

Middleware 负责日志、耗时统计、通用权限检查和通用参数校验。登录校验、处方规则等具体业务交给 Handler 或其调用的领域服务，并发策略由框架执行。

Middleware 通过只读的 `IMviMiddlewareContext<TState>` 读取当前状态，不能提交 Mutation。框架自动识别正常短路并返回 `ShortCircuited`，不要求中间件手写执行结果。详见 [ADR 0018](docs/adr/0018-middleware-boundaries.md)。

Middleware 可以观察下游异常，不能把失败改成正常完成或短路。非关键日志、统计故障可在中间件内部捕获并报告，未处理的自身异常正常传播。如果登录服务和后续日志记录都失败，调用方收到原始登录异常，框架另行报告日志异常。详见 [ADR 0019](docs/adr/0019-middleware-exceptions.md)。

### 绑定就绪与错误观察

没有自定义构造函数时，生成器负责初始化 ViewModel。自定义构造函数须在自身依赖和字段就绪后调用一次 `InitializeBindings()`；生成工厂返回前会调用 `VerifyBindingsInitialized()`，手工构造也可调用它检查。该检查不等待 UI 首次投影；遗漏初始化时，生成 command 的 getter 会明确抛错，而不是返回 null。

同一 command 尚未执行的 `CanExecuteChanged` 投递会合并，回调读取当时的可执行状态；State 发布及完整投影不合并、不跳过。生成的事件 adapter 使用程序集独立的内部命名空间，本程序集自动导入，继续使用 `control.ToEventSource().EventName`，不要依赖生成类型的完整名称。

命令启动或结束时，`CanExecuteChanged` 投递失败会交给 R3 全局异常处理器，不改变 `ExecuteAsync` 的完成、异常或取消结果。

### 统一错误流

应用宿主通过生成容器 `GeneratedMviContainer` 的 `app.Errors` 集中观察异常。这个只读的 R3 `Observable<MviError>` 将异常作为普通数据发布，不缓存、不回放，应用实例释放时结束。同一条流串行通知观察者，不自动切换到 UI 线程。需要更新界面时，订阅方须显式切换线程。

同一次故障沿调用链传播时只报告一次，显式异步调用方仍能捕获原始异常。次要异常单独报告。正常取消、并发拒绝和正常短路不产生错误报告。报告不附带输入内容，宿主写日志前仍须对异常本身脱敏，见 [ADR 0020](docs/adr/0020-application-error-stream.md)。

已移除 `Store.Errors`、`DispatchFailed` 和 `Command.UnhandledException`，不保留兼容层。订阅和迁移规则见 [ADR 0021](docs/adr/0021-error-stream-lifecycle.md)。

先释放所有组件，再释放容器。宿主自动注入错误流：

```csharp
using var app = new GeneratedMviContainer();
using var subscription = app.Errors.Subscribe(error =>
    Console.Error.WriteLine($"{error.ComponentType} {error.InstanceId} {error.IntentType} {error.Source} secondary={error.IsSecondary}"));
await using var composition = await app.CreateAppShellComponentAsync();
```

独立使用 Store 或 Command 时，可以手动创建并共享 `MviErrorStream`，也可以省略 `errorStream` 参数。省略时，显式异步调用仍传播原始异常，无人等待的后台异常交给 R3 全局异常处理器兜底。错误流由创建方释放，见 [ADR 0022](docs/adr/0022-standalone-error-stream.md)。

## 项目结构

| 项目 | 职责 |
| --- | --- |
| `src/MiKiNuo.Mvi.Abstractions` | State、Intent、Mutation、DI 等基础契约 |
| `src/MiKiNuo.Mvi.Runtime` | Store、Handler、Reducer、Middleware、Mediator、Feature 生命周期 |
| `src/MiKiNuo.Mvi.Binding` | 平台无关 ViewModel、Command、事件绑定和 UI 调度抽象 |
| `src/MiKiNuo.Mvi.Generators` | 源生成器、分析器和编译期 DI 工厂 |
| `src/MiKiNuo.Mvi.Platforms.Avalonia` | Avalonia 调度及 View 适配 |
| `src/MiKiNuo.Mvi.Platforms.Godot` | Godot 节点调度及 View 适配 |
| `sample/MiKiNuo.Mvi.Samples.Avalonia` | 登录、注册、重置密码、主页与组合示例 |
| `test/MiKiNuo.Mvi.Tests` | TUnit 回归测试 |
| `test/MiKiNuo.Mvi.Benchmarks` | 基准场景 |

运行时依赖方向为 `Platforms → Binding → Runtime → Abstractions`。Generators 是编译期工具；仓库项目通过 `UseMiKiNuoMviBuildTimeTools` 和 `Directory.Build.targets` 引入，不作为业务运行时服务。

## 最小 Store 示例

以下代码展示核心接口，不依赖 UI 或源生成器生成业务分发代码，可放入引用 Runtime 的 .NET 10 控制台项目。

```csharp
using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.Mutation;
using MiKiNuo.Mvi.Abstractions.MVI.State;
using MiKiNuo.Mvi.Runtime.MVI.Intent;
using MiKiNuo.Mvi.Runtime.MVI.Reducer;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using R3;

await using var store = new MviStore<CounterState, IncrementIntent>(
    new CounterState(0), new CounterHandler(), new CounterReducer());
using var subscription = store.States.Subscribe(state => Console.WriteLine(state.Count));
await store.DispatchAsync(new IncrementIntent());

/// <summary>计数状态。</summary>
/// <param name="Count">当前计数。</param>
public sealed record CounterState(int Count) : IMviState;
/// <summary>用户递增意图。</summary>
public sealed record IncrementIntent : IMviIntent;
/// <summary>计数增加变化。</summary>
public sealed record IncrementMutation : IMviMutation<CounterState>;

/// <summary>编排递增操作。</summary>
public sealed class CounterHandler : IIntentHandler<IncrementIntent, CounterState>
{
    /// <summary>提交递增变化。</summary>
    public ValueTask HandleAsync(IncrementIntent intent, IIntentContext<CounterState> context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.Reduce(new IncrementMutation());
        return ValueTask.CompletedTask;
    }
}

/// <summary>纯计数转换。</summary>
public sealed class CounterReducer : IMviReducer<CounterState>
{
    /// <summary>生成新的计数快照。</summary>
    public CounterState Reduce(CounterState state, IMviMutation<CounterState> mutation)
        => mutation is IncrementMutation
            ? state with { Count = state.Count + 1 }
            : throw new ArgumentException("不支持的变化。", nameof(mutation));
}
```

实际 Feature 可用 `[MviHandle]` 生成 Handler 分发、`[MviReduce]` 生成纯 Reducer 分发、`[MviBind]` 和 `[MviCommand]` 生成绑定。`[MviHandle]` 方法从具体 Intent 参数推导分发类型，可省略上下文和取消令牌，并返回 `void`、`Task` 或 `ValueTask`；`[MviReduce]` 方法可只接收具体 Mutation。完整声明见 [LoginHandler](sample/MiKiNuo.Mvi.Samples.Avalonia/Features/Login/LoginHandler.cs)、[LoginReducer](sample/MiKiNuo.Mvi.Samples.Avalonia/Features/Login/LoginReducer.cs) 和 [LoginViewModel](sample/MiKiNuo.Mvi.Samples.Avalonia/Features/Login/LoginViewModel.cs)。

## 组件组合与平台生命周期

[处方示例](sample/MiKiNuo.Mvi.Samples.Avalonia/Features/CompositionDemo/CompositionDemoHost.cs)在 `PrescriptionWorkspaceViewModel` 上声明检索和明细。每次 `await app.CreatePrescriptionWorkspaceComponentAsync()` 都创建独立工作区。从 `workspace.Children.OfType<IMviComponent<MedicineSearchViewModel>>().Single().ViewModel` 取得检索模型，设置 `Text` 后执行 `SearchCommand`，再向 `ChooseCommand` 传入选中的药名。多目标用 `SendToAsync` 指定实例或角色，不按顺序猜测。

明细的 `[MviRouteHandler]` 直接返回业务答复，重复添加是业务拒绝。`MviRequestRejectedException.Reason` 区分 `Dropped` 与 `ShortCircuited`，两者都没有业务答复。成功后摘要接收通知，已挂载的明细视图响应一次提示。切换标签只解绑；动态增添用 `AddChildAsync<TComponent>()`，关闭用 `DisposeAsync()`，父组件递归释放子组件。

- 认证示例在 `AppShellViewModel` 上用 `[MviComponent]` 声明子组件，组合根通过 `Container.CreateAppShellComponentAsync()` 创建实例树，见 [SampleCompositionRoot](sample/MiKiNuo.Mvi.Samples.Avalonia/Composition/SampleCompositionRoot.cs)。
- `shell.BindComponent(tree, resolver, registry)` 将组件树交给平台绑定。`[MviSlot(typeof(LoginViewModel))]` 展示唯一匹配的直接子组件，不创建模型。注册表只负责创建 View；框架绑定它并在离树时清理，重挂时重用模型。类型缺失或不唯一时绑定失败，不任取一个实例。
- [Avalonia](sample/MiKiNuo.Mvi.Samples.Avalonia/Features/Shell/AppShellView.cs) 使用内容槽位；[Godot](sample/Godot/AppShellView.cs) 使用节点槽位，向 `GodotMviViewRegistryAdapter` 对应的注册表注册 `LoginView` 场景。场景包含两个 `LineEdit`（`UserName`、`Password`）和一个 `Button`（`Submit`）。两端回车和按钮均绑定 `LoginViewModel.SubmitCommand`，自定义行为通过 `bindings.Add` 登记解绑动作。
- `MviCompositionScope` 定义通信范围，以实例端点、显式路由和 `IMviMediator` 协调请求。通知接纳成功不等于后续业务完成，不跨范围自动广播。
- Handler 直接调用 `IMviMediator.SendAsync` 或 `MviMediatorEndpoint.SendAsync` 时，生成器会推导具体请求的消费关系。把发送提取到共享方法，或用接口类型传递请求时，在消费方 Handler 上声明 `[MviConsumesRequest(typeof(NavigateToPageRequest))]`。一个 Handler 可声明多种请求。
- 生成工厂会把端点交给目标 Feature。关闭目标时，新请求被拒，发送方可及时结束等待。目标的 `DisposeAsync` 会等已接纳的入站 Handler 退出再释放依赖，包括 Handler 的异步 `finally`。路由 Handler 不应等待自身 Feature 的 `DisposeAsync`。
- 生成器报 `MVI0029` 时，沿诊断中的构造依赖链检查单例捕获的 Scoped 或 Feature 实例依赖。把持有该依赖的对象注册为 Scoped，或只向单例传入所需的数据。纯 DI 容器和带 Feature 的容器使用同一规则。
- View 的绑定释放与业务 Feature 的关闭是两件事；视图离树不等于销毁业务实例。ViewModel 借用 Store，不负责释放它。
- Avalonia 宿主传入 `AvaloniaMviUiDispatcher`，窗口关闭时等待组合释放，见 [MainWindow](sample/MiKiNuo.Mvi.Samples.Avalonia/MainWindow.axaml.cs)。
- Godot 宿主在主线程调用 `GodotMviBootstrapper.Install(root)` 并将返回实例作为 `IMviUiDispatcher` 注册。`Post` 只入队；节点就绪及后续主线程帧负责执行，挂载前或离树后暂不执行，重新挂载后继续处理。永久销毁节点前应先结束业务生产方。
- Godot 首次属性或按钮刷新失败时，已注册订阅随本次绑定清理，避免残留事件处理器。

仓库当前没有独立 `project.godot` 样例工程。Godot 平台源码编译和托管边界回归测试不能替代目标引擎中的场景集成验证。

## 本地构建与运行

需要 .NET 10 SDK，具体选择遵循 `global.json`。打开 `MiKiNuo.Mvi.slnx`，或执行：

```bash
dotnet restore MiKiNuo.Mvi.slnx
dotnet build MiKiNuo.Mvi.slnx --no-restore
dotnet run --project test/MiKiNuo.Mvi.Tests --no-build
```

测试项目使用 TUnit / Microsoft.Testing.Platform，已配置 `--maximum-parallel-tests 1`，无需再次传入同一参数。

完整构建脚本会依次还原、编译、运行测试并列出基准场景，日志在 `artifacts/`：

```bash
bash build.sh
```

```powershell
./build.ps1
```

基准列举只验证发现能力，不代表已执行性能测量。

启动 Avalonia 示例：

```bash
dotnet run --project sample/MiKiNuo.Mvi.Samples.Avalonia
```

账号服务使用 DummyJSON 公共演示 API，需要网络；注册与改密仅模拟写入，不会持久保存账号或修改真实密码。不要输入真实密码或个人信息。HTTP 契约测试使用受控传输，不依赖公网可用性。

## 本地打包

平台使用方按目标选择 `MiKiNuo.Mvi.Platforms.Avalonia` 或 `MiKiNuo.Mvi.Platforms.Godot`；非 UI 使用方可引用 `MiKiNuo.Mvi.Runtime`。完整包清单与依赖见 [eng/packages.json](eng/packages.json)，本地打包和验证入口为 `scripts/pack-local.ps1` / `scripts/pack-local.sh`，需要 Python 3.10+。

## License

MIT
