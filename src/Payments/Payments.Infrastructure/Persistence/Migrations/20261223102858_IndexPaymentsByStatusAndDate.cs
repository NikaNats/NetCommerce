using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Payments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class IndexPaymentsByStatusAndDate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_payment_transactions_completed_at",
            schema: "payments",
            table: "payment_transactions",
            column: "completed_at",
            filter: "completed_at IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_payment_transactions_status_created_at",
            schema: "payments",
            table: "payment_transactions",
            columns: new[] { "status", "created_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_payment_transactions_completed_at",
            schema: "payments",
            table: "payment_transactions");

        migrationBuilder.DropIndex(
            name: "IX_payment_transactions_status_created_at",
            schema: "payments",
            table: "payment_transactions");
    }
}
