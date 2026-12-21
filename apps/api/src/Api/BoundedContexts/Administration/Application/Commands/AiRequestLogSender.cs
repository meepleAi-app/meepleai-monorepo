using MediatR;

namespace Api.BoundedContexts.Administration.Application.Commands;

/// <summary>
/// #5310: sends the telemetry of an AI answer so that it never fails the answer it describes.
/// </summary>
/// <remarks>
/// The handler already keeps that promise for what goes wrong inside it (a lost connection, a full disk): it logs and
/// returns. But <see cref="Validators.LogAiRequestCommandValidator"/> runs before it, in <c>ValidationBehavior</c>, since
/// the validators of the commands without a response run; and a refusal there would leave the endpoint after the answer
/// was produced and paid: a 422 instead of the answer, or a stream cut at its end. A refusal is logged here instead,
/// with the fields it named and not their values, which hold the user's question.
/// </remarks>
internal static class AiRequestLogSender
{
    public static async Task SendAsync(
        IMediator mediator,
        LogAiRequestCommand command,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mediator);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(logger);

        try
        {
            await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        }
        catch (FluentValidation.ValidationException ex)
        {
            // The exception's message names the fields and the rules, not the values.
            logger.LogWarning(
                ex,
                "AI request log for endpoint {Endpoint} not written: its validator refused {Properties}. The answer was sent.",
                command.Endpoint,
                string.Join(", ", ex.Errors.Select(e => e.PropertyName).Distinct(StringComparer.Ordinal)));
        }
    }
}
