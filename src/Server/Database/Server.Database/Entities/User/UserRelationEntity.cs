namespace Server.Database.Entities;

public class UserRelationEntity
{
    public int OwnerUserId { get; set; }
    public int TargetUserId { get; set; }
    public bool IsContact { get; set; }
    public bool IsBlocked { get; set; }
}
