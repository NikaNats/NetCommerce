#nullable enable
using Asp.Versioning;

namespace NetCommerce.Api.Endpoints.Common;

/// <summary>
///     The answers that several endpoints give in the same way: 201 with a Location, and the
///     problem details (RFC 9457) for a missing resource or a request that contradicts itself.
/// </summary>
internal static class ApiResults
{
    /// <summary>Answers 201 with the id of the new resource and its address.</summary>
    /// <param name="httpContext">The current request; its API version is part of the address.</param>
    /// <param name="collection">The collection that holds the resource, for example "products".</param>
    /// <param name="id">The id of the new resource.</param>
    public static IResult CreatedAt(HttpContext httpContext, string collection, Guid id) =>
        Results.Created(LocationOf(httpContext, $"{collection}/{id}"), new CreatedResponse(id));

    /// <summary>The address of a resource under the API version of the current request.</summary>
    public static string LocationOf(HttpContext httpContext, string path)
    {
        var version = httpContext.Features.Get<IApiVersioningFeature>()?.RequestedApiVersion ?? new ApiVersion(1, 0);
        return $"/api/v{version.MajorVersion}/{path}";
    }

    public static IResult NotFound(string detail) =>
        Results.Problem(detail, statusCode: StatusCodes.Status404NotFound);

    public static IResult BadRequest(string detail) =>
        Results.Problem(detail, statusCode: StatusCodes.Status400BadRequest);
}
