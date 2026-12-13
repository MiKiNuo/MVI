using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.Mediator;
using MiKiNuo.Mvi.Runtime.MVI.Intent;
using MiKiNuo.Mvi.Runtime.MVI.Mediator;
using MiKiNuo.Mvi.Runtime.MVI.Middleware;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using MiKiNuo.Mvi.Samples.Avalonia.Features.CompositionDemo;
using R3;
using TUnit.Assertions;
using TUnit.Core;

namespace MiKiNuo.Mvi.Tests;

/// <summary>等待业务确认的请求。</summary>
/// <param name="Answer">本次确认结果。</param>
internal sealed record Confirm(Task<bool> Answer) : IMviRequest<bool>;

internal sealed partial class ConfirmationHandler : MviIntentHandler<MedicationDetailsState, Confirm>
{
    internal int Calls { get; private set; }

    [MviRouteHandler(Concurrency = MviConcurrency.Drop)]
    private ValueTask<bool> ConfirmAsync(CancellationToken token, Confirm request)
    {
        Calls++;
        return new(request.Answer.WaitAsync(token));
    }
}

/// <summary>通过中介者验证直接请求的执行结果。</summary>
public sealed class DirectMessageTests
{
    private sealed class Skip : IMviMiddleware<MedicationDetailsState, Confirm>
    {
        internal bool Enabled { get; set; }
        /// <inheritdoc/>
        public ValueTask InvokeAsync(Confirm intent, IMviMiddlewareContext<MedicationDetailsState> context, MviNext nextStep, CancellationToken cancellationToken)
            => Enabled ? ValueTask.CompletedTask : nextStep();
    }

    /// <summary>未执行与真实的否定答复不同，只有业务异常进入错误流。</summary>
    [Test]
    public async Task RequestDistinguishesRejectionFromFalseAsync()
    {
        using MviCompositionScope scope = new();
        using var source = scope.CreateEndpoint(Guid.NewGuid());
        using var target = scope.CreateEndpoint(Guid.NewGuid());
        using MviErrorStream stream = new();
        List<MviError> errors = [];
        using var subscription = stream.Errors.Subscribe(errors.Add);
        ConfirmationHandler handler = new();
        Skip skip = new();
        await using MviStore<MedicationDetailsState, Confirm> store = new(new(), handler, new MedicationDetailsReducer(), [skip], errorStream: stream);
        scope.Register<Confirm, bool>(target.InstanceId, handler.DispatchRequestAsync);
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = source.SendAsync(new Confirm(gate.Task));
        Confirm ready = new(Task.FromResult(true));
        async Task CheckRejected(MviExecutionResult expected)
        {
            var error = await Assert.That(async () => await source.SendAsync(ready)).Throws<MviRequestRejectedException>();
            await Assert.That(error!.Reason).IsEqualTo(expected);
        }
        try { await CheckRejected(MviExecutionResult.Dropped); }
        finally { gate.SetResult(false); }
        await Assert.That(await pending).IsFalse();
        skip.Enabled = true;
        await CheckRejected(MviExecutionResult.ShortCircuited);
        await Assert.That(handler.Calls).IsEqualTo(1);
        skip.Enabled = false;
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.That(async () => await source.SendAsync(ready, cancellation.Token)).Throws<OperationCanceledException>();
        await Assert.That(errors.Count).IsEqualTo(0);
        InvalidOperationException failure = new("业务失败");
        var thrown = await Assert.That(async () => await source.SendAsync(new Confirm(Task.FromException<bool>(failure)))).Throws<InvalidOperationException>();
        await Assert.That(thrown).IsSameReferenceAs(failure);
        await Assert.That(errors.Single().Exception).IsSameReferenceAs(failure);
    }
}
