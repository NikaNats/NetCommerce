using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Catalog.Domain.Products;

/// <summary>
///     Product aggregate root - the main entity in the Catalog bounded context.
/// </summary>
public sealed class Product : AggregateRoot<Guid>
{
    private readonly List<ProductAttribute> _attributes = [];
    private readonly List<ProductImage> _images = [];

    private Product()
    {
    }

    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public string Sku { get; private set; } = string.Empty;
    public Money Price { get; private set; } = default!;
    public decimal WeightKg { get; private set; }
    public Guid CategoryId { get; private set; }
    public ProductStatus Status { get; private set; }

    /// <summary>
    ///     Vendor (identity subject) that owns this product. Vendors may change
    ///     only their own products; null means shop-owned (admin only).
    /// </summary>
    public Guid? VendorId { get; private set; }
    public string? SeoTitle { get; private set; }
    public string? SeoDescription { get; private set; }
    public string? Slug { get; private set; }

    public IReadOnlyList<ProductImage> Images => _images.AsReadOnly();
    public IReadOnlyList<ProductAttribute> Attributes => _attributes.AsReadOnly();

    public static Product Create(
        string name,
        string description,
        string sku,
        Money price,
        Guid categoryId,
        decimal weightKg = 0,
        Guid? vendorId = null)
    {
        // The FluentValidation validators for these commands are registered
        // but never executed by the messaging pipeline, so the domain is
        // the only gate on the create path: a zero/negative price would
        // otherwise create (and, via Publish, sell) a free product.
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Product name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Product description is required.", nameof(description));
        if (string.IsNullOrWhiteSpace(sku))
            throw new ArgumentException("SKU is required.", nameof(sku));
        ArgumentNullException.ThrowIfNull(price);
        if (price.Amount <= 0)
            throw new ArgumentException("Price must be greater than zero.", nameof(price));
        if (categoryId == Guid.Empty)
            throw new ArgumentException("Category is required.", nameof(categoryId));
        if (weightKg < 0)
            throw new ArgumentOutOfRangeException(nameof(weightKg), "Weight cannot be negative.");

        var product = new Product
        {
            Id = Guid.NewGuid(),
            Name = name,
            Description = description,
            Sku = sku,
            Price = price,
            WeightKg = weightKg,
            CategoryId = categoryId,
            Status = ProductStatus.Draft,
            Slug = SlugGenerator.Generate(name),
            VendorId = vendorId == Guid.Empty ? null : vendorId
        };

        product.RaiseDomainEvent(new ProductCreatedDomainEvent(product.Id, product.Name, product.Sku));

        return product;
    }

    public void UpdateDetails(string name, string description, string sku)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Product name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Product description is required.", nameof(description));
        if (string.IsNullOrWhiteSpace(sku))
            throw new ArgumentException("SKU is required.", nameof(sku));

        var oldSku = Sku;
        var oldSlug = Slug;

        Name = name;
        Description = description;
        Sku = sku;
        Slug = SlugGenerator.Generate(name);

