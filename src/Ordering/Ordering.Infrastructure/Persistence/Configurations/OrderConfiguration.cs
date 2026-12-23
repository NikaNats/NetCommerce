using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Ordering.Infrastructure.Persistence.Configurations;

public class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    /// <summary>Partial unique index guarding first-order-only coupons.</summary>
    public const string FirstOrderCouponIndexName = "IX_orders_customer_id_first_order_coupon";

    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("orders");

        builder.HasKey(o => o.Id);

        builder.Property(o => o.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(o => o.OrderNumber)
            .HasColumnName("order_number")
            .HasMaxLength(50)
            .IsRequired();

        builder.HasIndex(o => o.OrderNumber)
            .IsUnique();

        builder.Property(o => o.CustomerId)
            .HasColumnName("customer_id")
            .IsRequired();

        // A customer's orders and the shop's orders are both listed newest first.
        builder.HasIndex(o => new { o.CustomerId, o.CreatedAt });
        builder.HasIndex(o => o.CreatedAt);

        // Multi-tenancy support (IMultiTenant)
        builder.Property(o => o.TenantId)
            .HasColumnName("tenant_id")
            .HasMaxLength(100)
            .IsRequired();

        builder.HasIndex(o => o.TenantId)
            .HasDatabaseName("IX_Orders_TenantId");

        // The shop's order list filtered by status.
        builder.HasIndex(o => new { o.Status, o.CreatedAt })
            .HasDatabaseName("IX_Orders_Status_CreatedAt");

        builder.Property(o => o.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        // TotalAmount as owned Money value object
        builder.OwnsOne(o => o.TotalAmount, money =>
        {
            money.Property(m => m.Amount)
                .HasColumnName("total_amount")
                .HasPrecision(18, 2)
                .IsRequired();

            money.Property(m => m.Currency)
                .HasColumnName("total_currency")
                .HasMaxLength(3)
                .IsRequired();
        });

        // Shipping fee charged to the customer (part of TotalAmount).
        builder.OwnsOne(o => o.ShippingCost, money =>
        {
            money.Property(m => m.Amount)
                .HasColumnName("shipping_amount")
                .HasPrecision(18, 2)
                .HasDefaultValue(0m)
                .IsRequired();

            money.Property(m => m.Currency)
                .HasColumnName("shipping_currency")
                .HasMaxLength(3)
                .HasDefaultValue("GEL")
                .IsRequired();
        });
        builder.Navigation(o => o.ShippingCost).IsRequired();

        builder.Property(o => o.ShippingTaxAmount)
            .HasColumnName("shipping_tax_amount")
            .HasPrecision(18, 2)
            .HasDefaultValue(0m)
            .IsRequired();
        builder.Ignore(o => o.TaxAmount);

        builder.Property(o => o.PaymentMethodToken)
            .HasColumnName("payment_method_token")
            .HasMaxLength(255);

        builder.Property(o => o.CouponCode)
            .HasColumnName("coupon_code")
            .HasMaxLength(50);

        builder.Property(o => o.UsedFirstOrderCoupon)
            .HasColumnName("used_first_order_coupon")
            .HasDefaultValue(false)
            .IsRequired();

        // One live first-order-coupon redemption per customer. Cancelled
        // orders drop out of the filter, so the coupon becomes usable again.
        // The application check in CreateOrderHandler gives the friendly
        // error; this index closes the race between two concurrent checkouts.
        builder.HasIndex(o => o.CustomerId, FirstOrderCouponIndexName)
            .IsUnique()
            .HasFilter("used_first_order_coupon AND status <> 'Cancelled'");

        builder.Property(o => o.CustomerEmail)
            .HasColumnName("customer_email")
            .HasMaxLength(Order.MaxEmailLength);

        builder.Property(o => o.CustomerName)
            .HasColumnName("customer_name")
            .HasMaxLength(Order.MaxCustomerNameLength);

        builder.Property(o => o.Language)
            .HasColumnName("language")
            .HasMaxLength(2)
            .HasDefaultValue(OrderLanguage.Default)
            .IsRequired();

        builder.Property(o => o.ShowCancellationReason)
            .HasColumnName("show_cancellation_reason")
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(o => o.Notes)
            .HasColumnName("notes")
            .HasMaxLength(1000);

        builder.Property(o => o.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(100);

        builder.HasIndex(o => new { o.IdempotencyKey, o.CustomerId })
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL");

        builder.Property(o => o.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(o => o.PaidAt)
            .HasColumnName("paid_at");

        // Turnover is summed over a range of payment dates.
        builder.HasIndex(o => o.PaidAt)
            .HasFilter("paid_at IS NOT NULL");

        builder.Property(o => o.ShippedAt)
            .HasColumnName("shipped_at");

        builder.Property(o => o.DeliveredAt)
            .HasColumnName("delivered_at");

        builder.Property(o => o.CancelledAt)
            .HasColumnName("cancelled_at");

        builder.Property(o => o.RefundedAt)
            .HasColumnName("refunded_at");

        builder.Property(o => o.Carrier)
            .HasColumnName("carrier")
            .HasMaxLength(Order.MaxCarrierLength);

        builder.Property(o => o.TrackingNumber)
            .HasColumnName("tracking_number")
            .HasMaxLength(Order.MaxTrackingNumberLength);

        builder.Property(o => o.CancellationReason)
            .HasColumnName("cancellation_reason")
            .HasMaxLength(500);

        // ShippingAddress as owned value object
        builder.OwnsOne(o => o.ShippingAddress, sa =>
        {
            sa.Property(a => a.RecipientName).HasColumnName("shipping_recipient").HasMaxLength(200).IsRequired();
            sa.Property(a => a.Street).HasColumnName("shipping_street").HasMaxLength(200).IsRequired();
            sa.Property(a => a.City).HasColumnName("shipping_city").HasMaxLength(100).IsRequired();
            sa.Property(a => a.State).HasColumnName("shipping_state").HasMaxLength(100);
            sa.Property(a => a.Country).HasColumnName("shipping_country").HasMaxLength(100).IsRequired();
            sa.Property(a => a.PostalCode).HasColumnName("shipping_postal_code").HasMaxLength(20);
            sa.Property(a => a.Phone).HasColumnName("shipping_phone").HasMaxLength(50);
        });

        // BillingAddress as owned value object (optional)
        builder.OwnsOne(o => o.BillingAddress, ba =>
        {
            ba.Property(a => a.Name).HasColumnName("billing_name").HasMaxLength(200);
            ba.Property(a => a.Street).HasColumnName("billing_street").HasMaxLength(200);
            ba.Property(a => a.City).HasColumnName("billing_city").HasMaxLength(100);
            ba.Property(a => a.State).HasColumnName("billing_state").HasMaxLength(100);
            ba.Property(a => a.Country).HasColumnName("billing_country").HasMaxLength(100);
            ba.Property(a => a.PostalCode).HasColumnName("billing_postal_code").HasMaxLength(20);
        });

        // OrderItems
        builder.HasMany(o => o.Items)
            .WithOne()
            .HasForeignKey("order_id")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(o => o.Refunds)
            .WithOne()
            .HasForeignKey("order_id")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
    }
}
