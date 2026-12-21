using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.SharedKernel.Domain.Events;

namespace Api.BoundedContexts.SystemConfiguration.Domain.Events;

/// <summary>
/// Domain event raised when a configuration's active status is toggled.
/// </summary>
internal sealed class ConfigurationToggledEvent : DomainEventBase
{
    public Guid ConfigurationId { get; }
    public ConfigKey Key { get; }
    public bool IsActive { get; }
    /// <summary>#5369: <c>null</c> quando l'account di chi l'ha modificata per ultimo è stato cancellato.</summary>
    public Guid? ToggledByUserId { get; }

    public ConfigurationToggledEvent(
        Guid configurationId,
        ConfigKey key,
        bool isActive,
        Guid? toggledByUserId)
    {
        ConfigurationId = configurationId;
        Key = key;
        IsActive = isActive;
        ToggledByUserId = toggledByUserId;
    }
}
