using Server.Core.Enums;
using Server.Application.Coordinator;
using Server.Application.Coordinator.Snapshots;
using Server.Application.Orchestrator.Settings;

namespace Server.Application.Orchestrator {
    /// <summary>
    /// Runs the coordinators of this server: starts them, applies their changed settings and stops them. The control
    /// panel reads them through it and changes them through <see cref="Control.ICoordinatorControl"/>.
    /// </summary>
    public interface IOrchestratorInstance
    {
        IOrchestratorInstanceContext Context { get; }
        ServerState State { get; }

        Task Configure();

        Task StartAsync(CancellationToken ct = default);
        /// <param name="notice">What the users of every coordinator are told; a restart when not given.</param>
        Task StopAsync(CancellationToken ct = default,
            Shared.Models.Notifications.Heartbeat.ServerRestartNotification? notice = null);

        /// <summary>The running coordinator, or null when it is stopped, failed or unknown.</summary>
        ICoordinatorInstance? GetCoordinator(string coordinatorId);
        /// <summary>Every configured coordinator, running or not, by name.</summary>
        IReadOnlyList<CoordinatorSnapshot> GetCoordinatorSnapshots();
        Task<CoordinatorCreationResult> CreateCoordinatorInstanceAsync(CreateCoordinator request, CancellationToken ct = default);

        /// <summary>Sends a message to every connected user of every running coordinator.</summary>
        void Broadcast(Shared.Models.BaseMessage message);

        /// <summary>A coordinator was attached to the pool, started, failed to start or was detached.</summary>
        event Action<string>? CoordinatorChanged;
    }

    public static class OrchestratorInstanceExtensions
    {
        /// <summary>The coordinator, running or not; null when there is no such coordinator.</summary>
        public static CoordinatorSnapshot? GetCoordinatorSnapshot(this IOrchestratorInstance orchestrator,
            string coordinatorId) =>
            orchestrator.GetCoordinatorSnapshots().FirstOrDefault(snapshot => snapshot.Id == coordinatorId);
    }
}
