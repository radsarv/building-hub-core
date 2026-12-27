using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Files;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildingHub.Infrastructure.Persistence.Configurations;

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> entity)
    {
        entity.ToTable("Payment", "Payments");
        entity.MapTenantOwned();
        entity.MapRecord(p => new { p.TenantId, p.JournalEntryId });
        entity.MapEnumAsText(p => p.Method, nameof(Payment.Method));
        entity.MapEnumAsText(p => p.ReceivedIn, nameof(Payment.ReceivedIn));
        entity.MapNullableEnumAsText(p => p.CreditFund, nameof(Payment.CreditFund));
        entity.Property(p => p.AmountRials).HasColumnName("Amount");
        entity.Property(p => p.CreditRials).HasColumnName("CreditAmount");
        entity.Ignore(p => p.Amount);
        entity.Ignore(p => p.Credit);
        entity.Property(p => p.Reference).HasMaxLength(Payment.ReferenceMaxLength);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(p => new { p.TenantId, p.TenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasMany(p => p.Allocations).WithOne()
            .HasForeignKey(a => new { a.TenantId, a.PaymentId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.Navigation(p => p.Allocations).HasField("_allocations");

        // A file has one owner, and an owned file cannot be deleted (R-0017 FR-5).
        entity.HasOne<StoredFile>().WithMany().HasForeignKey(p => p.ReceiptFileId).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(p => p.ReceiptFileId).IsUnique();
        entity.HasIndex(p => new { p.TenantId, p.TenureId });
        entity.HasIndex(p => new { p.TenantId, p.PaidOn });
        entity.ToTable(t =>
        {
            t.HasCheckConstraint("CK_Payment_Amount", "\"Amount\" > 0");
            t.HasCheckConstraint(
                "CK_Payment_Credit",
                "(\"CreditAmount\" = 0 AND \"CreditFund\" IS NULL) OR (\"CreditAmount\" > 0 AND \"CreditAmount\" <= \"Amount\" AND \"CreditFund\" IS NOT NULL)");
        });
    }
}

internal sealed class PaymentAllocationConfiguration : IEntityTypeConfiguration<PaymentAllocation>
{
    public void Configure(EntityTypeBuilder<PaymentAllocation> entity)
    {
        entity.ToTable("PaymentAllocation", "Payments");
        entity.MapTenantOwned();
        entity.Property(a => a.AmountRials).HasColumnName("Amount");
        entity.Ignore(a => a.Amount);
        entity.HasOne<Obligation>().WithMany()
            .HasForeignKey(a => new { a.TenantId, a.ObligationId }).HasPrincipalKey(o => new { o.TenantId, o.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(a => new { a.TenantId, a.PaymentId, a.ObligationId }).IsUnique().HasDatabaseName("IX_PaymentAllocation_Obligation");
        entity.HasIndex(a => new { a.TenantId, a.ObligationId });
        entity.ToTable(t => t.HasCheckConstraint("CK_PaymentAllocation_Amount", "\"Amount\" > 0"));

        // Allocations never change: the migration adds TR_PaymentAllocation_NoChange.
    }
}
