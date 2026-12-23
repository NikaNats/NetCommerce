using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetCommerce.Finance.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class RemoveUnusedPiiVault : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "pii_vault_entries",
            schema: "finance");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "pii_vault_entries",
            schema: "finance",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                DeletedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                EmailBlindIndex = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                EncryptedAddress = table.Column<string>(type: "text", nullable: false),
                EncryptedDateOfBirth = table.Column<string>(type: "text", nullable: true),
                EncryptedEmail = table.Column<string>(type: "text", nullable: false),
                EncryptedFullName = table.Column<string>(type: "text", nullable: false),
                EncryptedNationalId = table.Column<string>(type: "text", nullable: true),
                EncryptedPhoneNumber = table.Column<string>(type: "text", nullable: false),
                IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                KeyVersion = table.Column<int>(type: "integer", nullable: false),
                LastAccessedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                PhoneBlindIndex = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                TenantId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UserId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_pii_vault_entries", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_pii_vault_entries_profile_id",
            schema: "finance",
            table: "pii_vault_entries",
            column: "ProfileId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_pii_vault_entries_tenant_email_index",
            schema: "finance",
            table: "pii_vault_entries",
            columns: new[] { "TenantId", "EmailBlindIndex" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_pii_vault_entries_tenant_phone_index",
            schema: "finance",
            table: "pii_vault_entries",
            columns: new[] { "TenantId", "PhoneBlindIndex" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_pii_vault_entries_user_id",
            schema: "finance",
            table: "pii_vault_entries",
            column: "UserId");
    }
}
