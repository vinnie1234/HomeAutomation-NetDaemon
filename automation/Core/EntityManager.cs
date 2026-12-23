using System.Globalization;
using NetDaemon.Extensions.MqttEntityManager;
using EntityCreationOptions = Automation.Interfaces.EntityCreationOptions;

namespace Automation.Core;

public class EntityManager(IMqttEntityManager mqttEntityManager, IHaContext haContext, ILogger<EntityManager> logger) : IEntityManager
{
    public async Task CreateAsync(string entityId, EntityCreationOptions options)
    {
        try
        {
            if (EntityExists(entityId))
            {
                logger.LogDebug("Entity {EntityId} already exists, skipping creation", entityId);
                return;
            }

            var creationOptions = new NetDaemon.Extensions.MqttEntityManager.EntityCreationOptions
            {
                Name = options.Name,
                DeviceClass = options.DeviceClass
            };

            var attributes = new Dictionary<string, object>();
            if (!string.IsNullOrEmpty(options.UnitOfMeasurement))
                attributes["unit_of_measurement"] = options.UnitOfMeasurement;
            if (!string.IsNullOrEmpty(options.Icon))
                attributes["icon"] = options.Icon;
            if (!string.IsNullOrEmpty(options.StateClass))
                attributes["state_class"] = options.StateClass;

            try
            {
                // WaitAsync with a timeout throws a TimeoutException (a cancellation token would throw a
                // TaskCanceledException instead, which the timeout handler below would never see)
                await mqttEntityManager.CreateAsync(entityId, creationOptions, attributes)
                    .WaitAsync(TimeSpan.FromSeconds(10));
                logger.LogInformation("Created entity {EntityId} with name '{Name}'", entityId, options.Name);
            }
            catch (TimeoutException)
            {
                logger.LogWarning("MQTT entity creation timed out for {EntityId}, but entity may still be created", entityId);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to create entity {EntityId} via MQTT", entityId);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to create entity {EntityId}", entityId);
            // Don't throw - allow app to continue
        }
    }

    public void SetState(string entityId, object state, object? attributes = null) =>
        Task.Run(async () =>
        {
            var stateText = state is IFormattable formattable
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : state.ToString()!;
            await mqttEntityManager.SetStateAsync(entityId, stateText);
            ActivityLog.Status(haContext, "Entiteiten", entityId, stateText);
            if (attributes != null) await mqttEntityManager.SetAttributesAsync(entityId, attributes);
            logger.LogDebug("Set state for {EntityId} to {State}", entityId, state);
        }).FireAndForget(logger);

    public bool EntityExists(string entityId)
    {
        try
        {
            return haContext.GetState(entityId) != null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to check whether entity {EntityId} exists", entityId);
            return false;
        }
    }
}