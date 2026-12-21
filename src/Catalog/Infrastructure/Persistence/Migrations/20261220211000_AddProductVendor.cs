using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NetCommerce.Catalog.Infrastructure.Persistence;

#nullable disable

namespace NetCommerce.Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
///     Adds the owning vendor to products. Existing rows stay NULL (shop-owned,
///     admin only) until an admin assigns them.
/// </summary>
[DbContext(typeof(CatalogDbContext))]
[Migration("20261220211000_AddProductVendor")]
public partial class AddProductVendor : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "VendorId",
            schema: "catalog",
            table: "products",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_products_VendorId",
            schema: "catalog",
            table: "products",
            column: "VendorId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_products_VendorId",
            schema: "catalog",
            table: "products");

        migrationBuilder.DropColumn(
            name: "VendorId",
            schema: "catalog",
            table: "products");
    }
}
