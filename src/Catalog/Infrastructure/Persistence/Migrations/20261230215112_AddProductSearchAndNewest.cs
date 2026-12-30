using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetCommerce.Catalog.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddProductSearchAndNewest : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterDatabase()
            .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,");

        migrationBuilder.AddColumn<DateTime>(
            name: "CreatedAt",
            schema: "catalog",
            table: "products",
            type: "timestamp with time zone",
            nullable: false,
            defaultValueSql: "now()");

        migrationBuilder.CreateIndex(
            name: "IX_products_CreatedAt",
            schema: "catalog",
            table: "products",
            column: "CreatedAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_products_CreatedAt",
            schema: "catalog",
            table: "products");

        migrationBuilder.DropColumn(
            name: "CreatedAt",
            schema: "catalog",
            table: "products");

        migrationBuilder.AlterDatabase()
            .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,");
    }
}
