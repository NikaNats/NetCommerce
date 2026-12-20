using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddCheckoutPaymentShippingAndCoupon : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "coupon_code",
            schema: "ordering",
            table: "orders",
            type: "character varying(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "payment_method_token",
            schema: "ordering",
            table: "orders",
            type: "character varying(255)",
            maxLength: 255,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "shipping_amount",
            schema: "ordering",
            table: "orders",
            type: "numeric(18,2)",
            precision: 18,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<string>(
            name: "shipping_currency",
            schema: "ordering",
            table: "orders",
            type: "character varying(3)",
            maxLength: 3,
            nullable: false,
            defaultValue: "GEL");

        migrationBuilder.AddColumn<bool>(
            name: "used_first_order_coupon",
            schema: "ordering",
            table: "orders",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_orders_customer_id_first_order_coupon",
            schema: "ordering",
            table: "orders",
            column: "customer_id",
            unique: true,
            filter: "used_first_order_coupon AND status <> 'Cancelled'");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_orders_customer_id_first_order_coupon",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropColumn(
            name: "coupon_code",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropColumn(
            name: "payment_method_token",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropColumn(
            name: "shipping_amount",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropColumn(
            name: "shipping_currency",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropColumn(
            name: "used_first_order_coupon",
            schema: "ordering",
            table: "orders");
    }
}
