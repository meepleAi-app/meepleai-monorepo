using Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant;
using Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant.Confirmation;
using Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant.Evaluation;
using Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant.Rules;
using Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant.Turn;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.SessionAssistant;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.DependencyInjection;

/// <summary>ADR-097: i servizi dell'assistente in partita, in un posto solo e verificabile da un test.</summary>
internal static class SessionAssistantServiceExtensions
{
    public static IServiceCollection AddSessionAssistant(this IServiceCollection services)
    {
        services.AddScoped<IAssistantChatClientFactory, AssistantChatClientFactory>();
        services.AddScoped<IAssistantPlayerMatcher, AssistantPlayerMatcher>();
        services.AddScoped<SessionAssistantEvaluator>();
        services.AddScoped<SessionAssistantAvailability>();
        // #5420: la quota del piano per i turni, letta dal turno e dal pannello.
        services.AddScoped<AssistantTurnQuota>();
        services.AddScoped<AssistantTurnRunner>();
        // #4411: cerca_regole, con l'accesso e il tier della chat sulle regole.
        services.AddScoped<IAssistantRuleSourceFactory, AssistantRuleSourceFactory>();
        // Singleton: non ha stato e apre uno scope per ogni scrittura.
        services.AddSingleton<IAssistantProposalApplier, LiveSessionProposalApplier>();
        services.AddScoped<IAssistantSessionDirectory, LiveSessionAssistantDirectory>();
        // #4729: il pannello dice se il gioco ha un regolamento da consultare.
        services.AddScoped<IAssistantRulesReadiness, LiveSessionRulesReadiness>();
        services.AddScoped<IToolCallingModelCatalog, CatalogToolCallingModels>();
        return services;
    }
}
