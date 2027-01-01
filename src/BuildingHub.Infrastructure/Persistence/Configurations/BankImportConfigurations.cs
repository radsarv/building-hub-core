using BuildingHub.Application.BankImport;
using BuildingHub.Domain.BankImport;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildingHub.Infrastructure.Persistence.Configurations;

internal sealed class BankTransactionConfiguration : IEntityTypeConfiguration<BankTransaction>
{
    public void Configure(EntityTypeBuilder<BankTransaction> entity)
    {
        entity.ToTable("BankTransaction", "BankImport");
        entity.MapTenantOwned();
        entity.MapEnumAsText(t => t.Direction, nameof(BankTransaction.Direction));
        entity.MapEnumAsText(t => t.Source, nameof(BankTransaction.Source));
        entity.Property(t => t.AmountRials).HasColumnName("Amount");
        entity.Ignore(t => t.Amount);
        entity.MapMoney(t => t.Balance);
        entity.Property(t => t.Description).HasMaxLength(BankDetails.DescriptionMaxLength);
        entity.Property(t => t.Counterparty).HasMaxLength(CheckedBankIdentifier.MaxLength);
        entity.Property(t => t.CounterpartyKey).HasMaxLength(CheckedBankIdentifier.MaxLength);
        entity.Property(t => t.SerialNumber).HasMaxLength(BankDetails.NumberMaxLength);
        entity.Property(t => t.DepositId).HasMaxLength(BankDetails.NumberMaxLength);
        entity.Ignore(t => t.Movement);
        entity.Ignore(t => t.IsBare);
        entity.HasOne<MoneyAccount>().WithMany()
            .HasForeignKey(t => new { t.TenantId, t.MoneyAccountId }).HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<BankStatementImport>().WithMany()
            .HasForeignKey(t => new { t.TenantId, t.StatementImportId }).HasPrincipalKey(i => new { i.TenantId, i.Id }).OnDelete(DeleteBehavior.Restrict);

        // The same movement is there once, whatever it was read from (R-0013 FR-4).
        entity.HasIndex(t => new { t.TenantId, t.MoneyAccountId, t.Date, t.Time, t.Direction, t.AmountRials, t.Balance }).IsUnique()
            .HasDatabaseName(BankImportAccounts.SameTransactionIndex);
        entity.HasIndex(t => new { t.TenantId, t.CounterpartyKey, t.Date });
        entity.ToTable(t =>
        {
            t.HasCheckConstraint("CK_BankTransaction_Amount", "\"Amount\" > 0");
            t.HasCheckConstraint("CK_BankTransaction_Second", "\"Second\" IS NULL OR (\"Second\" >= 0 AND \"Second\" <= 59)");
            t.HasCheckConstraint("CK_BankTransaction_Import", "\"Source\" <> 'Statement' OR \"StatementImportId\" IS NOT NULL");
        });
    }
}

internal sealed class BankStatementImportConfiguration : IEntityTypeConfiguration<BankStatementImport>
{
    public void Configure(EntityTypeBuilder<BankStatementImport> entity)
    {
        entity.ToTable("BankStatementImport", "BankImport");
        entity.MapTenantOwned();
        entity.HasOne<MoneyAccount>().WithMany()
            .HasForeignKey(i => new { i.TenantId, i.MoneyAccountId }).HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.ToTable(t => t.HasCheckConstraint("CK_BankStatementImport_Dates", "\"LastDate\" >= \"FirstDate\""));
    }
}
