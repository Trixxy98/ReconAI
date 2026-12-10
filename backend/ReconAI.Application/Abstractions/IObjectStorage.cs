namespace ReconAI.Application.Abstractions;

/// <summary>Private object storage. Keys are built by the application and always start with the tenant.</summary>
public interface IObjectStorage
{
    Task PutAsync(string key, Stream content, string contentType, CancellationToken ct);

    /// <exception cref="FileNotFoundException">No object with this key.</exception>
    Task<Stream> GetAsync(string key, CancellationToken ct);

    Task DeleteAsync(string key, CancellationToken ct);
}

/// <summary>Storage is not configured or not reachable. The API maps this to 503.</summary>
public sealed class StorageUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
