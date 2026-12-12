namespace MiKiNuo.Mvi.Generators.Diagnostics;

/// <summary>
/// 表示 MVI 框架全部诊断 ID 的集中目录。
/// <para>
/// 所有分析器和源生成器必须从此处读取 ID，禁止在 <see cref="Microsoft.CodeAnalysis.DiagnosticDescriptor"/> 构造里直接写 ID 字符串。
/// 该目录同步驱动 <c>AnalyzerReleases.Shipped.md</c> 和 <c>AnalyzerReleases.Unshipped.md</c>，
/// 仓库内的发布追踪回归测试（位于 test 项目中）会校验 ID 是否被两边的发布文件完整覆盖。
/// </para>
/// </summary>
public static class DiagnosticIdCatalog
{
    /// <summary>绑定属性或命令声明不符合生成契约。</summary>
    public const string MviBindingDeclarationInvalid = "MVI0200";
    /// <summary>Handler 或纯 Reducer 方法签名无效。</summary>
    public const string MviPipelineDeclarationInvalid = "MVI0201";
    /// <summary>组件 Handler、Reducer 与绑定模型的装配无效。</summary>
    public const string MviFeatureDeclarationInvalid = "MVI0202";
    /// <summary>非继承式 View 声明无效。</summary>
    public const string MviViewDeclarationInvalid = "MVI0203";
    /// <summary>业务状态公开可变成员。</summary>
    public const string MviStateMutableMember = "MVI0204";

    /// <summary>整洁架构分层引用检查 ID。</summary>
    public const string ArchDomainReference = "ARCH0001";

    /// <summary>Application 层禁止引用外层。</summary>
    public const string ArchApplicationReference = "ARCH0002";

    /// <summary>Infrastructure 层禁止引用 Presentation。</summary>
    public const string ArchInfrastructureReference = "ARCH0003";

    /// <summary>src 禁止引用 sample。</summary>
    public const string ArchSourceReferenceSample = "ARCH0004";

    /// <summary>sample 禁止被 src 反向引用。</summary>
    public const string ArchSampleReference = "ARCH0005";

    /// <summary>test 禁止被 src/sample 反向引用。</summary>
    public const string ArchTestReference = "ARCH0006";

    /// <summary>Presentation 禁止引用具体平台项目。</summary>
    public const string ArchPresentationReferencePlatform = "ARCH0007";

    /// <summary>Infrastructure 禁止出现示例项目专属代码（命名空间、类型、字符串）。</summary>
    public const string ArchInfrastructureSampleIsolation = "ARCH0008";

    /// <summary>
    /// Presentation 抽象层禁止直接引用 Avalonia / Godot 等具体平台 NuGet 包。
    /// <para>
    /// 与 <see cref="ArchPresentationReferencePlatform"/> 互为补集：
    /// 后者拦截 MiKiNuo.Mvi.Platforms.* 的项目引用，
    /// 本规则拦截通过 <c>&lt;PackageReference&gt;</c> 直接引入 Avalonia / Godot 的情况，
    /// 避免 Presentation 在编译期就握住具体平台类型。
    /// </para>
    /// </summary>
    public const string ArchPresentationPackageIsolation = "ARCH0009";

    /// <summary>公共类型必须提供中文 XML 注释。</summary>
    public const string DocTypeMissing = "DOC0001";

    /// <summary>公共方法必须提供中文 XML 注释。</summary>
    public const string DocMethodMissing = "DOC0002";

    /// <summary>公共属性必须提供中文 XML 注释。</summary>
    public const string DocPropertyMissing = "DOC0003";

    /// <summary>公共字段和常量必须提供中文 XML 注释。</summary>
    public const string DocFieldMissing = "DOC0004";

    /// <summary>接口成员必须提供中文 XML 注释。</summary>
    public const string DocInterfaceMemberMissing = "DOC0005";

    /// <summary>公共方法参数必须提供中文说明。</summary>
    public const string DocParameterMissing = "DOC0006";

    /// <summary>公共方法返回值必须提供中文说明。</summary>
    public const string DocReturnMissing = "DOC0007";

    /// <summary>XML 注释不能为空或占位内容。</summary>
    public const string DocInvalidPlaceholder = "DOC0008";

    /// <summary>类型命名必须符合微软 C# 编码规范。</summary>
    public const string CodeTypeNaming = "CODE0001";

    /// <summary>成员命名必须符合微软 C# 编码规范。</summary>
    public const string CodeMemberNaming = "CODE0002";

    /// <summary>状态属性图存在循环引用，无法展开 StatePath。</summary>
    public const string MviStatePathGraphCycle = "MVI0010";

