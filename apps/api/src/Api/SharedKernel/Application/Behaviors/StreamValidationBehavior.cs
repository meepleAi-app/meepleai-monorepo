using System.Runtime.CompilerServices;
using FluentValidation;
using MediatR;

namespace Api.SharedKernel.Application.Behaviors;

/// <summary>
/// #5387 — the validators of a streaming request (<see cref="IStreamRequest{TResponse}"/>), run before the handler yields
/// anything. A streaming request is not an <see cref="IBaseRequest"/>: MediatR sends it through the stream pipeline, not
/// through <see cref="ValidationBehavior{TRequest, TResponse}"/>, and with no stream behavior registered the validator of
/// the playground chat never ran. An empty or over-long message went to the model.
/// </summary>
/// <remarks>
/// <para>
/// The refusal is the <see cref="ValidationException"/> of every other request, thrown at the first
/// <c>MoveNextAsync</c>. An endpoint that reads the first item before it writes the SSE headers lets the middleware
/// answer 422 with the usual body; one that starts the response first turns it into an error event.
/// </para>
/// <para>
/// Constrained to <c>notnull</c>, as the interface is: never to <see cref="IBaseRequest"/>, which a streaming request does
/// not implement, and which would make the container leave this behavior out without a word (the #5310 lesson).
/// <c>MediatRPipelineArchitectureTests</c> keeps the validator of every streaming request reachable.
/// </para>
/// </remarks>
internal sealed class StreamValidationBehavior<TRequest, TResponse> : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly IValidator<TRequest>[] _validators;

    public StreamValidationBehavior(IEnumerable<IValidator<TRequest>>? validators)
    {
        _validators = (validators ?? Enumerable.Empty<IValidator<TRequest>>()).ToArray();
    }

    public IAsyncEnumerable<TResponse> Handle(
        TRequest request,
        StreamHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        return ValidateThenStreamAsync(request, next, cancellationToken);
    }

    private async IAsyncEnumerable<TResponse> ValidateThenStreamAsync(
        TRequest request,
        StreamHandlerDelegate<TResponse> next,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await RequestValidation.ThrowIfInvalidAsync(_validators, request, cancellationToken).ConfigureAwait(false);

        await foreach (var item in next().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }
}
