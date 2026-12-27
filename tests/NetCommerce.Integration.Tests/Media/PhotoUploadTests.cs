using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetCommerce.Media.Application.Services;
using NetCommerce.Media.Infrastructure;
using Shouldly;

namespace NetCommerce.Integration.Tests.Media;

public sealed class PhotoUploadTests
{
    /// <summary>
    ///     A store that knows only plain S3 keeps the body as it arrives. With the SDK's default
    ///     the chunk signatures ended up inside the picture and no browser could show it.
    /// </summary>
    [Fact]
    public async Task TheStoreReceivesTheVeryBytesOfThePhoto()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var received = new ConcurrentQueue<(byte[] Body, IHeaderDictionary Headers)>();
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(
            new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using WebApplication store = builder.Build();
        store.Run(async http =>
        {
            using var body = new MemoryStream();
            await http.Request.Body.CopyToAsync(body, http.RequestAborted);
            received.Enqueue((body.ToArray(), http.Request.Headers));
        });
        await store.StartAsync(ct);

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Endpoint"] = store.Urls.Single(),
            ["Storage:AccessKey"] = "key",
            ["Storage:SecretKey"] = "secret",
            ["Storage:BucketName"] = "photos",
            ["Storage:CdnBaseUrl"] = "https://photos.shop.test"
        }).Build();
        await using ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(configuration)
            .AddSingleton(store.Services.GetRequiredService<IHostEnvironment>())
            .AddMediaModule(configuration)
            .BuildServiceProvider();
        await using AsyncServiceScope scope = services.CreateAsyncScope();

        byte[] photo = [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[200_000]];
        var upload = await scope.ServiceProvider.GetRequiredService<IStorageService>()
            .UploadAsync(new MemoryStream(photo), "lamp.jpg", "image/jpeg", "products", ct);

        upload.IsSuccess.ShouldBeTrue(upload.Error.ToString());
        var (body, headers) = received.ShouldHaveSingleItem();
        body.ShouldBe(photo);
        headers["x-amz-content-sha256"].ToString().ShouldNotStartWith("STREAMING");
        headers.ContainsKey("x-amz-trailer").ShouldBeFalse();
    }
}
