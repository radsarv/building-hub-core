namespace BuildingHub.Application.Statements;

/// <summary>Draws statements for sharing (PNG, 1080 pixels wide) and printing (A4 PDF).</summary>
public interface IStatementRenderer
{
    byte[] RenderPng(StatementPicture picture);

    byte[] RenderPdf(StatementDocument document);
}
