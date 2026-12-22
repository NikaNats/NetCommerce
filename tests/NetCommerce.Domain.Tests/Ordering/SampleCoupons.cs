using NetCommerce.Ordering.Infrastructure.Services;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>Coupons for tests. The shop itself starts with none.</summary>
internal static class SampleCoupons
{
    public static SimplePromotionEngine Engine() => new(Options());

    public static PromotionOptions Options() => new()
    {
        Coupons = new()
        {
            ["WELCOME10"] = 0.10m,
            ["SAVE20"] = 0.20m,
            ["SUMMER15"] = 0.15m,
            ["FIRSTORDER"] = 0.25m
        },
        CouponNames = new()
        {
            ["WELCOME10"] = "Welcome 10% Off",
            ["SAVE20"] = "Save 20%",
            ["SUMMER15"] = "Summer Sale 15%",
            ["FIRSTORDER"] = "First Order 25% Off"
        },
        FirstOrderOnlyCoupons = ["FIRSTORDER"]
    };
}
