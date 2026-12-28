namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations;

/// <summary>Hand-written SQL of the DebtWriteOffs migration (DBC-01).</summary>
internal static class DebtWriteOffsSql
{
    /// <summary>Runs last.</summary>
    public const string Up = """
        -- What was written off never changes; a wrong write-off is reversed (R-0011 FR-7).
        CREATE FUNCTION "Payments"."RefuseWriteOffPartChange"() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'Parts of a write-off never change.' USING ERRCODE = 'restrict_violation';
        END
        $$;
        CREATE TRIGGER "TR_WriteOffPart_NoChange" BEFORE UPDATE OR DELETE OR TRUNCATE ON "Payments"."WriteOffPart"
            FOR EACH STATEMENT EXECUTE FUNCTION "Payments"."RefuseWriteOffPartChange"();

        -- Every deactivation of a debt and its end are kept (R-0011 FR-10).
        CREATE FUNCTION "Payments"."RefuseDebtStatusChange"() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'The history of a debt never changes.' USING ERRCODE = 'restrict_violation';
        END
        $$;
        CREATE TRIGGER "TR_DebtStatusChange_NoChange" BEFORE UPDATE OR DELETE OR TRUNCATE ON "Payments"."DebtStatusChange"
            FOR EACH STATEMENT EXECUTE FUNCTION "Payments"."RefuseDebtStatusChange"();
        """;

    /// <summary>Runs last on the way down: the triggers go with their tables, the functions stay behind.</summary>
    public const string Down = """
        DROP FUNCTION "Payments"."RefuseWriteOffPartChange"();
        DROP FUNCTION "Payments"."RefuseDebtStatusChange"();
        """;
}
