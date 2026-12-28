namespace BuildingHub.Infrastructure.Migrations.PostgreSql.Migrations;

/// <summary>Hand-written SQL of the DebtMoves migration (DBC-01).</summary>
internal static class DebtMovesSql
{
    /// <summary>Runs last.</summary>
    public const string Up = """
        -- What was moved or offered never changes; a wrong move is reversed (R-0011 FR-8).
        CREATE FUNCTION "Payments"."RefuseDebtMovePartChange"() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'Parts of a move never change.' USING ERRCODE = 'restrict_violation';
        END
        $$;
        CREATE TRIGGER "TR_DebtMovePart_NoChange" BEFORE UPDATE OR DELETE OR TRUNCATE ON "Payments"."DebtMovePart"
            FOR EACH STATEMENT EXECUTE FUNCTION "Payments"."RefuseDebtMovePartChange"();
        """;

    /// <summary>Runs last on the way down: the trigger goes with its table, the function stays behind.</summary>
    public const string Down = """DROP FUNCTION "Payments"."RefuseDebtMovePartChange"();""";
}
