using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class IndexOrdersByDate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_orders_customer_id",
            schema: "ordering",
            table: "orders");

        migrationBuilder.CreateIndex(
            name: "IX_orders_created_at",
            schema: "ordering",
            table: "orders",
            column: "created_at");

        migrationBuilder.CreateIndex(
            name: "IX_orders_customer_id_created_at",
            schema: "ordering",
            table: "orders",
            columns: new[] { "customer_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "IX_orders_paid_at",
            schema: "ordering",
            table: "orders",
            column: "paid_at",
            filter: "paid_at IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_orders_created_at",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropIndex(
            name: "IX_orders_customer_id_created_at",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropIndex(
            name: "IX_orders_paid_at",
            schema: "ordering",
            table: "orders");

        migrationBuilder.CreateIndex(
            name: "IX_orders_customer_id",
            schema: "ordering",
            table: "orders",
            column: "customer_id");
    }
}