        RaiseDomainEvent(new ProductUpdatedDomainEvent(Id, Name, oldSku, Sku, oldSlug, Slug));
    }

    public void UpdatePrice(Money newPrice)
    {
        ArgumentNullException.ThrowIfNull(newPrice);
        if (newPrice.Amount <= 0)
            throw new ArgumentException("Price must be greater than zero.", nameof(newPrice));

        var oldPrice = Price;
        Price = newPrice;

        RaiseDomainEvent(new ProductPriceChangedDomainEvent(Id, Sku, Slug, oldPrice, newPrice));
    }

    public void AssignCategory(Guid categoryId)
    {
        CategoryId = categoryId;
    }

    public void UpdateSeo(string? seoTitle, string? seoDescription)
    {
        SeoTitle = seoTitle;
        SeoDescription = seoDescription;
    }

    public void SetWeightKg(decimal weightKg)
    {
        if (weightKg < 0)
            throw new ArgumentOutOfRangeException(nameof(weightKg), "Weight cannot be negative.");

        WeightKg = weightKg;
    }

    public void Publish()
    {
        if (Status == ProductStatus.Published)
            throw new InvalidOperationException("Product is already published");

        // Archived is terminal: resurrecting a withdrawn product by
        // re-publishing would silently put a deliberately removed listing
        // back on sale. Create a fresh product instead.
        if (Status == ProductStatus.Archived)
            throw new InvalidOperationException("Archived products cannot be published.");

        // Intrinsic sellability gate: a product that cannot be priced or
        // identified must never reach the storefront (the API validators
        // that used to promise this never run — see Create).
        if (Price is null || Price.Amount <= 0)
            throw new InvalidOperationException("Product price must be greater than zero before publishing.");
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Sku))
            throw new InvalidOperationException("Product name and SKU are required before publishing.");

        Status = ProductStatus.Published;
        RaiseDomainEvent(new ProductPublishedDomainEvent(Id));
    }

    public void Archive()
    {
        Status = ProductStatus.Archived;
        RaiseDomainEvent(new ProductArchivedDomainEvent(Id));
    }

    public void AddImage(string imageKey, int displayOrder, bool isPrimary = false)
    {
        // Image keys become public CDN URLs verbatim (CdnUrlGenerator), so
        // absolute URLs and traversal segments must never be stored.
        if (string.IsNullOrWhiteSpace(imageKey)
            || imageKey.Contains("://", StringComparison.Ordinal)
            || imageKey.Split('/', '\\').Any(segment => segment == ".."))
            throw new ArgumentException("Invalid image key.", nameof(imageKey));
        if (displayOrder < 0)
            throw new ArgumentOutOfRangeException(nameof(displayOrder), "Display order cannot be negative.");

        if (isPrimary)
            // Remove primary flag from existing images
            foreach (var img in _images.Where(i => i.IsPrimary))
                img.SetPrimary(false);

        var image = new ProductImage(Guid.NewGuid(), imageKey, displayOrder, isPrimary);
        _images.Add(image);

        RaiseDomainEvent(new ProductImagesChangedDomainEvent(Id));
    }

    public void RemoveImage(Guid imageId)
    {
        if (_images.RemoveAll(i => i.Id == imageId) > 0)
            RaiseDomainEvent(new ProductImagesChangedDomainEvent(Id));
    }

    public void AddAttribute(string key, string value, string? displayName = null)
    {
        var attribute = new ProductAttribute(key, value, displayName);
        _attributes.Add(attribute);
    }

    public void RemoveAttribute(string key)
    {
        var attribute = _attributes.FirstOrDefault(a => a.Key == key);
        if (attribute != null) _attributes.Remove(attribute);
    }

    /// <summary>
    ///     Rehydrates a <see cref="Product"/> from a snapshot (e.g., cache deserialization).
    ///     Deliberately raises NO domain events: a cache hit is not a business fact.
    ///     Internal by design — only persistence and caching infrastructure (friend
    ///     assemblies) may bypass the creation invariants enforced by
    ///     <see cref="Create"/>.
    /// </summary>
    internal static Product Rehydrate(
        Guid id,
        string name,
        string description,
        string sku,
        Money price,
        decimal weightKg,
        Guid categoryId,
        ProductStatus status,
        string? seoTitle,
        string? seoDescription,
        string? slug,
        IReadOnlyList<(Guid Id, string ImageKey, int DisplayOrder, bool IsPrimary)> images,
        IReadOnlyList<(string Key, string Value, string? DisplayName)> attributes)
    {
        var product = new Product
        {
            Id = id,
            Name = name,
            Description = description,
            Sku = sku,
            Price = price,
            WeightKg = weightKg,
            CategoryId = categoryId,
            Status = status,
            SeoTitle = seoTitle,
            SeoDescription = seoDescription,
            Slug = slug
        };

        foreach (var image in images)
            product._images.Add(new ProductImage(image.Id, image.ImageKey, image.DisplayOrder, image.IsPrimary));

        foreach (var attribute in attributes)
            product._attributes.Add(new ProductAttribute(attribute.Key, attribute.Value, attribute.DisplayName));

        return product;
    }
}

public enum ProductStatus
{
    Draft = 0,
    Published = 1,
    Archived = 2
}
