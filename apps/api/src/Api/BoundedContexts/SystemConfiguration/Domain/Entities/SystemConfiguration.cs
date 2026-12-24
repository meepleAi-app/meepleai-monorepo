using Api.BoundedContexts.SystemConfiguration.Domain.Events;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.SharedKernel.Domain.Entities;
using SystemConfigurationAggregate = Api.BoundedContexts.SystemConfiguration.Domain.Entities.SystemConfiguration;

namespace Api.BoundedContexts.SystemConfiguration.Domain.Entities;

/// <summary>
/// SystemConfiguration aggregate root representing a system configuration entry.
/// Made public to enable Moq proxy generation for IConfigurationRepository in tests (Issue #2188).
/// </summary>
public sealed class SystemConfiguration : AggregateRoot<Guid>
{
    public ConfigKey Key { get; private set; }
    public string Value { get; private set; }
    public string ValueType { get; private set; } // "string", "int", "bool", "json"
    public string? Description { get; private set; }
    public string Category { get; private set; }
    public bool IsActive { get; private set; }
    public bool RequiresRestart { get; private set; }
    public string Environment { get; private set; } // "Development", "Production", "All"
    public int Version { get; private set; }
    public string? PreviousValue { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    /// <summary>L'admin che ha creato la configurazione. <c>null</c> quando il suo account è stato cancellato (#5369).</summary>
    public Guid? CreatedByUserId { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public DateTime? LastToggledAt { get; private set; }

#pragma warning disable CS8618
    private SystemConfiguration() : base() { }
#pragma warning restore CS8618

    public SystemConfiguration(
        Guid id,
        ConfigKey key,
        string value,
        string valueType,
        Guid? createdByUserId,
        string? description = null,
        string category = "General",
        string environment = "All",
        bool requiresRestart = false) : base(id)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Value cannot be empty", nameof(value));

        if (string.IsNullOrWhiteSpace(valueType))
            throw new ArgumentException("ValueType cannot be empty", nameof(valueType));

        Key = key ?? throw new ArgumentNullException(nameof(key));
        Value = value;
        ValueType = valueType;
        Description = description;
        Category = category;
        Environment = environment;
        RequiresRestart = requiresRestart;
        IsActive = true;
        Version = 1;
        CreatedAt = DateTime.UtcNow;
        UpdatedAt = CreatedAt;
        CreatedByUserId = createdByUserId;

        // Raise domain event
        AddDomainEvent(new ConfigurationCreatedEvent(
            configurationId: id,
            key: key,
            value: value,
            valueType: valueType,
            category: category,
            environment: environment,
            requiresRestart: requiresRestart,
            createdByUserId: createdByUserId
        ));
    }

    /// <summary>
    /// Ricostituisce una configurazione letta dal database, così com'è (#4608).
    /// </summary>
    /// <remarks>
    /// Solo per il repository. Il costruttore pubblico è quello di una configurazione NUOVA: solleva
    /// <see cref="ConfigurationCreatedEvent"/> e imposta versione 1 e data ad "adesso". Usato per ricostruire una
    /// riga, ogni aggregato letto portava già un «creata» e <c>UpdateAsync</c> lo consegnava al collector insieme
    /// all'evento vero: l'audit registrava una creazione falsa a ogni modifica.
    /// Nessun evento, quindi, e nessuna validazione dei valori: la riga è già stata scritta.
    /// <b>Il limite</b>: la chiave no. Il chiamante la passa già come <see cref="ConfigKey"/>, e il repository la
    /// costruisce con <c>new ConfigKey(entity.Key)</c>, che valida (non vuota, al massimo 200 caratteri, solo lettere,
    /// cifre e <c>: _ - .</c>). Una chiave storica che non rispetta queste regole fa fallire la lettura della riga.
    /// </remarks>
    internal static SystemConfiguration Reconstitute(
        Guid id,
        ConfigKey key,
        string value,
        string valueType,
        string? description,
        string category,
        bool isActive,
        bool requiresRestart,
        string environment,
        int version,
        string? previousValue,
        DateTime createdAt,
        DateTime updatedAt,
        Guid? createdByUserId,
        Guid? updatedByUserId,
        DateTime? lastToggledAt) => new()
        {
            Id = id,
            Key = key,
            Value = value,
            ValueType = valueType,
            Description = description,
            Category = category,
            IsActive = isActive,
            RequiresRestart = requiresRestart,
            Environment = environment,
            Version = version,
            PreviousValue = previousValue,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            CreatedByUserId = createdByUserId,
            UpdatedByUserId = updatedByUserId,
            LastToggledAt = lastToggledAt,
        };

    /// <param name="newValue">The new value.</param>
    /// <param name="updatedByUserId">Who changes it; <c>null</c> when a job does (#5515: there is no system user).</param>
    public void UpdateValue(string newValue, Guid? updatedByUserId)
    {
        if (string.IsNullOrWhiteSpace(newValue))
            throw new ArgumentException("Value cannot be empty", nameof(newValue));

        var previousValue = Value;
        PreviousValue = Value;
        Value = newValue;
        Version++;
        UpdatedAt = DateTime.UtcNow;
        UpdatedByUserId = updatedByUserId;

        // Raise domain event
        AddDomainEvent(new ConfigurationUpdatedEvent(
            configurationId: Id,
            key: Key,
            previousValue: previousValue,
            newValue: newValue,
            version: Version,
            updatedByUserId: updatedByUserId
        ));
    }

    public void Activate()
    {
        if (!IsActive)
        {
            IsActive = true;
            LastToggledAt = DateTime.UtcNow;
            UpdatedAt = DateTime.UtcNow;

            // Raise domain event
            AddDomainEvent(new ConfigurationToggledEvent(
                configurationId: Id,
                key: Key,
                isActive: true,
                toggledByUserId: UpdatedByUserId ?? CreatedByUserId
            ));
        }
    }

    public void Deactivate()
    {
        if (IsActive)
        {
            IsActive = false;
            LastToggledAt = DateTime.UtcNow;
            UpdatedAt = DateTime.UtcNow;

            // Raise domain event
            AddDomainEvent(new ConfigurationToggledEvent(
                configurationId: Id,
                key: Key,
                isActive: false,
                toggledByUserId: UpdatedByUserId ?? CreatedByUserId
            ));
        }
    }

    public void Rollback(Guid rolledBackByUserId)
    {
        if (string.IsNullOrEmpty(PreviousValue))
            throw new InvalidOperationException("No previous value to rollback to");

        var currentValue = Value;
        var temp = Value;
        Value = PreviousValue;
        PreviousValue = temp;
        Version++;
        UpdatedAt = DateTime.UtcNow;
        UpdatedByUserId = rolledBackByUserId;

        // Raise domain event (rollback is a type of update)
        AddDomainEvent(new ConfigurationUpdatedEvent(
            configurationId: Id,
            key: Key,
            previousValue: currentValue,
            newValue: Value,
            version: Version,
            updatedByUserId: rolledBackByUserId
        ));
    }

    /// <summary>
    /// Marks the configuration for deletion and raises a domain event.
    /// Call this before removing the entity from the repository.
    /// </summary>
    public void MarkAsDeleted()
    {
        AddDomainEvent(new ConfigurationDeletedEvent(
            configurationId: Id,
            key: Key,
            category: Category,
            environment: Environment
        ));
    }
}
