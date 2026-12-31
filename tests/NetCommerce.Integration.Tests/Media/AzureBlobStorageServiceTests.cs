using Azure.Storage.Blobs;
using Microsoft.Extensions.Options;
using NetCommerce.Media.Infrastructure.Storage;
using Shouldly;

namespace NetCommerce.Integration.Tests.Media;

public class AzureBlobStorageServiceTests
{
    [Fact]
    public async Task UploadLink_IsRefused_BecauseAzureDoesNotFixTheStoredType()
    {
        // The public account of the storage emulator: with a key the client could sign a link.
        var storage = new AzureBlobStorageService(
            new BlobServiceClient("UseDevelopmentStorage=true"), Options.Create(new AzureBlobOptions()));

        var result = await storage.GetPresignedUploadUrlAsync(
            "photo.png", "image/png", "products", TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Code.ShouldBe("Storage.PresignedUrl.NotSupported");
        result.Error.StatusCode.ShouldBe(422);
    }
}
