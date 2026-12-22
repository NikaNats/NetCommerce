#nullable enable
namespace NetCommerce.Ordering.Infrastructure.Services;

/// <summary>
///     Configurable coupon table backing <see cref="SimplePromotionEngine"/>.
///     Bind from the <c>Ordering:Promotions</c> section
///     (e.g. <c>Ordering__Promotions__Coupons__WELCOME10=0.10</c>).
///     Empty by default: a coupon exists only where someone configured it. Sample codes
///     live in appsettings.Development.json. Active coupons are real money, so Production-like
///     environments must explicitly acknowledge a non-empty table (see validator).
/// </summary>
public sealed class PromotionOptions
{
    public const string SectionName = "Ordering:Promotions";

    /// <summary>
    ///     Coupon code → discount fraction (0.10 = 10% off the line total).
    /// </summary>
    public Dictionary<string, decimal> Coupons { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Coupon code → customer-facing promotion name.
    /// </summary>
    public Dictionary<string, string> CouponNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Coupon codes that may only be redeemed on a customer's FIRST order
    ///     (no earlier order that was not cancelled).
    /// </summary>
    public HashSet<string> FirstOrderOnlyCoupons { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Explicit acknowledgment that the active coupon table has been reviewed
    ///     by marketing/finance for Production use.
    /// </summary>
    public bool AcknowledgedInProduction { get; set; }
}
