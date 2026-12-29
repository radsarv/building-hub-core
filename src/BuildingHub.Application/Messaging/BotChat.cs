using BuildingHub.Domain.Platform;

namespace BuildingHub.Application.Messaging;

/// <summary>The chat of the update being handled, with its language.</summary>
internal sealed record BotChat(IMessengerChannel Channel, Messenger Messenger, IncomingUpdate Update, BotText Text)
{
    public Task<ChannelResult<bool>> SendAsync(string text, Keyboard? keyboard, CancellationToken cancellationToken) =>
        Channel.SendAsync(new OutgoingMessage(Update.ChatId, text, keyboard), cancellationToken);

    /// <summary>Answers a pressed button in the message that holds it, so the old buttons go away; a typed message gets a new
    /// one.</summary>
    public Task<ChannelResult<bool>> ShowAsync(string text, Keyboard? keyboard, CancellationToken cancellationToken) =>
        Channel.EditOrSendAsync(Update.CallbackId is null ? null : Update.MessageId, new OutgoingMessage(Update.ChatId, text, keyboard), cancellationToken);

    /// <summary>Asks for the sender's own contact, or for a code from the site where the messenger shares none (R-0021
    /// FR-4).</summary>
    public Task<ChannelResult<bool>> AskContactAsync(string text, CancellationToken cancellationToken) => Channel.Capabilities.ContactSharing
        ? SendAsync(text, new ContactRequestKeyboard(Text["ShareContactButton"]), cancellationToken)
        : SendAsync(Text["AskLinkCode"], null, cancellationToken);
}
