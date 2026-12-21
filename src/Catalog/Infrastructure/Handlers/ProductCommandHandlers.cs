using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Catalog.Application.Products.Commands;
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Catalog.Infrastructure.Persistence;
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Kernel.Core.Results;
using Wolverine;
using Wolverine.Attributes;

namespace NetCommerce.Catalog.Infrastructure.Handlers;

/// <summary>
///     Wolverine handler for CreateProductCommand.
///     Uses static method pattern with method injection.
/// </summary>
[WolverineHandler]
public static class CreateProductHandler
{
    public static async Task<Result<Guid>> HandleAsync(
        CreateProductCommand command,
        CatalogDbContext db,
        IMessageBus bus,
        ILogger<CreateProductCommand> logger,
        CancellationToken cancellationToken)
    {
        // Check if SKU already exists
        var exists = await db.Products.AnyAsync(p => p.Sku == command.Sku, cancellationToken);
        if (exists)
            return Result.Failure<Guid>(
                Error.Conflict($"Product with SKU '{command.Sku}' already exists"));

        // Category must exist: products have no FK to Category, so a random
        // GUID would silently create an orphan that no category page shows
        // and whose delete-category rules are meaningless. (The FluentValidation
        // validators promise these checks but are never executed — see Product.Create.)
        var categoryExists = await db.Categories
            .AnyAsync(c => c.Id == command.CategoryId, cancellationToken);
        if (!categoryExists)
            return Result.Failure<Guid>(Error.NotFound("Category", command.CategoryId));

        if (command.Price <= 0)
            return Result.Failure<Guid>(Error.Validation("Price must be greater than zero."));

        if (string.IsNullOrWhiteSpace(command.Currency) || command.Currency.Trim().Length != 3)
            return Result.Failure<Guid>(Error.Validation("Currency must be a 3-letter ISO code."));

        if (command.WeightKg < 0)
            return Result.Failure<Guid>(Error.Validation("Weight cannot be negative."));

        var price = Money.Create(command.Price, command.Currency);

        var product = Product.Create(
            command.Name,
            command.Description,
            command.Sku,
            price,
            command.CategoryId,
            command.WeightKg,
            command.VendorId);

        db.Products.Add(product);
        await CatalogDomainEvents.PublishAndClearAsync(bus, product);

        logger.LogInformation(
            "Product {ProductId} created with SKU {Sku}",
            product.Id, command.Sku);

        return product.Id;
    }
}

/// <summary>
///     Wolverine handler for UpdateProductCommand.
/// </summary>
[WolverineHandler]
public static class UpdateProductHandler
{
    public static async Task<Result> HandleAsync(
        UpdateProductCommand command,
        CatalogDbContext db,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var product = await db.Products.FindAsync([command.ProductId], cancellationToken);

        if (product is null)
            return Result.Failure(Error.NotFound(nameof(Product), command.ProductId));

        // SKU uniqueness was only enforced at create; without this check the
        // unique index turned a duplicate-SKU update into a 500.
        var skuTaken = await db.Products
            .AnyAsync(p => p.Sku == command.Sku && p.Id != command.ProductId, cancellationToken);
        if (skuTaken)
            return Result.Failure(
                Error.Conflict($"Product with SKU '{command.Sku}' already exists"));

        product.UpdateDetails(command.Name, command.Description, command.Sku);

        if (command.WeightKg.HasValue)
            product.SetWeightKg(command.WeightKg.Value);

        await CatalogDomainEvents.PublishAndClearAsync(bus, product);
        return Result.Success();
    }
}

/// <summary>
///     Wolverine handler for UpdateProductPriceCommand.
/// </summary>
[WolverineHandler]
public static class UpdateProductPriceHandler
{
    public static async Task<Result> HandleAsync(
        UpdateProductPriceCommand command,
        CatalogDbContext db,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var product = await db.Products.FindAsync([command.ProductId], cancellationToken);

        if (product is null)
            return Result.Failure(Error.NotFound(nameof(Product), command.ProductId));

        if (command.NewPrice <= 0)
            return Result.Failure(Error.Validation("Price must be greater than zero."));

        if (string.IsNullOrWhiteSpace(command.Currency) || command.Currency.Trim().Length != 3)
            return Result.Failure(Error.Validation("Currency must be a 3-letter ISO code."));

        var newPrice = Money.Create(command.NewPrice, command.Currency);
        product.UpdatePrice(newPrice);
        await CatalogDomainEvents.PublishAndClearAsync(bus, product);

        return Result.Success();
    }
}

/// <summary>
///     Wolverine handler for PublishProductCommand.
/// </summary>
[WolverineHandler]
public static class PublishProductHandler
{
    public static async Task<Result> HandleAsync(
        PublishProductCommand command,
        CatalogDbContext db,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var product = await db.Products.FindAsync([command.ProductId], cancellationToken);

        if (product is null)
            return Result.Failure(Error.NotFound(nameof(Product), command.ProductId));

        product.Publish();
        await CatalogDomainEvents.PublishAndClearAsync(bus, product);

        return Result.Success();
    }
}

/// <summary>
///     Wolverine handler for AddProductImageCommand.
/// </summary>
[WolverineHandler]
public static class AddProductImageHandler
{
    public static async Task<Result> HandleAsync(
        AddProductImageCommand command,
        CatalogDbContext db,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var product = await db.Products.FindAsync([command.ProductId], cancellationToken);

        if (product is null)
            return Result.Failure(Error.NotFound(nameof(Product), command.ProductId));

        if (string.IsNullOrWhiteSpace(command.ImageKey)
            || command.ImageKey.Contains("://", StringComparison.Ordinal)
            || command.ImageKey.Split('/', '\\').Any(s => s == "..")
            || command.DisplayOrder < 0)
            return Result.Failure(Error.Validation("Invalid image key or display order."));

        product.AddImage(command.ImageKey, command.DisplayOrder, command.IsPrimary);
        await CatalogDomainEvents.PublishAndClearAsync(bus, product);

        return Result.Success();
    }
}

/// <summary>
///     Wolverine handler for ArchiveProductCommand (backs DELETE /products/{id}).
///     Idempotent: archiving an already-archived product is a success no-op so
///     client retries of the DELETE converge instead of erroring.
/// </summary>
[WolverineHandler]
public static class ArchiveProductHandler
{
    public static async Task<Result> HandleAsync(
        ArchiveProductCommand command,
        CatalogDbContext db,
        IMessageBus bus,
        ILogger<ArchiveProductCommand> logger,
        CancellationToken cancellationToken)
    {
        var product = await db.Products.FindAsync([command.ProductId], cancellationToken);

        if (product is null)
            return Result.Failure(Error.NotFound(nameof(Product), command.ProductId));

        if (product.Status != ProductStatus.Archived)
            product.Archive();

        await CatalogDomainEvents.PublishAndClearAsync(bus, product);

        logger.LogInformation(
            "Product {ProductId} archived", command.ProductId);

        return Result.Success();
    }
}
