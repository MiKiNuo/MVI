### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|--------------------
ARCH0007 | Architecture | Error | Presentation 抽象层禁止引用具体平台项目。
ARCH0008 | Architecture | Error | Infrastructure 源生成器与分析器禁止出现示例项目专属代码（命名空间、类型、字符串）。
ARCH0009 | Architecture | Error | Presentation 抽象层禁止直接引用 Avalonia / Godot 等具体平台 NuGet 包。
MVI0010 | MviStatePath | Error | 状态属性图存在循环引用，无法展开 StatePath，已跳过该分支。
MVI0011 | MviStatePath | Warning | 泛型状态类型跳过 StatePath 生成。
MVI0017 | MviStatePath | Warning | 禁止使用 StatePath 默认实例（default 字面量 / default(T) / 无参 new），默认实例访问 Getter 会抛 InvalidOperationException。
MVI0021 | MviComposition | Error | 业务 Feature 不得通过兄弟绑定或异类 Store 直接通信。
MVI0022 | MviComposition | Error | 同一组件重复注册请求处理器。
MVI0023 | MviComposition | Error | 组合内请求契约存在消费方但未找到提供方，请求将无路由可达。
MVI0027 | MviComposition | Error | 组合成员处理器类型无法解析为符号（如嵌套类型），已跳过其路由与订阅接线。

### Architecture upgrade

Rule ID | Category | Severity | Notes
--------|----------|----------|------
MVI0200 | Mvi | Error | MviBindingDeclarationInvalid
MVI0201 | Mvi | Error | MviPipelineDeclarationInvalid
MVI0202 | Mvi | Error | MviFeatureDeclarationInvalid
MVI0203 | Mvi | Error | MviViewDeclarationInvalid
MVI0204 | Mvi | Warning | 业务状态公开 setter、可写字段或常见可变集合；不证明深度不可变。
MVI0028 | MviComposition | Error | 请求消费声明必须引用实现 IMviRequest<TResponse> 的具体请求类型。
MVI0029 | MviDi | Error | 容器单例不能直接或间接捕获作用域和 Feature 实例依赖。
MVI0030 | MviComposition | Error | 无法静态确定 SendAsync 的具体请求类型时须声明消费契约。
MVI0031 | MviHandler | Error | Handler 方法声明为 async void 时框架无法等待，须返回 Task 或 ValueTask。
MVI0032 | MviHandler | Error | Handler 丢弃业务任务时框架会提前结束派发，须 await 或返回该任务。
MVI0033 | MviHandler | Error | Handler 把上下文或业务任务保存到字段或属性，只能用于本次调用。
MVI0034 | MviViewModel | Error | ViewModel 直接调用中介者、业务服务、I/O 入口或派发 Intent，应移至 Handler。
MVI0035 | MviViewModel | Error | ViewModel 修改输入草稿或业务状态，应通过命令或绑定提交。
