#nullable enable
using NetCommerce.Api.Endpoints.Common;
using NetCommerce.Api.Extensions;
using NetCommerce.Catalog.Application.Products.Queries;
using NetCommerce.Kernel.AspNetCore;
using NetCommerce.Kernel.Core.Results;
using Wolverine;

namespace NetCommerce.Api.Endpoints.Catalog;

/// <summary>
///     Who may change a product and its stock. Vendors may change only their own products,
///     admins may change all of them, and a product without a vendor belongs to the shop.
/// </summary>
internal static class ProductOwnership
{
    /// <returns>Null when the caller may change the product; otherwise the answer to send.</returns>
    public static async Task<IResult?> DenyUnlessManagerAsync(
        Guid productId,
        HttpContext httpContext,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        if (httpContext.User.IsInRole("admin"))
            return null;

        if (!httpContext.User.TryGetCustomerId(out var vendorId))
            return Results.Forbid();

        var owner = await bus.InvokeAsync<Result<ProductOwner>>(new GetProductOwnerQuery(productId), cancellationToken);
        if (!owner.IsSuccess)
            return owner.ToApiResult();

        // Same answer as "not found" for someone else's product, so a vendor
        // cannot probe which product ids exist.
        return owner.Value!.VendorId == vendorId
            ? null
            : ApiResults.NotFound($"Product '{productId}' was not found.");
    }
}
