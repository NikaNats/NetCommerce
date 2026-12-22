#nullable enable
using Microsoft.EntityFrameworkCore.Migrations;

namespace NetCommerce.Kernel.EfCore.Persistence;

/// <summary>
///     Migration steps that retire the Wolverine envelope tables each module used to have in its
///     own schema. Wolverine never recovered messages from them; all modules now write to
///     <see cref="NetCommerceDatabase.MessagingSchema"/>.
/// </summary>
public static class ModuleEnvelopeTables
{
    private static readonly string[] Tables = ["wolverine_incoming_envelopes", "wolverine_outgoing_envelopes"];

    /// <summary>
    ///     Drops the tables when they are empty. Tables with rows are renamed to
    ///     <c>*_retired</c> instead, because the rows may be messages that were never handled;
    ///     an operator can inspect and drop them.
    /// </summary>
    public static void Retire(MigrationBuilder migrationBuilder, string schema)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        foreach (var table in Tables)
        {
            migrationBuilder.Sql($"""
                DO $$
                DECLARE has_rows boolean;
                BEGIN
                    IF to_regclass('{schema}.{table}') IS NOT NULL THEN
                        EXECUTE 'SELECT EXISTS (SELECT 1 FROM {schema}.{table})' INTO has_rows;
                        IF has_rows THEN
                            ALTER TABLE {schema}.{table} RENAME TO {table}_retired;
                        ELSE
                            DROP TABLE {schema}.{table};
                        END IF;
                    END IF;
                END $$;
                """);
        }
    }

    /// <summary>Brings the tables back, with their rows when they were kept.</summary>
    public static void Restore(MigrationBuilder migrationBuilder, string schema)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        foreach (var table in Tables)
            migrationBuilder.Sql($"ALTER TABLE IF EXISTS {schema}.{table}_retired RENAME TO {table};");

        migrationBuilder.Sql($"""
            CREATE TABLE IF NOT EXISTS {schema}.wolverine_incoming_envelopes (
                id uuid NOT NULL,
                status character varying NOT NULL,
                owner_id integer NOT NULL,
                execution_time timestamp with time zone,
                attempts integer DEFAULT 0,
                body bytea NOT NULL,
                message_type character varying NOT NULL,
                received_at character varying NOT NULL,
                keep_until timestamp with time zone,
                CONSTRAINT pkey_wolverine_incoming_envelopes_id_received_at PRIMARY KEY (id, received_at)
            );
            CREATE TABLE IF NOT EXISTS {schema}.wolverine_outgoing_envelopes (
                id uuid NOT NULL,
                owner_id integer NOT NULL,
                destination character varying NOT NULL,
                deliver_by timestamp with time zone,
                body bytea NOT NULL,
                attempts integer DEFAULT 0,
                message_type character varying NOT NULL,
                CONSTRAINT pkey_wolverine_outgoing_envelopes_id PRIMARY KEY (id)
            );
            """);
    }
}
