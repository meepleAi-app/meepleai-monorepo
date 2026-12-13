namespace Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;

/// <summary>
/// #5315: una persona con cui l'utente ha giocato di recente, per il foglio «Chi gioca?». Con un account,
/// <see cref="UserId"/> è il suo id e il foglio la fa sedere con quello; un ospite ha <see cref="UserId"/> null e
/// siede per nome. <see cref="DisplayName"/> è, per un account, il nome del suo profilo (l'etichetta del posto solo
/// se il profilo non ne ha); per un ospite il nome dell'ultima partita insieme, iniziata in <see cref="LastPlayedAt"/>.
/// </summary>
internal record RecentCompanionDto(
    Guid? UserId,
    string DisplayName,
    DateTime LastPlayedAt
);
