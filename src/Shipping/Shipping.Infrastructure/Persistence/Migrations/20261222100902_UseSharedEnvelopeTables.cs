using Microsoft.EntityFrameworkCore.Migrations;
using NetCommerce.Kernel.EfCore.Persistence;

#nullable disable

namespace Shipping.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class UseSharedEnvelopeTables : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ModuleEnvelopeTables.Retire(migrationBuilder, "shipping");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ModuleEnvelopeTables.Restore(migrationBuilder, "shipping");
    }
}
