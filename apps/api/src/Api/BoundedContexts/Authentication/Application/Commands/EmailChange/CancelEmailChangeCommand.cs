using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.Authentication.Application.Commands.EmailChange;

/// <summary>
/// #5449: the owner of the address the notice went to followed its link. Anonymous: the token is the proof. Before the
/// confirmation it stops the change; within <c>EmailChangeRequest.RevertWindow</c> after it, it brings the account back.
/// </summary>
internal sealed record CancelEmailChangeCommand(string Token) : ICommand<CancelEmailChangeResult>;

/// <summary>
/// What the link did: <see cref="Reverted"/> when it brought back an account that had already moved (every session
/// closed, every reset link voided), otherwise it stopped a change still waiting, or found none left to stop.
/// </summary>
internal sealed record CancelEmailChangeResult(bool Reverted);
