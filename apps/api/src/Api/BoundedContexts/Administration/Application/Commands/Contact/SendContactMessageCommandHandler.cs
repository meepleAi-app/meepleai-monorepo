using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.Administration.Application.Commands.Contact;

/// <summary>
/// Handler for SendContactMessageCommand (#5266).
/// </summary>
/// <remarks>
/// Until #5266 this logged the subject key and returned a Guid: the message went nowhere while the page
/// promised an answer. Now it saves the message; <c>ContactMessageReceivedEvent</c> notifies the admins,
/// who read it in the admin list, and a job deletes it after <see cref="ContactMessage.RetentionDays"/> days.
/// </remarks>
internal class SendContactMessageCommandHandler : ICommandHandler<SendContactMessageCommand, Guid>
{
    private readonly IContactMessageRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SendContactMessageCommandHandler> _logger;

    public SendContactMessageCommandHandler(
        IContactMessageRepository repository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<SendContactMessageCommandHandler> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<Guid> Handle(SendContactMessageCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!string.IsNullOrEmpty(command.Website))
        {
            // The honeypot is filled: a bot. It gets the same answer as a person, so it learns nothing.
            _logger.LogInformation("Contact form honeypot filled: message dropped");
            return Guid.NewGuid();
        }

        var message = ContactMessage.Receive(
            command.Name,
            command.Email,
            command.Subject,
            command.Message,
            _timeProvider.GetUtcNow().UtcDateTime);

        await _repository.AddAsync(message, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Contact message saved: Id={MessageId}, Subject={Subject}", message.Id, message.Subject);

        return message.Id;
    }
}
