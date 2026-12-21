using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddOrderCustomerContact : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "customer_email",
            schema: "ordering",
            table: "orders",
            type: "character varying(320)",
            maxLength: 320,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "customer_name",
            schema: "ordering",
            table: "orders",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "customer_email",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropColumn(
            name: "customer_name",
            schema: "ordering",
            table: "orders");
    }
}
