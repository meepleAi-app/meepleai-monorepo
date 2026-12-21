using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.Authentication.Application.Commands.EmailChange;

/// <summary>
/// #5449: the owner of the new address followed the confirmation link. Anonymous: the token is the proof.
/// </summary>
internal sealed record ConfirmEmailChangeCommand(string Token) : ICommand;
