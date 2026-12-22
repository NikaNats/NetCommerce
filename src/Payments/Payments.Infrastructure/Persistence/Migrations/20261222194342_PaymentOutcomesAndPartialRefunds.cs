using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Payments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class PaymentOutcomesAndPartialRefunds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "redirect_url",
            schema: "payments",
            table: "payment_transactions",
            type: "character varying(2048)",
            maxLength: 2048,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "refunded_amount",
            schema: "payments",
            table: "payment_transactions",
            type: "numeric(18,2)",
            precision: 18,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        // Until now a refunded payment was always refunded in full.
        migrationBuilder.Sql(
            "UPDATE payments.payment_transactions SET refunded_amount = amount WHERE status = 'Refunded';");

        migrationBuilder.CreateTable(
            name: "payment_refunds",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                external_refund_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                failure_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                settled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_refunds", x => x.id);
                table.ForeignKey(
                    name: "FK_payment_refunds_payment_transactions_payment_id",
                    column: x => x.payment_id,
                    principalSchema: "payments",
                    principalTable: "payment_transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_payment_refunds_created_at",
            schema: "payments",
            table: "payment_refunds",
            column: "created_at",
            filter: "status = 'Requested'");

        migrationBuilder.CreateIndex(
            name: "IX_payment_refunds_external_refund_id",
            schema: "payments",
            table: "payment_refunds",
            column: "external_refund_id",
            filter: "external_refund_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_payment_refunds_payment_id",
            schema: "payments",
            table: "payment_refunds",
            column: "payment_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "payment_refunds",
            schema: "payments");

        migrationBuilder.DropColumn(
            name: "redirect_url",
            schema: "payments",
            table: "payment_transactions");

        migrationBuilder.DropColumn(
            name: "refunded_amount",
            schema: "payments",
            table: "payment_transactions");
    }
}
