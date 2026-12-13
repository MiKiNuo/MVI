using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace MiKiNuo.Mvi.Generators.Analyzers;

/// <summary>
/// 边界分析器共用的类型识别。
/// <para>
/// 只按框架契约和 BCL 类型判断，不按方法名、类型名后缀或字段是否可变猜测越界。
/// </para>
/// </summary>
internal static class MviBoundarySymbols
{
    /// <summary>Handler 所在命名空间。</summary>
    internal const string HandlerNamespace = "MiKiNuo.Mvi.Runtime.MVI.Intent";
    /// <summary>ViewModel 所在命名空间。</summary>
    internal const string ViewModelNamespace = "MiKiNuo.Mvi.Binding.ViewModel";
    /// <summary>中介者契约所在命名空间。</summary>
    internal const string MediatorNamespace = "MiKiNuo.Mvi.Runtime.MVI.Mediator";
    /// <summary>Store 契约所在命名空间。</summary>
    internal const string StoreNamespace = "MiKiNuo.Mvi.Runtime.MVI.Store";
    /// <summary>组件派发入口所在命名空间。</summary>
    internal const string EventBindingNamespace = "MiKiNuo.Mvi.Binding.EventBinding";
    /// <summary>意图分派标记的完整类型名。</summary>
    internal const string HandleAttribute = "MiKiNuo.Mvi.Abstractions.MVI.Intent.MviHandleAttribute";
    /// <summary>编译期服务注册标记的完整类型名。</summary>
    internal const string DiServiceAttribute = "MiKiNuo.Mvi.Abstractions.DI.DiServiceAttribute";

    /// <summary>取得类型派生的生成式 Handler 基类；不是 Handler 时返回 null。</summary>
    /// <param name="type">待检查类型。</param>
    /// <returns>Handler 基类或 null。</returns>
    internal static INamedTypeSymbol? FindHandler(INamedTypeSymbol? type) => FindBase(type, HandlerNamespace, "MviIntentHandler", 2);

    /// <summary>取得类型派生的 ViewModel 基类；不是 ViewModel 时返回 null。</summary>
    /// <param name="type">待检查类型。</param>
    /// <returns>ViewModel 基类或 null。</returns>
    internal static INamedTypeSymbol? FindViewModel(INamedTypeSymbol? type) => FindBase(type, ViewModelNamespace, "MviViewModelBase", 2);

    /// <summary>判断类型是否为组件 Handler。</summary>
    /// <param name="type">待检查类型。</param>
    /// <returns>是否派生自生成式 Handler 基类。</returns>
    internal static bool IsHandler(INamedTypeSymbol type) => FindHandler(type) is not null;

    /// <summary>判断类型是否为中介者契约或其实现。</summary>
    /// <param name="type">待检查类型。</param>
    /// <returns>是否为中介者端点或 IMviMediator 实现。</returns>
    internal static bool IsMediator(INamedTypeSymbol type)
        => Is(type, MediatorNamespace, "IMviMediator")
            || Is(type, MediatorNamespace, "MviMediatorEndpoint")
            || type.AllInterfaces.Any(contract => Is(contract, MediatorNamespace, "IMviMediator"));

    /// <summary>判断调用是否直接派发 Intent。</summary>
    /// <param name="method">被调用方法。</param>
    /// <returns>是否属于 Store、意图入口或组件派发入口。</returns>
    internal static bool IsDispatch(IMethodSymbol method)
    {
        string space = method.ContainingType.ContainingNamespace.ToDisplayString();
        string name = method.ContainingType.Name;
        return (space == StoreNamespace && name is "IMviStore" or "MviStore")
            || (space == HandlerNamespace && name is "IMviIntentSink")
            || (space == EventBindingNamespace && (name is "IMviIntentDispatcher"
                || (name is "MviComponent" && method.Name is "GetIntentDispatcher" or "DispatchCoreAsync" or "DispatchIntentAsync" or "QueueDispatch")))
            || (space == ViewModelNamespace && name is "MviViewModelBase" && method.Name is "DispatchAsync" or "ProposeStateChange");
    }

    /// <summary>判断调用是否通过 ViewModel 基类写入 UI 拥有的属性缓冲。</summary>
    /// <param name="method">被调用方法。</param>
    /// <returns>是否为 SetProperty。</returns>
    internal static bool IsSetProperty(IMethodSymbol method)
        => method.Name is "SetProperty" && Is(method.ContainingType, ViewModelNamespace, "MviViewModelBase");

    /// <summary>判断类型是否为已知会产生外部副作用的 BCL 入口。</summary>
    /// <param name="type">待检查类型。</param>
    /// <returns>是否为文件、目录或 HTTP 入口。</returns>
    internal static bool IsIo(INamedTypeSymbol type)
        => type.ToDisplayString() is "System.IO.File" or "System.IO.Directory" or "System.Net.Http.HttpClient";

