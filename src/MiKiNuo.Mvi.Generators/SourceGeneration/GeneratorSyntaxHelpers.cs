using Microsoft.CodeAnalysis;

namespace MiKiNuo.Mvi.Generators.SourceGeneration;

/// <summary>
/// 表示 MVI 源生成器共用的语法/符号工具集。
/// 消除 MviViewModelGenerator、MviDiContainerGenerator 中重复的
/// "扫描语法树 → 提取类型符号" 模板代码。
/// </summary>
internal static class GeneratorSyntaxHelpers
{
    /// <summary>全限定可空类型格式。</summary>
    public static readonly SymbolDisplayFormat FullyQualifiedNullableFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
            | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    /// <summary>格式化为全限定可空类型字符串。</summary>
    /// <param name="symbol">类型符号。</param>
    /// <returns>格式化后的字符串。</returns>
    public static string FormatFullyQualified(ITypeSymbol symbol)
    {
        return symbol.ToDisplayString(FullyQualifiedNullableFormat);
    }

    /// <summary>
    /// 获取类型所在命名空间用于 emit 的字符串。
    /// </summary>
    /// <param name="typeSymbol">类型符号。</param>
    /// <returns>命名空间全名；若类型位于全局命名空间则返回 null（emit 时应跳过 namespace 声明）。</returns>
    public static string? GetNamespaceForEmit(INamedTypeSymbol typeSymbol)
    {
        if (typeSymbol is null)
        {
            throw new ArgumentNullException(nameof(typeSymbol));
        }

        INamespaceSymbol ns = typeSymbol.ContainingNamespace;
        return ns.IsGlobalNamespace ? null : ns.ToDisplayString();
    }

    /// <summary>
    /// 把可访问性枚举转为 C# 关键字文本。
    /// </summary>
    /// <param name="accessibility">可访问性枚举。</param>
    /// <returns>对应的 C# 关键字；未知返回 internal（源生成器合理默认）。</returns>
    public static string GetAccessibilityText(Accessibility accessibility)
    {
        return accessibility switch
        {
            Accessibility.Public => "public",
            Accessibility.Internal => "internal",
            Accessibility.Private => "private",
            Accessibility.Protected => "protected",
            Accessibility.ProtectedOrInternal => "protected internal",
            Accessibility.ProtectedAndInternal => "private protected",
            _ => "internal",
        };
    }

    /// <summary>
    /// 转义字符串字面量中的特殊字符。
    /// </summary>
    /// <param name="text">原始文本。</param>
    /// <returns>转义后可放入双引号字面量的文本。</returns>
    public static string EscapeStringLiteral(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        return text.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    /// <summary>查找符号上的首个匹配特性。</summary>
    /// <param name="symbol">要检查的符号。</param>
    /// <param name="candidateAttributeShortNames">候选特性短名称。</param>
    /// <returns>匹配的特性数据，未匹配返回 null。</returns>
    public static AttributeData? FindAttribute(ISymbol symbol, params string[] candidateAttributeShortNames)
    {
        if (symbol is null)
        {
            throw new ArgumentNullException(nameof(symbol));
        }

        if (candidateAttributeShortNames is null)
        {
            throw new ArgumentNullException(nameof(candidateAttributeShortNames));
        }

        foreach (AttributeData attribute in symbol.GetAttributes())
        {
            string? attrName = attribute.AttributeClass?.Name;
            if (attrName is null)
            {
                continue;
            }

            foreach (string candidate in candidateAttributeShortNames)
            {
                if (IsAttributeMatch(attrName, candidate))
                {
                    return attribute;
                }
            }
        }

        return null;
    }

    private static bool IsAttributeMatch(string attributeName, string candidateShortName)
    {
        // 兼容全限定写法（如 [MiKiNuo.Mvi.Abstractions.DI.DiService]）：只比较最后一段。
        int lastDotIndex = attributeName.LastIndexOf('.');
        if (lastDotIndex >= 0)
        {
            attributeName = attributeName.Substring(lastDotIndex + 1);
        }

        if (string.Equals(attributeName, candidateShortName, System.StringComparison.Ordinal))
        {
            return true;
        }

        return attributeName.Length == candidateShortName.Length + "Attribute".Length
            && attributeName.EndsWith("Attribute", System.StringComparison.Ordinal)
            && attributeName.StartsWith(candidateShortName, System.StringComparison.Ordinal);
    }
}
