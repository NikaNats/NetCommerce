using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Ordering.Infrastructure.Persistence.Configurations;

public class OrderRefundConfiguration : IEntityTypeConfiguration<OrderRefund>
{
    public void Configure(EntityTypeBuilder<OrderRefund> builder)
    {
        builder.ToTable("order_refunds");

        builder.HasKey(r => r.Id);

        builder.Property(r => r.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(r => r.Amount)
            .HasColumnName("amount")
            .HasPrecision(18, 2)
            .IsRequired();

        builder.Property(r => r.ShippingAmount)
            .HasColumnName("shipping_amount")
            .HasPrecision(18, 2)
            .IsRequired();

        builder.Property(r => r.Reason)
            .HasColumnName("reason")
            .HasMaxLength(OrderRefund.MaxReasonLength)
            .IsRequired();

        builder.Property(r => r.Restock)
            .HasColumnName("restock")
            .IsRequired();

        builder.Property(r => r.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(r => r.FailureReason)
            .HasColumnName("failure_reason")
            .HasMaxLength(OrderRefund.MaxFailureReasonLength);

        builder.Property(r => r.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(r => r.SettledAt)
            .HasColumnName("settled_at");

        builder.OwnsMany(r => r.Lines, line =>
        {
            line.ToTable("order_refund_lines");
            line.WithOwner().HasForeignKey("order_refund_id");
            line.HasKey("order_refund_id", nameof(OrderRefundLine.ProductId));
            line.Property(l => l.ProductId).HasColumnName("product_id").ValueGeneratedNever();
            line.Property(l => l.Quantity).HasColumnName("quantity").IsRequired();
            line.Property(l => l.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
        });
    }
}
