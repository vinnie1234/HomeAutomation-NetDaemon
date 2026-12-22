using System.Collections.Concurrent;
using System.IO;

namespace Automation.Repository;

/// <summary>
/// Provides methods for data storage and retrieval with in-memory caching.
/// The repository is shared by all apps (singleton), so it caches the JSON instead of the object:
/// every <see cref="Get{T}"/> returns its own copy, and apps can't change each other's data in place.
/// </summary>
public class DataRepository(string dataStoragePath, ILogger logger) : IDataRepository
{
    private readonly ConcurrentDictionary<string, string> _cache = new();
    private readonly Lock _fileLock = new();

    public T? Get<T>(string id) where T : class
    {
        var storageJsonFile = Path.Combine(dataStoragePath, $"{id}_store.json");
        try
        {
            if (!_cache.TryGetValue(id, out var json))
            {
                lock (_fileLock)
                {
                    if (!File.Exists(storageJsonFile))
                        return null;

                    json = File.ReadAllText(storageJsonFile);
                }

                _cache[id] = json;
            }

            return JsonSerializer.Deserialize<T>(json);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Corrupt JSON in storage file {Id}; preserving backup before returning null", id);
            TryBackupCorruptFile(storageJsonFile);
            _cache.TryRemove(id, out _);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error getting storage file {Id}", id);
        }

        return null;
    }

    public void Save<T>(string id, T data)
    {
        try
        {
            var jsonContent = JsonSerializer.Serialize(data);
            var storageJsonFile = Path.Combine(dataStoragePath, $"{id}_store.json");
            var tempFile = $"{storageJsonFile}.tmp";

            lock (_fileLock)
            {
                Directory.CreateDirectory(dataStoragePath);
                File.WriteAllText(tempFile, jsonContent);
                File.Move(tempFile, storageJsonFile, overwrite: true);
                _cache[id] = jsonContent;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error saving storage file {Id}", id);
        }
    }

    private void TryBackupCorruptFile(string storageJsonFile)
    {
        try
        {
            lock (_fileLock)
            {
                if (!File.Exists(storageJsonFile)) return;
                var backup = $"{storageJsonFile}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Move(storageJsonFile, backup, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to preserve backup of corrupt storage file {File}", storageJsonFile);
        }
    }
}
