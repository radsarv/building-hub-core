using BuildingHub.Domain.Identity;
using BuildingHub.Domain.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildingHub.Infrastructure.Persistence.Configurations;

internal sealed class MessengerAccountConfiguration : IEntityTypeConfiguration<MessengerAccount>
{
    /// <summary>One open link per messenger user.</summary>
    public const string SenderIndex = "IX_MessengerAccount_Messenger_ProviderUserId";

    public void Configure(EntityTypeBuilder<MessengerAccount> entity)
    {
        entity.ToTable("MessengerAccount", "Messaging");
        entity.MapTracked();
        entity.MapEnumAsText(a => a.Messenger, nameof(MessengerAccount.Messenger));
        entity.Property(a => a.VerifiedMobile).HasMaxLength(20).IsRequired();
        entity.Property(a => a.Handle).HasMaxLength(MessengerAccount.HandleMaxLength);
        entity.Property(a => a.WantsNotices).HasDefaultValue(true).HasSentinel(true);
        entity.Ignore(a => a.IsOpen);
        entity.HasOne<VerifiedPerson>().WithMany().HasForeignKey(a => a.PersonId).OnDelete(DeleteBehavior.Restrict);
        // A messenger user acts for one person, and a person has one open link per messenger (ADR 0018).
        entity.HasIndex(a => new { a.Messenger, a.ProviderUserId }).IsUnique().HasFilter("\"EndedAt\" IS NULL").HasDatabaseName(SenderIndex);
        entity.HasIndex(a => new { a.PersonId, a.Messenger }).IsUnique().HasFilter("\"EndedAt\" IS NULL").HasDatabaseName("IX_MessengerAccount_PersonId_Messenger");
    }
}

internal sealed class ReceivedUpdateConfiguration : IEntityTypeConfiguration<ReceivedUpdate>
{
    public void Configure(EntityTypeBuilder<ReceivedUpdate> entity)
    {
        entity.ToTable("ReceivedUpdate", "Messaging");
        entity.HasKey(u => new { u.Messenger, u.UpdateId }).HasName("PK_ReceivedUpdate");
        entity.MapEnumAsText(u => u.Messenger, nameof(ReceivedUpdate.Messenger));
        entity.HasIndex(u => u.ReceivedAt);
    }
}

internal sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> entity)
    {
        entity.ToTable("Conversation", "Messaging");
        entity.HasKey(c => new { c.Messenger, c.ChatId });
        entity.MapEnumAsText(c => c.Messenger, nameof(Conversation.Messenger));
        entity.MapEnumAsText(c => c.Step, nameof(Conversation.Step));
        entity.Property(c => c.ProvedMobile).HasMaxLength(20);
        entity.Property(c => c.FirstName).HasMaxLength(Domain.People.BuildingParty.NameMaxLength);
        entity.Property(c => c.LastName).HasMaxLength(Domain.People.BuildingParty.NameMaxLength);
        entity.Property(c => c.PendingData).HasMaxLength(Conversation.PendingDataMaxLength);
        entity.MapNullableEnumAsText(c => c.Form, nameof(Conversation.Form));
        entity.MapNullableEnumAsText(c => c.FormMethod, nameof(Conversation.FormMethod));
        entity.MapNullableEnumAsText(c => c.FormFund, nameof(Conversation.FormFund));
        entity.MapNullableEnumAsText(c => c.FormMoneyAccount, nameof(Conversation.FormMoneyAccount));
        entity.Property(c => c.FormPayee).HasMaxLength(Domain.Treasury.Expense.PayeeNameMaxLength);
        entity.Property(c => c.FormText).HasMaxLength(Domain.Ledger.JournalEntry.DescriptionMaxLength);
        entity.Property(c => c.FormReceiptText).HasMaxLength(Domain.Payments.PaymentClaim.ReceiptTextMaxLength);
    }
}

internal sealed class OutboundMessageConfiguration : IEntityTypeConfiguration<OutboundMessage>
{
    public void Configure(EntityTypeBuilder<OutboundMessage> entity)
    {
        entity.ToTable("OutboundMessage", "Messaging");
        entity.MapTracked();
        entity.MapEnumAsText(m => m.Messenger, nameof(OutboundMessage.Messenger));
        entity.MapEnumAsText(m => m.Status, nameof(OutboundMessage.Status));
        entity.Property(m => m.Text).HasMaxLength(OutboundMessage.TextMaxLength);
        entity.Property(m => m.LastError).HasMaxLength(200);
        entity.HasIndex(m => new { m.Status, m.NextAttemptAt });
    }
}
