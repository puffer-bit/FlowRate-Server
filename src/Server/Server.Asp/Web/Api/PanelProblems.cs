namespace Server.Asp.Web.Api;

/// <summary>Problem types the panel tells apart; the panel keeps the same strings in api/client.ts.</summary>
public static class PanelProblems
{
    /// <summary>A change of a coordinator's data refused because it is stopped: only a running one changes it.</summary>
    public const string CoordinatorNotRunning = "coordinator-not-running";
}
