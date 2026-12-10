using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ReconAI.Application.Abstractions;

namespace ReconAI.Infrastructure.Storage;

public sealed class StorageOptions
{
    public const string Section = "Storage";

    /// <summary>S3-compatible endpoint, e.g. http://seaweedfs:8333. Empty = storage disabled.</summary>
    public string? ServiceUrl { get; set; }
    public string Bucket { get; set; } = "reconai-documents";
    public string? AccessKey { get; set; }
    public string? SecretKey { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ServiceUrl) && !string.IsNullOrWhiteSpace(AccessKey) && !string.IsNullOrWhiteSpace(SecretKey);
}

/// <summary>
/// Object storage over the S3 protocol. Used with self-hosted SeaweedFS; any S3-compatible store works.
/// Objects are private: no ACLs are set and the bucket has no public policy.
/// </summary>
public sealed class S3ObjectStorage(IOptions<StorageOptions> options, ILogger<S3ObjectStorage> logger) : IObjectStorage, IDisposable
{
    private readonly StorageOptions _o = options.Value;
    private readonly Lazy<AmazonS3Client> _client = new(() => new AmazonS3Client(
        new BasicAWSCredentials(options.Value.AccessKey, options.Value.SecretKey),
        new AmazonS3Config
        {
            ServiceURL = options.Value.ServiceUrl,
            ForcePathStyle = true,             // SeaweedFS serves buckets as paths, not subdomains
            AuthenticationRegion = "us-east-1", // required by the signer; not an AWS region in use
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        }));

    private AmazonS3Client Client => _o.IsConfigured
        ? _client.Value
        : throw new StorageUnavailableException("Object storage is not configured (Storage:ServiceUrl, AccessKey, SecretKey).");

    public async Task EnsureBucketAsync(CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await Client.PutBucketAsync(new PutBucketRequest { BucketName = _o.Bucket }, ct);
                logger.LogInformation("Created storage bucket {Bucket}", _o.Bucket);
                return;
            }
            catch (AmazonS3Exception e) when (e.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
            {
                return;
            }
            catch (Exception e) when (attempt < 10 && e is not OperationCanceledException)
            {
                logger.LogWarning("Storage not ready ({Message}); retrying", e.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken ct)
    {
        try
        {
            await Client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = _o.Bucket, Key = key, InputStream = content, ContentType = contentType, AutoCloseStream = false,
            }, ct);
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw new StorageUnavailableException("Could not store the file.", e);
        }
    }

    public async Task<Stream> GetAsync(string key, CancellationToken ct)
    {
        try
        {
            var response = await Client.GetObjectAsync(_o.Bucket, key, ct);
            return response.ResponseStream;
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            throw new FileNotFoundException("Stored object not found.", key);
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw new StorageUnavailableException("Could not read the file.", e);
        }
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        try { await Client.DeleteObjectAsync(_o.Bucket, key, ct); }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw new StorageUnavailableException("Could not delete the file.", e);
        }
    }

    public void Dispose()
    {
        if (_client.IsValueCreated) _client.Value.Dispose();
    }
}
