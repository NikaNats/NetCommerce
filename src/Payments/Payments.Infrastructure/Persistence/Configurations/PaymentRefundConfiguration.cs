using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NetCommerce.Payments.Domain.Transactions;

namespace NetCommerce.Payments.Infrastructure.Persistence.Configurations;

public class PaymentRefundConfiguration : IEntityTypeConfiguration<PaymentRefund>
{
    public void Configure(EntityTypeBuilder<PaymentRefund> builder)
    {
        builder.ToTable("payment_refunds");

        builder.HasKey(r => r.Id);

        builder.Property(r => r.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(r => r.PaymentId)
            .HasColumnName("payment_id")
            .IsRequired();

        builder.Property(r => r.Amount)
            .HasColumnName("amount")
            .HasPrecision(18, 2)
            .IsRequired();

        builder.Property(r => r.Reason)
            .HasColumnName("reason")
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(r => r.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(r => r.ExternalRefundId)
            .HasColumnName("external_refund_id")
            .HasMaxLength(256);

        builder.HasIndex(r => r.ExternalRefundId)
            .HasFilter("external_refund_id IS NOT NULL");

        builder.Property(r => r.FailureReason)
            .HasColumnName("failure_reason")
            .HasMaxLength(1000);

        builder.Property(r => r.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(r => r.SettledAt)
            .HasColumnName("settled_at");

        // The reconciliation job looks for refunds without a final result.
        builder.HasIndex(r => r.CreatedAt)
            .HasFilter("status = 'Requested'");
    }
}
