using Microsoft.EntityFrameworkCore.Migrations;
using NetCommerce.Kernel.EfCore.Persistence;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class UseSharedEnvelopeTables : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ModuleEnvelopeTables.Retire(migrationBuilder, "inventory");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ModuleEnvelopeTables.Restore(migrationBuilder, "inventory");
    }
}
