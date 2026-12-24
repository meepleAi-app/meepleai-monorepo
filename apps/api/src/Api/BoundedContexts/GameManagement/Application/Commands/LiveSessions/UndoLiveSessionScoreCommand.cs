using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;

/// <summary>
/// Undoes a write of one score cell (#4728): puts back <see cref="PreviousValue"/>, or empties the cell when
/// it is <c>null</c>. <see cref="WrittenValue"/> and <see cref="PreviousValue"/> are the two numbers of the
/// write's answer. If the cell no longer holds <see cref="WrittenValue"/>, someone wrote it afterwards, and the
/// undo is refused with the conflict <c>score_changed</c> instead of erasing their score.
/// </summary>
internal record UndoLiveSessionScoreCommand(
    Guid SessionId,
    Guid PlayerId,
    int Round,
    string Dimension,
    int WrittenValue,
    int? PreviousValue
) : ICommand;