    /// <summary>泛型状态类型跳过 StatePath 生成。</summary>
    public const string MviStatePathGenericStateSkipped = "MVI0011";

    /// <summary>禁止使用 StatePath 默认实例（default 字面量 / default(T) / 无参 new）。</summary>
    public const string MviStatePathDefaultInstance = "MVI0017";

    /// <summary>跨 Feature 直接通信绕过中介者。</summary>
    public const string MviCrossFeatureCommunication = "MVI0021";

    /// <summary>组合内同一请求契约存在多个提供方。</summary>
    public const string MviCompositionRouteAmbiguous = "MVI0022";

    /// <summary>组合内请求契约存在消费方但未找到提供方。</summary>
    public const string MviCompositionRouteMissing = "MVI0023";

    /// <summary>组合接线方法（路由处理器/通知接纳器）签名或可见性非法。</summary>
    public const string MviCompositionHandlerInvalid = "MVI0024";

    /// <summary>组合声明类未标记 partial 修饰符。</summary>
    public const string MviCompositionNotPartial = "MVI0025";

    /// <summary>组合成员不是已发现的 [MviFeature] Reducer。</summary>
    public const string MviCompositionMemberUnknown = "MVI0026";

    /// <summary>组合成员处理器类型无法解析为符号，路由与订阅接线已跳过。</summary>
    public const string MviCompositionHandlerUnresolved = "MVI0027";

    /// <summary>组合请求消费声明引用了无效请求类型。</summary>
    public const string MviCompositionConsumerInvalid = "MVI0028";

    /// <summary>容器单例捕获作用域或 Feature 实例依赖。</summary>
    public const string MviDiSingletonCapturesInstance = "MVI0029";

    /// <summary>中介者调用的实际请求类型无法静态确定，且未声明具体消费契约。</summary>
    public const string MviCompositionRequestTypeUnknown = "MVI0030";

    /// <summary>Handler 方法声明为 async void，框架无法等待。</summary>
    public const string MviHandlerAsyncVoid = "MVI0031";

    /// <summary>Handler 丢弃业务任务，框架会提前结束派发。</summary>
    public const string MviHandlerTaskDiscarded = "MVI0032";

    /// <summary>Handler 把上下文或业务任务保存到字段或属性。</summary>
    public const string MviHandlerStateRetained = "MVI0033";

    /// <summary>ViewModel 直接调用中介者、业务服务、I/O 入口或派发 Intent。</summary>
    public const string MviViewModelBusinessCall = "MVI0034";

    /// <summary>ViewModel 修改输入草稿或业务状态。</summary>
    public const string MviViewModelStateMutation = "MVI0035";

    /// <summary>
    /// 获取全部已发布的诊断 ID 列表。
    /// 列表顺序与诊断类别（ARCH → DOC → CODE → MVI）保持一致，便于人工审查。
    /// </summary>
    public static IReadOnlyList<string> AllIds { get; } =
    [
        ArchDomainReference,
        ArchApplicationReference,
        ArchInfrastructureReference,
        ArchSourceReferenceSample,
        ArchSampleReference,
        ArchTestReference,
        ArchPresentationReferencePlatform,
        ArchInfrastructureSampleIsolation,
        ArchPresentationPackageIsolation,
        DocTypeMissing,
        DocMethodMissing,
        DocPropertyMissing,
        DocFieldMissing,
        DocInterfaceMemberMissing,
        DocParameterMissing,
        DocReturnMissing,
        DocInvalidPlaceholder,
        CodeTypeNaming,
        CodeMemberNaming,
        MviStatePathGraphCycle,
        MviStatePathGenericStateSkipped,
        MviStatePathDefaultInstance,
        MviCrossFeatureCommunication,
        MviCompositionRouteAmbiguous,
        MviCompositionRouteMissing,
        MviCompositionHandlerInvalid,
        MviCompositionNotPartial,
        MviCompositionMemberUnknown,
        MviCompositionHandlerUnresolved,
        MviCompositionConsumerInvalid,
        MviDiSingletonCapturesInstance,
        MviCompositionRequestTypeUnknown,
        MviHandlerAsyncVoid,
        MviHandlerTaskDiscarded,
        MviHandlerStateRetained,
        MviViewModelBusinessCall,
        MviViewModelStateMutation,
        MviBindingDeclarationInvalid,
        MviPipelineDeclarationInvalid,
        MviFeatureDeclarationInvalid,
        MviViewDeclarationInvalid,
        MviStateMutableMember,
    ];
}
