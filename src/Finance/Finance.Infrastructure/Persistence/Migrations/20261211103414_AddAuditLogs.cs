using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetCommerce.Finance.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddAuditLogs : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // HAND-FIXED (EF generated an invalid RenameColumn to "xmin" - Postgres
        // rejects naming a column after a system column, error 42701): uint rowversion
        // maps to the xmin system column, which needs no DDL. The orphaned bigint
        // Version column is dropped; Down re-adds it.
        migrationBuilder.DropColumn(
            name: "Version",
            schema: "finance",
            table: "ReconciliationSessions");

        migrationBuilder.CreateTable(
            name: "audit_logs",
            schema: "finance",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, comment: "UTC timestamp when the action occurred."),
                user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                user_role = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                action = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                resource_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                module = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                context = table.Column<string>(type: "jsonb", nullable: false),
                correlation_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                ip_address = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                user_agent = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_audit_logs", x => x.Id);
            },
            comment: "Immutable business event store for legal compliance. NO UPDATE or DELETE permissions for application user.");

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_module",
            schema: "finance",
            table: "audit_logs",
            column: "module");

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_module_action",
            schema: "finance",
            table: "audit_logs",
            columns: new[] { "module", "action" });

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_resource_id",
            schema: "finance",
            table: "audit_logs",
            column: "resource_id");

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_resource_module",
            schema: "finance",
            table: "audit_logs",
            columns: new[] { "resource_id", "module" });

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_timestamp",
            schema: "finance",
            table: "audit_logs",
            column: "timestamp");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "audit_logs",
            schema: "finance");

        migrationBuilder.AddColumn<long>(
            name: "Version",
            schema: "finance",
            table: "ReconciliationSessions",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);
    }
}
