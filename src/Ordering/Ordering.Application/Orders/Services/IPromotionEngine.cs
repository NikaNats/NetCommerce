namespace NetCommerce.Ordering.Application.Orders.Services;

/// <summary>
///     Promotion engine that evaluates active business rules and calculates discounts.
///     This service is architected to eventually move to a dedicated Pricing module.
/// </summary>
public interface IPromotionEngine
{
    /// <summary>
    ///     Calculates the discount amount for a product based on active promotions.
    /// </summary>
    /// <param name="productId">The product identifier.</param>
    /// <param name="basePrice">The base price before discount.</param>
    /// <param name="quantity">The quantity being purchased.</param>
    /// <param name="customerId">The customer identifier for personalized promotions.</param>
    /// <param name="couponCode">Optional coupon code for additional discounts.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Total discount amount to be applied.</returns>
    Task<PromotionResult> CalculateDiscountAsync(
        Guid productId,
        decimal basePrice,
        int quantity,
        Guid customerId,
        string? couponCode = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Validates a customer-entered coupon before checkout prices with it.
    ///     Unknown codes must be rejected rather than silently priced at full
    ///     price (the customer would be charged without the discount they were
    ///     shown/expect). Default: every code is accepted with no restriction,
    ///     so engines that do their own validation keep working.
    /// </summary>
    CouponValidation ValidateCoupon(string couponCode) => CouponValidation.Valid(firstOrderOnly: false);
}

/// <summary>
///     Outcome of <see cref="IPromotionEngine.ValidateCoupon"/>.
/// </summary>
/// <param name="IsKnown">The code exists in the active coupon table.</param>
/// <param name="FirstOrderOnly">The code may only be redeemed on a customer's first order.</param>
public sealed record CouponValidation(bool IsKnown, bool FirstOrderOnly)
{
    public static CouponValidation Unknown() => new(false, false);

    public static CouponValidation Valid(bool firstOrderOnly) => new(true, firstOrderOnly);
}

/// <summary>
///     Result of a promotion calculation including audit information.
/// </summary>
public sealed record PromotionResult(
    decimal DiscountAmount,
    string? AppliedPromotionName,
    string? CouponCode)
{
    /// <summary>
    ///     Creates a result with no discount.
    /// </summary>
    public static PromotionResult NoDiscount()
    {
        return new PromotionResult(0, null, null);
    }

    /// <summary>
    ///     Creates a result with a discount.
    /// </summary>
    public static PromotionResult WithDiscount(
        decimal discountAmount,
        string promotionName,
        string? couponCode = null)
    {
        return new PromotionResult(discountAmount, promotionName, couponCode);
    }
}
