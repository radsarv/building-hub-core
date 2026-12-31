namespace BuildingHub.Application.Statements;

/// <summary>Draws statements for sharing (PNG, 1080 pixels wide) and printing (A4 PDF).</summary>
public interface IStatementRenderer
{
    byte[] RenderPng(StatementPicture picture);

    byte[] RenderPdf(StatementDocument document);

    /// <summary>Several documents in one PDF. Each begins on a page of its own and counts its own pages; they are taken one after
    /// the other, so they need not all be in memory.</summary>
    byte[] RenderPdf(string title, IEnumerable<StatementDocument> documents);
}
