using Microsoft.Extensions.Logging;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Authentication;

namespace Server.Application.Coordinator.Events;

public class CoordinatorEventBus : ICoordinatorEventBus
{
    private readonly ILogger _logger;

    // Each object implements IEventHandler<T> for one or more event types
    private IReadOnlyList<object>? _handlers;

    public CoordinatorEventBus(ILogger logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Sets who gets the events, once. The handlers use the services that publish here, so they are made after
    /// the bus; publishing before this throws, as the event would be lost.
    /// </summary>
    public void Connect(IEnumerable<object> handlers)
    {
        if (_handlers != null)
            throw new InvalidOperationException("The handlers of the event bus are already connected.");
        _handlers = handlers.ToList();
    }

    public async Task PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default)
    {
        var handlers = _handlers
                       ?? throw new InvalidOperationException("The event bus has no handlers connected yet.");
        foreach (var handler in handlers.OfType<IEventHandler<TEvent>>())
        {
            try
            {
                await handler.HandleAsync(evt, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Handling {EventType} by {Handler} failed.", typeof(TEvent).Name,
                    handler.GetType().Name);
            }
        }
    }
}