    /// <summary>判断类型是否为意图上下文。</summary>
    /// <param name="type">待检查类型。</param>
    /// <returns>是否为 IIntentContext。</returns>
    internal static bool IsIntentContext(ITypeSymbol? type)
        => type is INamedTypeSymbol named && Is(named, HandlerNamespace, "IIntentContext");

    /// <summary>判断类型是否为代表未完成异步操作的任务或其等待对象。</summary>
    /// <param name="type">待检查类型。</param>
    /// <returns>是否为 Task、ValueTask 或其等待对象。</returns>
    internal static bool IsTaskLike(ITypeSymbol? type)
    {
        if (type is not INamedTypeSymbol named) return false;
        string space = named.ContainingNamespace.ToDisplayString();
        if (space == "System.Threading.Tasks") return named.Name is "Task" or "ValueTask";
        return space == "System.Runtime.CompilerServices"
            && named.Name is "ConfiguredTaskAwaitable" or "ConfiguredValueTaskAwaitable" or "TaskAwaiter" or "ValueTaskAwaiter";
    }

    /// <summary>判断方法是否为已知可变集合的写入操作。</summary>
    /// <param name="name">方法名。</param>
    /// <returns>是否可能修改集合内容。</returns>
    internal static bool IsMutator(string name)
        => name is "Add" or "AddRange" or "Insert" or "InsertRange" or "Remove" or "RemoveAt" or "RemoveAll" or "RemoveRange"
            or "Clear" or "Sort" or "Reverse" or "TrimExcess" or "Enqueue" or "Dequeue" or "Push" or "Pop"
            or "TryAdd" or "TryRemove" or "TryDequeue" or "TryPop" or "GetOrAdd" or "AddOrUpdate" or "TryUpdate"
            or "TryTake" or "Take" or "CompleteAdding";

    /// <summary>判断表达式是否以 ViewModel 的 State 属性为根。</summary>
    /// <param name="expression">实例表达式。</param>
    /// <returns>是否读取自业务状态。</returns>
    internal static bool IsStateRooted(IOperation? expression)
    {
        for (IOperation? current = expression; current is not null;)
        {
            switch (current)
            {
                case IConversionOperation conversion: current = conversion.Operand; continue;
                case IPropertyReferenceOperation property when IsStateProperty(property.Property): return true;
                case IPropertyReferenceOperation property: current = property.Instance; continue;
                case IFieldReferenceOperation field: current = field.Instance; continue;
                case IArrayElementReferenceOperation element: current = element.ArrayReference; continue;
                default: return false;
            }
        }
        return false;
    }

    /// <summary>判断方法是否属于允许写入实例数据的生命周期入口。</summary>
    /// <param name="method">包含操作的方法。</param>
    /// <returns>是否为构造函数或释放钩子。</returns>
    internal static bool IsLifecycle(IMethodSymbol method)
        => method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor
            || (method.IsOverride && method.Name is "OnDispose" or "Dispose");

    /// <summary>判断类型是否为常见可变集合。</summary>
    /// <param name="type">待检查类型。</param>
    /// <returns>是否可能绕过 Mutation 修改数据。</returns>
    internal static bool IsMutableCollection(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol) return true;
        for (INamedTypeSymbol? current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            bool mutable = current.ContainingNamespace.ToDisplayString() switch
            {
                "System.Collections" => current.MetadataName is
                    "IList" or "IDictionary" or "ArrayList" or "Hashtable" or "SortedList" or "Queue" or "Stack",
                "System.Collections.Generic" => current.MetadataName is
                    "ICollection`1" or "IList`1" or "IDictionary`2" or "ISet`1" or
                    "List`1" or "Dictionary`2" or "HashSet`1" or "SortedSet`1" or "SortedList`2" or
                    "SortedDictionary`2" or "Queue`1" or "Stack`1" or "LinkedList`1" or "PriorityQueue`2",
                "System.Collections.ObjectModel" => current.MetadataName is
                    "Collection`1" or "ObservableCollection`1" or "KeyedCollection`2",
                "System.Collections.Concurrent" => current.MetadataName is
                    "ConcurrentDictionary`2" or "ConcurrentQueue`1" or "ConcurrentStack`1" or
                    "ConcurrentBag`1" or "BlockingCollection`1" or "IProducerConsumerCollection`1",
                "System.Collections.Specialized" => current.MetadataName is
                    "NameValueCollection" or "StringCollection" or "StringDictionary" or
                    "OrderedDictionary" or "IOrderedDictionary" or "HybridDictionary" or "ListDictionary",
                _ => false,
            };
            if (mutable) return true;
        }
        return false;
    }

    private static bool IsStateProperty(IPropertySymbol property)
        => property.Name is "State" && Is(property.ContainingType, ViewModelNamespace, "MviViewModelBase");

    private static bool Is(ITypeSymbol type, string space, string name)
        => type.Name == name && type.ContainingNamespace.ToDisplayString() == space;

    private static INamedTypeSymbol? FindBase(INamedTypeSymbol? type, string space, string name, int arity)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
            if (current.Name == name && current.Arity == arity && current.ContainingNamespace.ToDisplayString() == space) return current;
        return null;
    }
}
