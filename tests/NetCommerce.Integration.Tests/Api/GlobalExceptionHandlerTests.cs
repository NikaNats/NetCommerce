#nullable enable
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetCommerce.Api.Middleware;
using NetCommerce.Kernel.AspNetCore;
using NSubstitute;
using Shouldly;

namespace NetCommerce.Integration.Tests.Api;

/// <summary>Outside Development only texts written in this codebase may reach the caller.</summary>
public sealed class GlobalExceptionHandlerTests
{
    [Fact]
    public async Task RuleOfOurs_KeepsItsText()
    {
        var (status, detail) = await HandleAsync(() => throw new InvalidOperationException("SKU already exists"));

        status.ShouldBe(StatusCodes.Status409Conflict);
        detail.ShouldBe("SKU already exists");
    }

    [Fact]
    public async Task ErrorFromALibrary_HidesItsText()
    {
        var (status, detail) = await HandleAsync(() => Array.Empty<int>().Single());

        status.ShouldBe(StatusCodes.Status409Conflict);
        detail.ShouldBe("The request conflicts with the current state. Reload and try again.");
    }

    [Fact]
    public async Task DatabaseSettingInAnArgumentError_StaysOnTheServer()
    {
        var (status, detail) = await HandleAsync(() => _ = new Npgsql.NpgsqlConnectionStringBuilder("Secret Setting=1"));

        status.ShouldBe(StatusCodes.Status400BadRequest);
        detail.ShouldBe("The request is not valid.");
    }

    private static async Task<(int Status, string? Detail)> HandleAsync(Action action)
    {
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns("Production");
        var handler = new GlobalExceptionHandler(
            NullLogger<GlobalExceptionHandler>.Instance,
            environment,
            new ProblemDetailsUriGenerator(Options.Create(new NetCommerce.Kernel.AspNetCore.ProblemDetailsOptions())));
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };

        var exception = Record.Exception(action).ShouldNotBeNull();
        await handler.TryHandleAsync(context, exception, CancellationToken.None);

        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        return (context.Response.StatusCode, body.RootElement.GetProperty("detail").GetString());
    }
}
