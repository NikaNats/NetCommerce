using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Ordering.Domain.Orders;

/// <summary>
///     Shipping address value object.
/// </summary>
public sealed class ShippingAddress : ValueObject
{
    private ShippingAddress(
        string recipientName,
        string street,
        string city,
        string state,
        string country,
        string postalCode,
        string phone)
    {
        RecipientName = recipientName;
        Street = street;
        City = city;
        State = state;
        Country = country;
        PostalCode = postalCode;
        Phone = phone;
    }

    public string RecipientName { get; }
    public string Street { get; }
    public string City { get; }
    public string State { get; }
    public string Country { get; }
    public string PostalCode { get; }
    public string Phone { get; }

    public static ShippingAddress Create(
        string recipientName,
        string street,
        string city,
        string state,
        string country,
        string postalCode,
        string phone)
    {
        if (string.IsNullOrWhiteSpace(recipientName))
            throw new ArgumentException("Recipient name is required", nameof(recipientName));
        if (string.IsNullOrWhiteSpace(street))
            throw new ArgumentException("Street is required", nameof(street));
        if (string.IsNullOrWhiteSpace(city))
            throw new ArgumentException("City is required", nameof(city));
        if (string.IsNullOrWhiteSpace(country))
            throw new ArgumentException("Country is required", nameof(country));

        // Store the ISO code when the input is recognisable ("Georgia", "usa"),
        // so couriers, tax and shipping rates all see the same value. Anything
        // else is kept as typed: checkout rejects it before an order is built
        // (CreateOrderHandler), and shadow orders carry a placeholder.
        var normalizedCountry = CountryCodes.TryNormalize(country, out var iso2) ? iso2 : country.Trim();

        return new ShippingAddress(
            recipientName.Trim(),
            street.Trim(),
            city.Trim(),
            state?.Trim() ?? string.Empty,
            normalizedCountry,
            postalCode?.Trim() ?? string.Empty,
            phone?.Trim() ?? string.Empty);
    }

    /// <summary>Placeholder written over erased personal fields.</summary>
    public const string RedactedValue = "[erased]";

    /// <summary>
    ///     Copy with the recipient, street and phone erased. Country, city,
    ///     state and postal code are kept for tax and accounting records.
    /// </summary>
    public static ShippingAddress Redacted(ShippingAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return new ShippingAddress(
            RedactedValue,
            RedactedValue,
            address.City,
            address.State,
            address.Country,
            address.PostalCode,
            string.Empty);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return RecipientName;
        yield return Street;
        yield return City;
        yield return State;
        yield return Country;
        yield return PostalCode;
        yield return Phone;
    }
}

/// <summary>
///     Billing address value object.
/// </summary>
public sealed class BillingAddress : ValueObject
{
    private BillingAddress(
        string name,
        string street,
        string city,
        string state,
        string country,
        string postalCode)
    {
        Name = name;
        Street = street;
        City = city;
        State = state;
        Country = country;
        PostalCode = postalCode;
    }

    public string Name { get; }
    public string Street { get; }
    public string City { get; }
    public string State { get; }
    public string Country { get; }
    public string PostalCode { get; }

    public static BillingAddress Create(
        string name,
        string street,
        string city,
        string state,
        string country,
        string postalCode)
    {
        return new BillingAddress(
            name?.Trim() ?? string.Empty,
            street?.Trim() ?? string.Empty,
            city?.Trim() ?? string.Empty,
            state?.Trim() ?? string.Empty,
            country?.Trim() ?? string.Empty,
            postalCode?.Trim() ?? string.Empty);
    }

    /// <summary>
    ///     Copy with the name and street erased. Country, city, state and
    ///     postal code are kept for tax and accounting records.
    /// </summary>
    public static BillingAddress Redacted(BillingAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return new BillingAddress(
            ShippingAddress.RedactedValue,
            ShippingAddress.RedactedValue,
            address.City,
            address.State,
            address.Country,
            address.PostalCode);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Name;
        yield return Street;
        yield return City;
        yield return State;
        yield return Country;
        yield return PostalCode;
    }
}
