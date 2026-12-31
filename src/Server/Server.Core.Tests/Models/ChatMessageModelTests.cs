using Server.Core.Models.TextChat;
using Server.Core.Models.TextChat.Messages;
using Server.Core.Models.TextChat.Messages.Content;
using Server.Core.Models.User;
using Shared.Enums;

namespace Server.Core.Tests.Models;

public class ChatMessageModelTests
{
    private const int ChatId = 7;
    private const int AuthorId = 1;
    private const int OtherUserId = 2;
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static ChatMessageModel Message(int chatId = ChatId) =>
        ChatMessageModel.Create(chatId, AuthorId, Now, new ChatTextContentModel { Text = "hello" });

    [Fact]
    public void Create_WithoutTextAndAttachments_Throws()
    {
        Assert.Throws<ArgumentException>(() => ChatMessageModel.Create(ChatId, AuthorId, Now, text: null));
    }

    [Fact]
    public void Create_DerivesDelayAndDisposalFromTimes()
    {
        var message = ChatMessageModel.Create(ChatId, AuthorId, Now, new ChatTextContentModel { Text = "x" },
            delayedSentTime: Now.AddHours(1));

        Assert.True(message.IsDelayed);
        Assert.False(message.IsDisposable);
        Assert.False(message.IsEdited);
    }

    [Fact]
    public void Edit_ByAuthor_ChangesTextAndEditTime()
    {
        var message = Message();
        var editTime = Now.AddMinutes(5);

        Assert.Equal(null, message.Edit(AuthorId, "changed", editTime));

        Assert.Equal("changed", message.TextContent!.Text);
        Assert.Equal(editTime, message.EditTime);
        Assert.True(message.IsEdited);
    }

    [Fact]
    public void Edit_ByOtherUser_IsRejected()
    {
        var message = Message();

        Assert.Equal(ErrorCode.InsufficientPermissions, message.Edit(OtherUserId, "changed", Now));
        Assert.Equal("hello", message.TextContent!.Text);
        Assert.False(message.IsEdited);
    }

    [Fact]
    public void ReplyTo_CopiesTargetAsItIsNow()
    {
        var target = Message();
        target.Id = 42;
        var reply = Message();

        reply.ReplyTo(target);
        target.Edit(AuthorId, "changed later", Now);

        Assert.Equal(42, reply.ReplyContent!.MessageId);
        Assert.Equal("hello", reply.ReplyContent.TextContent!.Text);
    }

    [Fact]
    public void ReplyTo_MessageOfOtherChat_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => Message().ReplyTo(Message(chatId: ChatId + 1)));
    }

    [Fact]
    public void AddReaction_IgnoresDuplicates()
    {
        var message = Message();

        Assert.True(message.AddReaction(OtherUserId, "👍"));
        Assert.False(message.AddReaction(OtherUserId, "👍"));
        Assert.Single(message.Reactions);

        Assert.True(message.RemoveReaction(OtherUserId, "👍"));
        Assert.Empty(message.Reactions);
    }

    [Fact]
    public void Message_CanBeDeletedByAuthorOrGroupOwner()
    {
        const int ownerId = 3;
        var group = ChatSessionModel.Create("coordinator", "group", creatorUserId: ownerId);
        group.SetAudience(ChatKind.Group, [ownerId, AuthorId, OtherUserId]);
        var message = Message();

        Assert.True(group.CanDeleteMessage(message, AuthorId));
        Assert.True(group.CanDeleteMessage(message, ownerId));
        Assert.False(group.CanDeleteMessage(message, OtherUserId));
    }

    [Fact]
    public void ServerChannelMessage_IsNotDeletedByTheChannelCreator_OnlyByItsAuthor()
    {
        const int creatorId = 3;
        var channel = ChatSessionModel.Create("coordinator", "channel", creatorUserId: creatorId);
        var message = Message();

        Assert.Equal(ChatKind.ServerChannel, channel.Kind);
        Assert.True(channel.CanDeleteMessage(message, AuthorId));
        Assert.False(channel.CanDeleteMessage(message, creatorId));
    }

    [Fact]
    public void Forward_KeepsTheFirstAuthor_AndLeavesTheRestBehind()
    {
        var message = ChatMessageModel.Create(1, 5, DateTimeOffset.UtcNow, new ChatTextContentModel { Text = "hi" });
        message.AddReaction(6, "👍");
        message.SetPinned(true, 6, DateTimeOffset.UtcNow);

        var twice = message.Forward(2, 6, DateTimeOffset.UtcNow, [], [], null).Forward(3, 7, DateTimeOffset.UtcNow, [], [], null);

        Assert.Equal((3, 7, 5), (twice.ChatId, twice.SenderUserId, twice.ForwardedFromUserId));
        Assert.Empty(twice.Reactions);
        Assert.False(twice.IsPinned);
        Assert.Equal(ErrorCode.InsufficientPermissions, twice.Edit(7, "other words", DateTimeOffset.UtcNow));
    }
}
