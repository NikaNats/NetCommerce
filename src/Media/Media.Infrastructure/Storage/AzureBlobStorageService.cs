#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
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
            // matching the presigned-URL path; previously "../" reached the blob key.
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

    public async Task<Result<PresignedUploadUrl>> GetPresignedUploadUrlAsync(
        string fileName,
        string contentType,
        string folder,
        TimeSpan expiry,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // SECURITY: constrain the declaration to the image allowlist
            // (mirrors S3 + the direct-upload sniffing). The SAS is minted
            // without seeing bytes, so caller-supplied names/types are never
            // trusted verbatim — HTML/SVG presigns are refused outright.
            var presignValidation = ImageInspector.ValidatePresignedUpload(fileName, contentType);
            if (!presignValidation.IsSuccess)
                return Result.Failure<PresignedUploadUrl>(presignValidation.Error);

            var validatedImage = presignValidation.Value;

            // SECURITY: clamp caller-supplied expiry to [1min, 15min] (mirrors the S3
            // implementation) so vendors cannot mint long-lived upload SAS URLs.
            var effectiveExpiry = expiry < TimeSpan.FromMinutes(1)
                ? TimeSpan.FromMinutes(1)
                : expiry > TimeSpan.FromMinutes(15) ? TimeSpan.FromMinutes(15) : expiry;

            var containerClient = _blobServiceClient.GetBlobContainerClient(_options.ContainerName);
            var key = GenerateSafeKey(ImageInspector.SanitizeFolder(folder), validatedImage.SafeFileName);
            var blobClient = containerClient.GetBlobClient(key);

            var sasBuilder = new BlobSasBuilder
            {
                BlobContainerName = _options.ContainerName,
                BlobName = key,
                Resource = "b",
                ExpiresOn = DateTimeOffset.UtcNow.Add(effectiveExpiry),
                // Pin the stored Content-Type to the canonical image MIME.
                ContentType = validatedImage.MimeType
            };
            sasBuilder.SetPermissions(BlobSasPermissions.Write | BlobSasPermissions.Create);

            var sasUri = blobClient.GenerateSasUri(sasBuilder);

            return Result.Success(new PresignedUploadUrl(
                sasUri.ToString(),
                key,
                DateTime.UtcNow.Add(effectiveExpiry)));
        }
        catch (Exception ex)
        {
            return Result.Failure<PresignedUploadUrl>(Error.Failure("Storage.PresignedUrl.Failed", ex.Message));
        }
    }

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

    public async Task<Result<Stream>> DownloadAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            var containerClient = _blobServiceClient.GetBlobContainerClient(_options.ContainerName);
            var blobClient = containerClient.GetBlobClient(key);
            var response = await blobClient.DownloadStreamingAsync(cancellationToken: cancellationToken);
            return Result.Success(response.Value.Content);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return Result.Failure<Stream>(Error.NotFound("Storage.File.NotFound", $"File not found: {key}"));
        }
        catch (Exception ex)
        {
            return Result.Failure<Stream>(Error.Failure("Storage.Download.Failed", ex.Message));
        }
    }

    public Result<string> GetSignedUrl(string key, TimeSpan expiry)
    {
        try
        {
            var containerClient = _blobServiceClient.GetBlobContainerClient(_options.ContainerName);
            var blobClient = containerClient.GetBlobClient(key);

            var sasBuilder = new BlobSasBuilder
            {
                BlobContainerName = _options.ContainerName,
                BlobName = key,
                Resource = "b",
                ExpiresOn = DateTimeOffset.UtcNow.Add(expiry)
            };
            sasBuilder.SetPermissions(BlobSasPermissions.Read);

            var sasUri = blobClient.GenerateSasUri(sasBuilder);
            return Result.Success(sasUri.ToString());
        }
        catch (Exception ex)
        {
            return Result.Failure<string>(Error.Failure("Storage.SignedUrl.Failed", ex.Message));
        }
    }

    private static string GenerateSafeKey(string folder, string safeFileName)
    {
        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var sanitizedFolder = folder.Trim('/').Replace('\\', '/');
        return $"{sanitizedFolder}/{timestamp}/{safeFileName}";
    }

    private static string SanitizeFileName(string fileName)
    {
        var nameOnly = Path.GetFileName(fileName);
        var invalidChars = Path.GetInvalidFileNameChars();
        var sanitized = string.Join("_", nameOnly.Split(invalidChars, StringSplitOptions.RemoveEmptyEntries));
        return sanitized.ToLowerInvariant();
    }
}

public class AzureBlobOptions
{
    public const string SectionName = "AzureBlob";
    public string ContainerName { get; set; } = "media";
    public string? BaseUrl { get; set; }
}
