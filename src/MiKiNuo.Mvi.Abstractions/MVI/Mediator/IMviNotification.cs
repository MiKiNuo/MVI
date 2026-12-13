namespace MiKiNuo.Mvi.Abstractions.MVI.Mediator;

/// <summary>表示组合范围内已经发生的事实，不承诺接收方业务已完成。</summary>
public interface IMviNotification : Intent.IMviIntent
{
}
