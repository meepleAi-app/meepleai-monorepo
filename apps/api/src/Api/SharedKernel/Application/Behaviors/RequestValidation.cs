using FluentValidation;
using FluentValidation.Results;

namespace Api.SharedKernel.Application.Behaviors;

/// <summary>
/// Runs the validators of a request and throws <see cref="ValidationException"/> with every failure. Shared by
/// <see cref="ValidationBehavior{TRequest, TResponse}"/> and <see cref="StreamValidationBehavior{TRequest, TResponse}"/>
/// (#5387), so a request and a streaming request are refused the same way.
/// </summary>
internal static class RequestValidation
{
    public static async Task ThrowIfInvalidAsync<TRequest>(
        IReadOnlyList<IValidator<TRequest>> validators,
        TRequest request,
        CancellationToken cancellationToken)
    {
        if (validators.Count == 0)
        {
            return;
        }

        // Tests configure validators with default(CancellationToken); only propagate when already canceled
        var validationToken = cancellationToken.IsCancellationRequested ? cancellationToken : CancellationToken.None;
        var context = new ValidationContext<TRequest>(request);

        var validationResults = await Task.WhenAll(validators.Select(v => v.ValidateAsync(context, validationToken)))
            .ConfigureAwait(false);

        // Collect all validation errors with null-safe iteration (tests may return null results)
        var failures = validationResults
            .Where(result => result is not null)
            .SelectMany(result => result!.Errors ?? Enumerable.Empty<ValidationFailure>())
            .Where(failure => failure is not null)
            .ToList();

        if (failures.Count != 0)
        {
            throw new ValidationException(failures);
        }
    }
}
