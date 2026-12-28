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

        // One claim makes one payment, whatever happens at once (R-0010 AC-4, AC-5).
        entity.HasOne<PaymentClaim>().WithMany()
            .HasForeignKey(p => new { p.TenantId, p.ClaimId }).HasPrincipalKey(c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(p => new { p.TenantId, p.ClaimId }).IsUnique().HasFilter("\"ClaimId\" IS NOT NULL").HasDatabaseName("IX_Payment_ClaimId");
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

internal sealed class PaymentClaimConfiguration : IEntityTypeConfiguration<PaymentClaim>
{
    public void Configure(EntityTypeBuilder<PaymentClaim> entity)
    {
        entity.ToTable("PaymentClaim", "Payments");
        entity.MapTenantOwned();
        entity.MapEnumAsText(c => c.Method, nameof(PaymentClaim.Method));
        entity.MapEnumAsText(c => c.Status, nameof(PaymentClaim.Status));
        entity.Property(c => c.AmountRials).HasColumnName("Amount");
        entity.Ignore(c => c.Amount);
        entity.Property(c => c.Reference).HasMaxLength(Payment.ReferenceMaxLength);
        entity.Property(c => c.ReceiptText).HasMaxLength(PaymentClaim.ReceiptTextMaxLength);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(c => new { c.TenantId, c.TenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasMany(c => c.Debts).WithOne()
            .HasForeignKey(d => new { d.TenantId, d.ClaimId }).HasPrincipalKey(c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.Navigation(c => c.Debts).HasField("_debts");
        entity.HasOne<StoredFile>().WithMany().HasForeignKey(c => c.ReceiptFileId).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(c => c.ReceiptFileId).IsUnique();
        entity.HasIndex(c => new { c.TenantId, c.TenureId });
        entity.HasIndex(c => new { c.TenantId, c.Status });
        entity.ToTable(t => t.HasCheckConstraint("CK_PaymentClaim_Amount", "\"Amount\" > 0"));
    }
}

internal sealed class ClaimedDebtConfiguration : IEntityTypeConfiguration<ClaimedDebt>
{
    public void Configure(EntityTypeBuilder<ClaimedDebt> entity)
    {
        entity.ToTable("ClaimedDebt", "Payments");
        entity.MapTenantOwned();
        entity.Ignore(d => d.Key);
        entity.HasOne<ChargeBatch>().WithMany()
            .HasForeignKey(d => new { d.TenantId, d.ChargeId }).HasPrincipalKey(b => new { b.TenantId, b.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Obligation>().WithMany()
            .HasForeignKey(d => new { d.TenantId, d.OpeningDebtId }).HasPrincipalKey(o => new { o.TenantId, o.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<DebtMove>().WithMany()
            .HasForeignKey(d => new { d.TenantId, d.MoveId }).HasPrincipalKey(m => new { m.TenantId, m.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(d => new { d.TenantId, d.ClaimId });
        entity.ToTable(t => t.HasCheckConstraint(
            "CK_ClaimedDebt_One", "(\"ChargeId\" IS NULL AND \"OpeningDebtId\" IS NOT NULL AND \"MoveId\" IS NULL) OR (\"ChargeId\" IS NOT NULL AND \"OpeningDebtId\" IS NULL)"));
    }
}

internal sealed class ClaimReviewConfiguration : IEntityTypeConfiguration<ClaimReview>
{
    public void Configure(EntityTypeBuilder<ClaimReview> entity)
    {
        entity.ToTable("ClaimReview", "Payments");
        entity.MapTenantOwned();
        entity.MapEnumAsText(r => r.Action, nameof(ClaimReview.Action));
        entity.Property(r => r.ApprovedRials).HasColumnName("ApprovedAmount");
        entity.Property(r => r.Reason).HasMaxLength(ClaimReview.ReasonMaxLength);
        entity.HasOne<PaymentClaim>().WithMany()
            .HasForeignKey(r => new { r.TenantId, r.ClaimId }).HasPrincipalKey(c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Restrict);

        // One outcome for each claim.
        entity.HasIndex(r => new { r.TenantId, r.ClaimId }).IsUnique().HasDatabaseName("IX_ClaimReview_ClaimId");
        entity.ToTable(t =>
        {
            t.HasCheckConstraint(
                "CK_ClaimReview_ApprovedAmount",
                "(\"Action\" = 'Approved' AND \"ApprovedAmount\" IS NOT NULL AND \"ApprovedAmount\" > 0) OR (\"Action\" <> 'Approved' AND \"ApprovedAmount\" IS NULL)");
            t.HasCheckConstraint("CK_ClaimReview_Reason", "\"Action\" <> 'Rejected' OR \"Reason\" IS NOT NULL");
        });

        // Reviews never change: the migration adds TR_ClaimReview_NoChange.
    }
}

internal sealed class CreditApplicationConfiguration : IEntityTypeConfiguration<CreditApplication>
{
    public void Configure(EntityTypeBuilder<CreditApplication> entity)
    {
        entity.ToTable("CreditApplication", "Payments");
        entity.MapTenantOwned();
        entity.MapRecord(a => new { a.TenantId, a.JournalEntryId });
        entity.Ignore(a => a.Amount);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(a => new { a.TenantId, a.TenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasMany(a => a.Parts).WithOne()
            .HasForeignKey(p => new { p.TenantId, p.ApplicationId }).HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.Navigation(a => a.Parts).HasField("_parts");
        entity.HasIndex(a => new { a.TenantId, a.TenureId });
    }
}

internal sealed class CreditApplicationPartConfiguration : IEntityTypeConfiguration<CreditApplicationPart>
{
    public void Configure(EntityTypeBuilder<CreditApplicationPart> entity)
    {
        entity.ToTable("CreditApplicationPart", "Payments");
        entity.MapTenantOwned();
        entity.MapEnumAsText(p => p.CreditFund, nameof(CreditApplicationPart.CreditFund));
        entity.Property(p => p.AmountRials).HasColumnName("Amount");
        entity.Ignore(p => p.Amount);
        entity.HasOne<Obligation>().WithMany()
            .HasForeignKey(p => new { p.TenantId, p.ObligationId }).HasPrincipalKey(o => new { o.TenantId, o.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(p => new { p.TenantId, p.ApplicationId, p.ObligationId, p.CreditFund }).IsUnique().HasDatabaseName("IX_CreditApplicationPart_Obligation");
        entity.HasIndex(p => new { p.TenantId, p.ObligationId });
        entity.ToTable(t => t.HasCheckConstraint("CK_CreditApplicationPart_Amount", "\"Amount\" > 0"));

        // Parts never change: the migration adds TR_CreditApplicationPart_NoChange.
    }
}

internal sealed class RefundConfiguration : IEntityTypeConfiguration<Refund>
{
    public void Configure(EntityTypeBuilder<Refund> entity)
    {
        entity.ToTable("Refund", "Payments");
        entity.MapTenantOwned();
        entity.MapRecord(r => new { r.TenantId, r.JournalEntryId });
        entity.MapEnumAsText(r => r.Fund, nameof(Refund.Fund));
        entity.MapEnumAsText(r => r.PaidFrom, nameof(Refund.PaidFrom));
        entity.Property(r => r.AmountRials).HasColumnName("Amount");
        entity.Ignore(r => r.Amount);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(r => new { r.TenantId, r.TenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<StoredFile>().WithMany().HasForeignKey(r => r.FileId).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(r => r.FileId).IsUnique();
        entity.HasIndex(r => new { r.TenantId, r.TenureId });
        entity.ToTable(t => t.HasCheckConstraint("CK_Refund_Amount", "\"Amount\" > 0"));
    }
}

internal sealed class CreditTransferConfiguration : IEntityTypeConfiguration<CreditTransfer>
{
    public void Configure(EntityTypeBuilder<CreditTransfer> entity)
    {
        entity.ToTable("CreditTransfer", "Payments");
        entity.MapTenantOwned();
        entity.MapRecord(t => new { t.TenantId, t.JournalEntryId });
        entity.MapEnumAsText(t => t.FromFund, nameof(CreditTransfer.FromFund));
        entity.MapEnumAsText(t => t.ToFund, nameof(CreditTransfer.ToFund));
        entity.Property(t => t.AmountRials).HasColumnName("Amount");
        entity.Ignore(t => t.Amount);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(t => new { t.TenantId, t.FromTenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(t => new { t.TenantId, t.ToTenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(t => new { t.TenantId, t.FromTenureId });
        entity.HasIndex(t => new { t.TenantId, t.ToTenureId });
        entity.ToTable(t =>
        {
            t.HasCheckConstraint("CK_CreditTransfer_Amount", "\"Amount\" > 0");
            t.HasCheckConstraint("CK_CreditTransfer_Tenures", "\"FromTenureId\" <> \"ToTenureId\"");
        });
    }
}

internal sealed class WriteOffConfiguration : IEntityTypeConfiguration<WriteOff>
{
    public void Configure(EntityTypeBuilder<WriteOff> entity)
    {
        entity.ToTable("WriteOff", "Payments");
        entity.MapTenantOwned();
        entity.MapRecord(w => new { w.TenantId, w.JournalEntryId });
        entity.Ignore(w => w.Amount);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(w => new { w.TenantId, w.TenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasMany(w => w.Parts).WithOne()
            .HasForeignKey(p => new { p.TenantId, p.WriteOffId }).HasPrincipalKey(w => new { w.TenantId, w.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.Navigation(w => w.Parts).HasField("_parts");
        entity.HasIndex(w => new { w.TenantId, w.TenureId });
    }
}

internal sealed class WriteOffPartConfiguration : IEntityTypeConfiguration<WriteOffPart>
{
    public void Configure(EntityTypeBuilder<WriteOffPart> entity)
    {
        entity.ToTable("WriteOffPart", "Payments");
        entity.MapTenantOwned();
        entity.Property(p => p.AmountRials).HasColumnName("Amount");
        entity.Ignore(p => p.Amount);
        entity.HasOne<Obligation>().WithMany()
            .HasForeignKey(p => new { p.TenantId, p.ObligationId }).HasPrincipalKey(o => new { o.TenantId, o.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(p => new { p.TenantId, p.WriteOffId, p.ObligationId }).IsUnique().HasDatabaseName("IX_WriteOffPart_Obligation");
        entity.HasIndex(p => new { p.TenantId, p.ObligationId });
        entity.ToTable(t => t.HasCheckConstraint("CK_WriteOffPart_Amount", "\"Amount\" > 0"));

        // Parts never change: the migration adds TR_WriteOffPart_NoChange.
    }
}

internal sealed class DebtStatusChangeConfiguration : IEntityTypeConfiguration<DebtStatusChange>
{
    public void Configure(EntityTypeBuilder<DebtStatusChange> entity)
    {
        entity.ToTable("DebtStatusChange", "Payments");
        entity.MapTenantOwned();
        entity.MapEnumAsText(c => c.Action, nameof(DebtStatusChange.Action));
        entity.Property(c => c.Reason).HasMaxLength(DebtStatusChange.ReasonMaxLength);
        entity.Ignore(c => c.Key);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(c => new { c.TenantId, c.TenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<ChargeBatch>().WithMany()
            .HasForeignKey(c => new { c.TenantId, c.ChargeId }).HasPrincipalKey(b => new { b.TenantId, b.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Obligation>().WithMany()
            .HasForeignKey(c => new { c.TenantId, c.OpeningDebtId }).HasPrincipalKey(o => new { o.TenantId, o.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<DebtMove>().WithMany()
            .HasForeignKey(c => new { c.TenantId, c.MoveId }).HasPrincipalKey(m => new { m.TenantId, m.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(c => new { c.TenantId, c.TenureId });
        entity.ToTable(t => t.HasCheckConstraint(
            "CK_DebtStatusChange_One", "(\"ChargeId\" IS NULL AND \"OpeningDebtId\" IS NOT NULL AND \"MoveId\" IS NULL) OR (\"ChargeId\" IS NOT NULL AND \"OpeningDebtId\" IS NULL)"));

        // Changes of the status never change themselves: the migration adds TR_DebtStatusChange_NoChange.
    }
}

internal sealed class DebtMoveConfiguration : IEntityTypeConfiguration<DebtMove>
{
    public void Configure(EntityTypeBuilder<DebtMove> entity)
    {
        entity.ToTable("DebtMove", "Payments");
        entity.MapTenantOwned();
        entity.MapRecord(m => new { m.TenantId, m.JournalEntryId });
        entity.MapEnumAsText(m => m.Status, nameof(DebtMove.Status));
        entity.Property(m => m.Reason).HasMaxLength(DebtMove.NoteMaxLength);
        entity.Property(m => m.EndNote).HasMaxLength(DebtMove.NoteMaxLength);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(m => new { m.TenantId, m.FromTenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(m => new { m.TenantId, m.AskedTenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Tenure>().WithMany()
            .HasForeignKey(m => new { m.TenantId, m.ToTenureId }).HasPrincipalKey(t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<StoredFile>().WithMany().HasForeignKey(m => m.AnswerFileId).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(m => m.AnswerFileId).IsUnique();
        entity.HasMany(m => m.Parts).WithOne()
            .HasForeignKey(p => new { p.TenantId, p.MoveId }).HasPrincipalKey(m => new { m.TenantId, m.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.Navigation(m => m.Parts).HasField("_parts");
        entity.HasIndex(m => new { m.TenantId, m.FromTenureId });
        entity.HasIndex(m => new { m.TenantId, m.AskedTenureId });
        entity.HasIndex(m => new { m.TenantId, m.ToTenureId });

        // One offer of a tenure's debts waits at a time.
        entity.HasIndex(m => new { m.TenantId, m.FromTenureId, m.Status }).IsUnique().HasDatabaseName("IX_DebtMove_Offered").HasFilter("\"Status\" = 'Offered'");
        entity.ToTable(t =>
        {
            t.HasCheckConstraint("CK_DebtMove_Asked", "(\"Status\" = 'ToOwner' AND \"AskedTenureId\" IS NULL) OR (\"Status\" <> 'ToOwner' AND \"AskedTenureId\" IS NOT NULL)");
            t.HasCheckConstraint(
                "CK_DebtMove_Ended",
                "(\"Status\" IN ('Offered', 'ToOwner') AND \"EndedAt\" IS NULL AND \"EndedByUserId\" IS NULL) OR (\"Status\" NOT IN ('Offered', 'ToOwner') AND \"EndedAt\" IS NOT NULL AND \"EndedByUserId\" IS NOT NULL)");
            t.HasCheckConstraint(
                "CK_DebtMove_Moved",
                "(\"ToTenureId\" IS NULL AND \"MovedOn\" IS NULL AND \"JournalEntryId\" IS NULL) OR (\"ToTenureId\" IS NOT NULL AND \"MovedOn\" IS NOT NULL AND \"Status\" IN ('Accepted', 'Denied', 'ToOwner'))");
        });
    }
}

internal sealed class DebtMovePartConfiguration : IEntityTypeConfiguration<DebtMovePart>
{
    public void Configure(EntityTypeBuilder<DebtMovePart> entity)
    {
        entity.ToTable("DebtMovePart", "Payments");
        entity.MapTenantOwned();
        entity.Property(p => p.AmountRials).HasColumnName("Amount");
        entity.Ignore(p => p.Amount);
        entity.HasOne<Obligation>().WithMany()
            .HasForeignKey(p => new { p.TenantId, p.ObligationId }).HasPrincipalKey(o => new { o.TenantId, o.Id }).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(p => new { p.TenantId, p.MoveId, p.ObligationId }).IsUnique().HasDatabaseName("IX_DebtMovePart_Obligation");
        entity.HasIndex(p => new { p.TenantId, p.ObligationId });
        entity.ToTable(t => t.HasCheckConstraint("CK_DebtMovePart_Amount", "\"Amount\" > 0"));

        // Parts never change: the migration adds TR_DebtMovePart_NoChange.
    }
}
