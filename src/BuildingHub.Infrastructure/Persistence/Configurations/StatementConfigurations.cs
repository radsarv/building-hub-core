using BuildingHub.Domain.Buildings;
using BuildingHub.Domain.Files;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Statements;
using BuildingHub.Infrastructure.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildingHub.Infrastructure.Persistence.Configurations;

internal sealed class StatementBatchConfiguration : IEntityTypeConfiguration<StatementBatch>
{
    public void Configure(EntityTypeBuilder<StatementBatch> entity)
    {
        entity.ToTable("StatementBatch", "Files");
        entity.MapTenantOwned();
        entity.MapEnumAsText(b => b.State, nameof(StatementBatch.State));
        entity.Property(b => b.BlockName).HasMaxLength(Block.NameMaxLength);
        entity.Property(b => b.PdfKey).HasMaxLength(StoredFile.StorageKeyLength).IsUnicode(false).IsFixedLength().IsRequired();
        entity.HasOne<UserAccount>().WithMany().HasForeignKey(b => b.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);

        // One at a time in each building, whatever is asked at once.
        entity.HasIndex(b => b.TenantId).IsUnique().HasFilter("\"State\" = 'Running'").HasDatabaseName("IX_StatementBatch_Running");

        // What the clean-up looks for.
        entity.HasIndex(b => b.KeptUntil).HasFilter("\"FilesDeletedAt\" IS NULL").HasDatabaseName("IX_StatementBatch_KeptUntil");
        entity.ToTable(t =>
        {
            t.HasCheckConstraint("CK_StatementBatch_Total", "\"Total\" > 0");
            t.HasCheckConstraint(
                "CK_StatementBatch_Ended",
                "(\"State\" = 'Running' AND \"EndedAt\" IS NULL AND \"KeptUntil\" IS NULL) OR (\"State\" <> 'Running' AND \"EndedAt\" IS NOT NULL AND \"KeptUntil\" IS NOT NULL)");
            t.HasCheckConstraint(
                "CK_StatementBatch_Ready",
                "(\"State\" = 'Ready' AND \"PdfSize\" IS NOT NULL AND \"PicturesSize\" IS NOT NULL) OR (\"State\" <> 'Ready' AND \"PdfSize\" IS NULL AND \"PicturesSize\" IS NULL)");
        });
    }
}

internal sealed class StatementBatchItemConfiguration : IEntityTypeConfiguration<StatementBatchItem>
{
    public void Configure(EntityTypeBuilder<StatementBatchItem> entity)
    {
        entity.ToTable("StatementBatchItem", "Files");
        entity.MapTenantOwned();
        entity.Property(i => i.FileName).HasMaxLength(StatementBatchItem.FileNameMaxLength).IsRequired();
        entity.Property(i => i.PictureKey).HasMaxLength(StoredFile.StorageKeyLength).IsUnicode(false).IsFixedLength().IsRequired();
        entity.HasOne<StatementBatch>().WithMany()
            .HasForeignKey(i => new { i.TenantId, i.BatchId }).HasPrincipalKey(b => new { b.TenantId, b.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(i => new { i.TenantId, i.TenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(i => new { i.TenantId, i.BatchId, i.Position }).IsUnique().HasDatabaseName("IX_StatementBatchItem_Position");
        entity.HasIndex(i => new { i.TenantId, i.TenureId });
        entity.ToTable(t => t.HasCheckConstraint("CK_StatementBatchItem_Made", "(\"PictureSize\" IS NOT NULL AND \"PictureSize\" > 0) OR (\"PictureSize\" IS NULL AND \"Document\" IS NULL)"));
    }
}
