using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Shared.Enums.WebRTC;

namespace Server.Database.Entities
{
    [Table("VideoSessions")]
    public class HybridSessionEntity : SessionEntity
    {
        public required WebRTCEngine EngineType { get; set; }
        
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }
        public bool IsHostMustApprove { get; set; }
        public bool IsActive { get; set; }
        public int ConnectedUsersCount { get; set; }
        
        [MaxLength(36)]
        public int HostId { get; set; }
        
        [MaxLength(36)]
        public string? HostPeerId { get; set; }
    }
}
