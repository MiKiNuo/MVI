using R3;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("MiKiNuo.Mvi.Binding")]

namespace MiKiNuo.Mvi.Runtime.MVI.Store;

/// <summary>仅附加类型和实例标识；记录原始异常前仍须脱敏。</summary>
public sealed record MviError(Exception Exception, Type? ComponentType, Guid? InstanceId,
    Type? IntentType, string Source, bool IsSecondary);

/// <summary>由应用或独立调用方创建和结束的串行错误流。</summary>
public sealed class MviErrorStream : IDisposable
{
    private readonly Subject<(long Sequence, MviError Error)> _subject = new();
    private readonly Queue<(long Sequence, MviError Error)> _pending = new();
    private long _sequence;
    private bool _publishing;
    private bool _closed;

    /// <summary>只交付订阅期间的新报告。</summary>
    public Observable<MviError> Errors => Observable.Create<MviError>(observer =>
    {
        lock (_pending)
        {
            long start = _sequence;
            return _subject.Where(item => item.Sequence > start).Select(item => item.Error).Subscribe(observer);
        }
    });

    internal void Publish(MviError error)
    {
        lock (_pending)
        {
            if (_closed) return;
            _pending.Enqueue((++_sequence, error));
            if (_publishing) return;
            _publishing = true;
        }
        while (true)
        {
            (long Sequence, MviError Error) item;
            lock (_pending)
            {
                if (!_pending.TryDequeue(out item))
                {
                    _publishing = false;
                    if (!_closed) return;
                    break;
                }
            }
            try { _subject.OnNext(item); }
            catch (Exception) { }
        }
        Complete();
    }

    /// <summary>交付完已入队的报告后结束订阅。</summary>
    public void Dispose()
    {
        lock (_pending)
        {
            if (_closed) return;
            _closed = true;
            if (_publishing) return;
        }
        Complete();
    }

    private void Complete()
    {
        try { _subject.OnCompleted(); }
        catch (Exception) { }
    }
}

internal readonly record struct ErrorTarget(MviErrorStream? Stream, Type? ComponentType = null, Guid? InstanceId = null)
{
    internal ErrorScope? Begin() => Stream is null ? null : new ErrorScope(Stream);

    internal void Report(Exception error, string source, Type? intent = null, bool secondary = false)
    {
        if (error is OperationCanceledException or MviCapacityExceededException or Mediator.MviRequestRejectedException) return;
        if (Stream is null)
        {
            try { ObservableSystem.GetUnhandledExceptionHandler()(error); }
            catch (Exception) { }
            return;
        }
        if (!secondary && ErrorScope.AlreadyReported(Stream, error)) return;
        Stream.Publish(new(error, ComponentType, InstanceId, intent, source, secondary));
    }
}

internal sealed class ErrorScope : IDisposable
{
    private static readonly AsyncLocal<ErrorScope?> Current = new();
    private readonly ErrorScope? _parent = Current.Value;
    private readonly MviErrorStream _stream;
    private HashSet<Exception>? _reported;

    internal ErrorScope(MviErrorStream stream)
    {
        _stream = stream;
        Current.Value = this;
    }

    internal static bool AlreadyReported(MviErrorStream stream, Exception error)
    {
        for (var scope = Current.Value; scope is not null; scope = scope._parent)
        {
            if (scope._stream != stream) continue;
            lock (scope)
            {
                if (!(scope._reported ??= new(ReferenceEqualityComparer.Instance)).Add(error) && scope == Current.Value)
                    return true;
            }
        }
        return false;
    }

    public void Dispose() => Current.Value = _parent;
}
