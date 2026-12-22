using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddTaxInclusivePricingAndOrderLanguage : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "language",
            schema: "ordering",
            table: "orders",
            type: "character varying(2)",
            maxLength: 2,
            nullable: false,
            defaultValue: "ka");

        migrationBuilder.AddColumn<bool>(
            name: "show_cancellation_reason",
            schema: "ordering",
            table: "orders",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "tax_included",
            schema: "ordering",
            table: "order_items",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "language",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropColumn(
            name: "show_cancellation_reason",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropColumn(
            name: "tax_included",
            schema: "ordering",
            table: "order_items");
    }
}
