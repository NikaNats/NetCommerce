#nullable enable
using Microsoft.AspNetCore.Http;
using NetCommerce.Api.Middleware;
using Shouldly;

namespace NetCommerce.Integration.Tests.Api;

public sealed class CorrelationIdMiddlewareTests
{
    [Theory]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("order:42_retry.1")]
    public void PlainId_OfTheCaller_IsKept(string id) => Resolve(id).ShouldBe(id);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("id with spaces")]
    [InlineData("id\nINFO forged log line")]
    [InlineData("<script>")]
    public void AnythingElse_IsReplaced(string? id) => Guid.TryParse(Resolve(id), out _).ShouldBeTrue();

    [Fact]
    public void EndlessId_IsReplaced() => Resolve(new string('a', 129)).Length.ShouldBe(36);

    private static string Resolve(string? id)
    {
        var context = new DefaultHttpContext();
        if (id is not null) context.Request.Headers["X-Correlation-ID"] = id;
        return CorrelationIdMiddleware.GetOrCreateCorrelationId(context);
    }
}
