namespace MiKiNuo.Mvi.Abstractions.DI;

/// <summary>
/// 表示服务生命周期。
/// </summary>
/// <remarks>
/// 生成器项目以共享源码方式链接本文件（契约单一事实源），
/// 并在 <c>MVI_GENERATOR_CONTRACT</c> 下编译为 internal，避免与 Abstractions 程序集撞名。
/// </remarks>
#if MVI_GENERATOR_CONTRACT
internal
#else
public
#endif
enum ServiceLifetime
{
    /// <summary>
    /// 单例生命周期。
    /// </summary>
    Singleton,

    /// <summary>
    /// 作用域生命周期。
    /// </summary>
    Scoped,

    /// <summary>
    /// 瞬态生命周期。
    /// </summary>
    Transient
}
