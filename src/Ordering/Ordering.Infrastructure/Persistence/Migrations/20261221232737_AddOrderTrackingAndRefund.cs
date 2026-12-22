using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddOrderTrackingAndRefund : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "carrier",
            schema: "ordering",
            table: "orders",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "refunded_at",
            schema: "ordering",
            table: "orders",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "tracking_number",
            schema: "ordering",
            table: "orders",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "carrier",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropColumn(
            name: "refunded_at",
            schema: "ordering",
            table: "orders");

        migrationBuilder.DropColumn(
            name: "tracking_number",
            schema: "ordering",
            table: "orders");
    }
}
