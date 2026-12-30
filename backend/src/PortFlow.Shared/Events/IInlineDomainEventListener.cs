namespace PortFlow.Shared.Events;

/// <summary>Handles a domain event before its publishing transaction commits.</summary>
public interface IInlineDomainEventListener
{
    bool CanHandle(Type eventType);
    Task HandleAsync(IDomainEvent @event, CancellationToken cancellationToken);
}
