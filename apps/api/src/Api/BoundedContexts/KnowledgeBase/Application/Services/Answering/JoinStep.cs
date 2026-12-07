namespace Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// Un passo del raccordo: la riga da togliere dalla fine della parte mostrata, se c'è, e il testo da accodare.
/// </summary>
internal readonly record struct JoinStep(string? Replace, string Text)
{
    internal static JoinStep Nothing => new(null, string.Empty);
}
