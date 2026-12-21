using FluentValidation;
using MediatR;

namespace Api.SharedKernel.Application.Behaviors;

/// <summary>
/// MediatR pipeline behavior that validates requests using FluentValidation.
/// Runs before the command/query handler and throws ValidationException if validation fails.
/// Returns HTTP 422 Unprocessable Entity with structured error messages.
/// Issue #1449: FluentValidation for Authentication CQRS pipeline
/// </summary>
/// <remarks>
/// #5310: constrained to <see cref="IBaseRequest"/>, as <c>AuditLoggingBehavior</c>. For a command without a response
/// (<see cref="IRequest"/>) MediatR asks the container for <c>IPipelineBehavior&lt;TRequest, Unit&gt;</c>, and
/// <see cref="IRequest"/> does not implement <c>IRequest&lt;Unit&gt;</c>: with <c>where TRequest : IRequest&lt;TResponse&gt;</c>
/// the container could not close this type for those commands and left it out without a word, so none of their
/// validators ran. <c>MediatRPipelineArchitectureTests</c> keeps the validator of every request reachable. A streaming
/// request (<c>IStreamRequest</c>) goes through the stream pipeline instead: <see cref="StreamValidationBehavior{TRequest, TResponse}"/>
/// (#5387).
/// </remarks>
/// <typeparam name="TRequest">The request type (Command or Query)</typeparam>
/// <typeparam name="TResponse">The response type</typeparam>
internal sealed class ValidationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IBaseRequest
{
    private readonly IValidator<TRequest>[] _validators;

    public ValidationBehavior(IEnumerable<IValidator<TRequest>>? validators)
    {
        _validators = (validators ?? Enumerable.Empty<IValidator<TRequest>>()).ToArray();
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        await RequestValidation.ThrowIfInvalidAsync(_validators, request, cancellationToken).ConfigureAwait(false);

        // Validation passed, continue to the handler
        return await next().ConfigureAwait(false);
    }
}
