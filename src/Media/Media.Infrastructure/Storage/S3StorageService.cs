using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using NetCommerce.Media.Application.Services;
using NetCommerce.Kernel.Core.Results;

namespace NetCommerce.Media.Infrastructure.Storage;

/// <summary>
///     S3-compatible storage service (works with AWS S3 and MinIO).
/// </summary>
public sealed class S3StorageService : IStorageService
{
    private readonly S3Options _options;
    private readonly IAmazonS3 _s3Client;

    public S3StorageService(IAmazonS3 s3Client, IOptions<S3Options> options)
    {
        _s3Client = s3Client;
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
            // SECURITY: same validation as the Azure implementation - magic-byte
            // inspection, 10MB cap, server-detected MIME type, and a server-generated
            // file name (guid + detected extension). Previously the caller-supplied
            // content type and file name were stored verbatim, letting a vendor store
            // arbitrary HTML/SVG content under a public CDN URL.
            // Buffer non-seekable streams first: header bytes must survive
            // inspection and the real length (not an assumed MaxSizeBytes-1)
            // must be what the 10MB cap checks.
            fileStream = await ImageInspector.EnsureSeekableAsync(fileStream, cancellationToken);
            var validationResult = await ImageInspector.ValidateAsync(fileStream, fileStream.Length, cancellationToken);
            if (!validationResult.IsSuccess)
                return Result.Failure<string>(validationResult.Error);

            var validatedImage = validationResult.Value;
            // SECURITY: sanitize the caller-supplied folder (drops ".."/"." segments),
            // matching the presigned-URL path; previously "../" reached the object key.
            var key = GenerateKey(ImageInspector.SanitizeFolder(folder), validatedImage.SafeFileName);

            var request = new PutObjectRequest
            {
                BucketName = _options.BucketName,
                Key = key,
                InputStream = fileStream,
                ContentType = validatedImage.MimeType,
                // Sent in one piece. The SDK's default splits the file into signed chunks, which
                // S3-compatible stores other than Amazon refuse or save as part of the picture.
                UseChunkEncoding = false
            };

            await _s3Client.PutObjectAsync(request, cancellationToken);

            return Result.Success(key);
        }
        catch (Exception ex)
        {
            return Result.Failure<string>(
                Error.Failure("Storage.Upload.Failed", ex.Message));
        }
    }

    /// <summary>Hard cap for presigned upload URLs, regardless of caller-requested expiry.</summary>
    private static readonly TimeSpan MaxPresignExpiry = TimeSpan.FromMinutes(15);

    public async Task<Result<PresignedUploadUrl>> GetPresignedUploadUrlAsync(
        string fileName,
        string contentType,
        string folder,
        TimeSpan expiry,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // SECURITY: presigned URLs skip content inspection entirely, so
            // the declaration is constrained to the image allowlist and the
            // stored Content-Type is pinned to the canonical image MIME —
            // a vendor can no longer presign an HTML/SVG upload onto the CDN.
            var presignValidation = ImageInspector.ValidatePresignedUpload(fileName, contentType);
            if (!presignValidation.IsSuccess)
                return Result.Failure<PresignedUploadUrl>(presignValidation.Error);

            var validatedImage = presignValidation.Value;

            // SECURITY: never honor unbounded caller-supplied expiry (a vendor could
            // mint effectively non-expiring upload URLs). Clamp to [1min, 15min].
            var effectiveExpiry = expiry < TimeSpan.FromMinutes(1)
                ? TimeSpan.FromMinutes(1)
                : expiry > MaxPresignExpiry ? MaxPresignExpiry : expiry;

            var key = GenerateKey(ImageInspector.SanitizeFolder(folder), validatedImage.SafeFileName);

            var request = new GetPreSignedUrlRequest
            {
                BucketName = _options.BucketName,
                Key = key,
                Verb = HttpVerb.PUT,
                Expires = DateTime.UtcNow.Add(effectiveExpiry),
                ContentType = validatedImage.MimeType
            };

            var url = await _s3Client.GetPreSignedURLAsync(request);

            return Result.Success(new PresignedUploadUrl(
                url,
                key,
                DateTime.UtcNow.Add(effectiveExpiry)));
        }
        catch (Exception ex)
        {
            return Result.Failure<PresignedUploadUrl>(
                Error.Failure("Storage.Presign.Failed", ex.Message));
        }
    }

    public async Task<Result> DeleteAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var request = new DeleteObjectRequest
            {
                BucketName = _options.BucketName,
                Key = key
            };

            await _s3Client.DeleteObjectAsync(request, cancellationToken);

            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure(
                Error.Failure("Storage.Delete.Failed", ex.Message));
        }
    }

    public string GetPublicUrl(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return string.Empty;

        return $"{_options.CdnBaseUrl.TrimEnd('/')}/{key.TrimStart('/')}";
    }

    private static string GenerateKey(string folder, string fileName)
    {
        var uniqueId = Guid.NewGuid().ToString("N")[..8];
        var sanitizedFileName = SanitizeFileName(fileName);
        return $"{folder.Trim('/')}/{uniqueId}-{sanitizedFileName}";
    }

    private static string SanitizeFileName(string fileName)
    {
        return fileName
            .Replace(" ", "-")
            .Replace("'", "")
            .Replace("\"", "")
            .ToLowerInvariant();
    }
}

public class S3Options
{
    public const string SectionName = "Storage";

    public string Endpoint { get; set; } = string.Empty;
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public string BucketName { get; set; } = string.Empty;
    public string CdnBaseUrl { get; set; } = string.Empty;
    public bool ForcePathStyle { get; set; } = true; // Required for MinIO
}