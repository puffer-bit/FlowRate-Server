using Shared.Models;
using Server.Application.Abstractions.Gateway;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Sessions.Hybrid;

namespace Server.Application.Coordinator.Messaging;

public interface IMessageSender : IDisposable
{
    void SendMessageByUserId(int userId, BaseMessage message);
    void SendMessageById(string connectionId, BaseMessage message);
    /// <summary>
    /// Sends what is of no use when late: a connection still busy with earlier messages does not get it.
    /// </summary>
    void SendDroppable(IEnumerable<string> connectionIds, BaseMessage message);
    void BroadcastMessage(BaseMessage message);
    void BroadcastMessage(IEnumerable<int> userIds, BaseMessage message);
}