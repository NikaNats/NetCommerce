#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Options;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Media.Application.Services;

namespace NetCommerce.Media.Infrastructure.Storage;

public sealed class AzureBlobStorageService : IStorageService
{
    private readonly BlobServiceClient _blobServiceClient;
    private readonly AzureBlobOptions _options;

    public AzureBlobStorageService(
        BlobServiceClient blobServiceClient,
        IOptions<AzureBlobOptions> options)
    {
        _blobServiceClient = blobServiceClient;
        _options = options.Value;
    }

    public async Task<Result<string>> UploadAsync(
        Stream fileStream,
        string fileName,
        string contentType,
        string folder,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Buffer non-seekable streams first so header bytes survive
            // inspection and the real length is what the 10MB cap checks.
            fileStream = await ImageInspector.EnsureSeekableAsync(fileStream, cancellationToken);

            // 1. Magic-Byte Validation & MIME Detection
            var validationResult = await ImageInspector.ValidateAsync(fileStream, fileStream.Length, cancellationToken);
            if (!validationResult.IsSuccess)
                return Result.Failure<string>(validationResult.Error);

            var validatedImage = validationResult.Value;

            // 2. Resolve Container Client (Direct access without redundant CreateIfNotExists call on every upload)
            var containerClient = _blobServiceClient.GetBlobContainerClient(_options.ContainerName);
            // SECURITY: sanitize the caller-supplied folder (drops ".."/"." segments),
            // previously "../" reached the blob key.
            var key = GenerateSafeKey(ImageInspector.SanitizeFolder(folder), validatedImage.SafeFileName);
            var blobClient = containerClient.GetBlobClient(key);

            var blobHttpHeaders = new BlobHttpHeaders
            {
                ContentType = validatedImage.MimeType // True detected MIME type
            };

            // 3. Upload Stream
            await blobClient.UploadAsync(
                fileStream,
                new BlobUploadOptions { HttpHeaders = blobHttpHeaders },
                cancellationToken);

            return Result.Success(key);
        }
        catch (Exception ex)
        {
            return Result.Failure<string>(Error.Failure("Storage.Upload.Failed", ex.Message));
        }
    }

    /// <summary>
    ///     Refused on purpose. An Azure upload link cannot fix the type the file is stored with:
    ///     whoever holds it could store an HTML page and have the photo host serve it.
    /// </summary>
    public Task<Result<PresignedUploadUrl>> GetPresignedUploadUrlAsync(
        string fileName,
        string contentType,
        string folder,
        TimeSpan expiry,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Failure<PresignedUploadUrl>(new Error(
            "Storage.PresignedUrl.NotSupported",
            "Upload links are not available with Azure storage. Send the file to POST /api/v1/media/upload.",
            StatusCode: 422)));

    public async Task<Result> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            var containerClient = _blobServiceClient.GetBlobContainerClient(_options.ContainerName);
            var blobClient = containerClient.GetBlobClient(key);
            await blobClient.DeleteIfExistsAsync(cancellationToken: cancellationToken);
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure(Error.Failure("Storage.Delete.Failed", ex.Message));
        }
    }

    public string GetPublicUrl(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;

        if (!string.IsNullOrEmpty(_options.BaseUrl))
            return $"{_options.BaseUrl.TrimEnd('/')}/{key.TrimStart('/')}";

        var containerClient = _blobServiceClient.GetBlobContainerClient(_options.ContainerName);
        return containerClient.GetBlobClient(key).Uri.ToString();
    }

    private static string GenerateSafeKey(string folder, string safeFileName)
    {
        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var sanitizedFolder = folder.Trim('/').Replace('\\', '/');
        return $"{sanitizedFolder}/{timestamp}/{safeFileName}";
    }
}

public class AzureBlobOptions
{
    public const string SectionName = "AzureBlob";
    public string ContainerName { get; set; } = "media";
    public string? BaseUrl { get; set; }
}
