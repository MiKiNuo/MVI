namespace MiKiNuo.Mvi.Abstractions.MVI.Mediator;

/// <summary>
/// 表示具有固定响应类型的中介者请求。
/// </summary>
/// <typeparam name="TResponse">响应类型。</typeparam>
public interface IMviRequest<TResponse> : Intent.IMviIntent
{
}
