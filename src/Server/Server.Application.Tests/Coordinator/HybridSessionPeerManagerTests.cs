using Server.Application.Mappers;
using Server.Application.Abstractions.Sfu;
using Shared.Models.Media;
using Microsoft.Extensions.Logging.Abstractions;
using Server.Application.Coordinator.Events;
using Server.Application.Tests.Fakes;
using Server.Core.Models.HybridSession;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Server.Application.Coordinator.Sessions.Hybrid.Peers;

namespace Server.Application.Tests.Coordinator;

public class HybridSessionPeerManagerTests
{
    private static readonly OutboundOffer VoiceOffer = Offer(11, "audio/opus", 111, 48000, 2);
    private static readonly OutboundOffer CameraOffer = Offer(21, "video/VP8", 96, 90000);
    private static readonly OutboundOffer ScreenOffer = Offer(31, "video/H264", 109, 90000);
    private static readonly OutboundOffer ScreenAudioOffer = Offer(41, "audio/opus", 111, 48000, 2);

    private static OutboundOffer Offer(uint ssrc, string mimeType, int payloadType, int clockRate, int channels = 0) => new()
    {
        Mid = ssrc.ToString(System.Globalization.CultureInfo.InvariantCulture),
        SSRC = ssrc,
        Codecs = [new OfferedCodec { MimeType = mimeType, PayloadType = payloadType, ClockRate = clockRate, Channels = channels }]
    };

    private const int HostId = 1;
    private const int GuestId = 2;
    private const int OtherGuestId = 3;

    private readonly FakeSfuGateway _gateway = new();
    private readonly RecordingEventBus _events = new();

    private async Task<HybridSessionPeerManager> CreateManager(bool isApprovalRequired = false,
        HybridSessionModel? model = null)
    {
        model ??= HybridSessionModel.Create("coordinator", "room", 10, WebRTCEngine.Mediasoup, isApprovalRequired);
        model.Id = 7;

        var manager = new HybridSessionPeerManager(NullLogger.Instance, _events, model);
        await manager.ChangeGatewayAsync(_gateway);
        return manager;
    }

    private static async Task JoinAndConnect(HybridSessionPeerManager manager, params int[] userIds)
    {
        foreach (var userId in userIds)
        {
            Assert.Equal(null, (await manager.AddPeerAsync(userId, "epoch")).result);
            Assert.Equal(null,
                await manager.ConnectPeerAsync(userId, FakeSfuGateway.Dtls()));
        }
    }

    private static HybridSessionPeerState StateOf(HybridSessionPeerManager manager, int userId) =>
        manager.GetAllPeerSnapshots()[userId].State;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveReplacedPeer_NotifiesTheDeviceBeforeDeparture(bool nodeAvailable)
    {
        using var manager = await CreateManager();
        if (!nodeAvailable) await manager.ChangeGatewayAsync(null);
        Assert.Null((await manager.AddPeerAsync(GuestId, "epoch", "phone")).result);

        Assert.Null(await manager.RemoveReplacedPeerAsync(GuestId));

        Assert.False(manager.HasPeer(GuestId));
        var replaced = Assert.Single(_events.Of<HybridSessionPeerReplacedEvent>());
        Assert.Equal(new HybridSessionPeerReplacedEvent(7, GuestId, "phone"), replaced);
        var left = Assert.Single(_events.Of<HybridSessionPeerLeftEvent>());
        var events = _events.Events.ToList();
        Assert.True(events.IndexOf(replaced) < events.IndexOf(left));
        if (nodeAvailable) Assert.Equal(1, _gateway.CallCount("ClosePeerTransport"));
    }

    [Fact]
    public async Task RemoveReplacedPeer_MissingPeerDoesNotNotifyADevice()
    {
        using var manager = await CreateManager();

        Assert.Equal(ErrorCode.PeerNotFound, await manager.RemoveReplacedPeerAsync(GuestId));

        Assert.Empty(_events.Of<HybridSessionPeerReplacedEvent>());
        Assert.Empty(_events.Of<HybridSessionPeerLeftEvent>());
    }

    [Fact]
    public async Task Camera_AutoRoutesToConnectedPeers_AndLateJoiners_WithoutScreenAudio()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (error, camera) = await manager.StartVideoShareAsync(HostId, CameraOffer);
        Assert.Null(error);
        Assert.Equal(MediaSourceType.Camera, camera!.SourceType);
        var first = Assert.Single(_events.Of<HybridSessionPeerStartedVideoShareEvent>());
        Assert.Equal(GuestId, first.ListenerUserId);
        Assert.Equal(MediaType.Video, first.Inbound.MediaType);
        Assert.Equal(MediaSourceType.Camera, first.Inbound.SourceType);
        Assert.Equal(camera, (await manager.StartVideoShareAsync(HostId, CameraOffer)).outbound);
        Assert.Single(_events.Of<HybridSessionPeerStartedVideoShareEvent>());
        await JoinAndConnect(manager, OtherGuestId);
        Assert.Equal(2, _events.Of<HybridSessionPeerStartedVideoShareEvent>().Count);
        Assert.Contains(_events.Of<HybridSessionPeerStartedVideoShareEvent>(), e => e.ListenerUserId == OtherGuestId);
        Assert.Empty(_events.Of<HybridSessionPeerStartedVoiceShareEvent>());
        Assert.False(manager.GetAllPeerSnapshots()[HostId].IsScreenShareActive);
        // Everyone who sees the session hears of the camera once, whoever receives it
        Assert.Equal(HostId, Assert.Single(_events.Of<HybridSessionPeerAnnouncedVideoShareEvent>()).UserId);
        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsCameraActive);
    }

    [Fact]
    public async Task Camera_StopAndRestartAreIndependentOfScreen_AndLeaveReleasesCamera()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, camera) = await manager.StartVideoShareAsync(HostId, CameraOffer);
        var (_, screen, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);
        Assert.Null(await manager.StopVideoShareAsync(HostId, HostId));
        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{camera!.Id}"));
        Assert.Equal(0, _gateway.CallCount($"RemoveOutbound:{screen!.Id}"));
        Assert.Single(_events.Of<HybridSessionPeerStoppedVideoShareEvent>());
        Assert.False(manager.GetAllPeerSnapshots()[HostId].IsCameraActive);
        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsScreenShareActive);
        Assert.Null(await manager.StopVideoShareAsync(HostId, HostId));
        Assert.Single(_events.Of<HybridSessionPeerStoppedVideoShareEvent>());
        var (_, restarted) = await manager.StartVideoShareAsync(HostId, CameraOffer);
        Assert.NotEqual(camera.Id, restarted!.Id);
        await manager.RemovePeerAsync(HostId);
        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{restarted.Id}"));
    }

    [Fact]
    public async Task Camera_WaitingForAdmissionCannotPublish()
    {
        var manager = await CreateManager(isApprovalRequired: true);
        await manager.AddPeerAsync(GuestId, "epoch");
        Assert.Equal(ErrorCode.NotAdmitted, (await manager.StartVideoShareAsync(GuestId, CameraOffer)).result);
        Assert.Empty(_events.Of<HybridSessionPeerStartedVideoShareEvent>());
    }

    // Joining

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddPeer_AtCapacity_RejectsNewPeersButAllowsRejoiningAndReusesFreedSlots(bool ready)
    {
        var model = HybridSessionModel.Create("coordinator", "room", 2, WebRTCEngine.Mediasoup, true);
        var manager = await CreateManager(model: model);
        _gateway.IsConnected = ready;
        Assert.Null((await manager.AddPeerAsync(HostId, "epoch", "host")).result);
        Assert.Null((await manager.AddPeerAsync(GuestId, "epoch", "guest")).result);
        var transports = _gateway.CallCount("CreatePeerTransport");
        var joined = _events.Of<HybridSessionPeerJoinedEvent>().Count;

        var (error, transport) = await manager.AddPeerAsync(OtherGuestId, "epoch");

        Assert.Equal(ErrorCode.SessionFull, error);
        Assert.Null(transport);
        Assert.False(manager.HasPeer(OtherGuestId));
        Assert.Equal(transports, _gateway.CallCount("CreatePeerTransport"));
        Assert.Equal(joined, _events.Of<HybridSessionPeerJoinedEvent>().Count);
        Assert.Null((await manager.AddPeerAsync(GuestId, "next", "other-device")).result);
        Assert.Equal(2, manager.GetAllPeerSnapshots().Count);

        Assert.Null(await manager.RemovePeerAsync(GuestId));
        Assert.Null((await manager.AddPeerAsync(OtherGuestId, "epoch")).result);
        Assert.Equal(2, manager.GetAllPeerSnapshots().Count);
    }

    [Fact]
    public async Task AddPeer_ConcurrentJoins_CannotExceedCapacity()
    {
        var model = HybridSessionModel.Create("coordinator", "room", 2, WebRTCEngine.Mediasoup);
        var manager = await CreateManager(model: model);
        await manager.AddPeerAsync(HostId, "epoch");

        var results = await Task.WhenAll(Enumerable.Range(10, 20)
            .Select(id => manager.AddPeerAsync(id, "epoch")));

        Assert.Single(results, result => result.result == null);
        Assert.Equal(19, results.Count(result => result.result == ErrorCode.SessionFull));
        Assert.Equal(2, manager.GetAllPeerSnapshots().Count);
    }

    [Fact]
    public async Task AddPeer_UsesUpdatedCapacity()
    {
        var model = HybridSessionModel.Create("coordinator", "room", 2, WebRTCEngine.Mediasoup);
        var manager = await CreateManager(model: model);
        await JoinAndConnect(manager, HostId, GuestId);
        model.ChangeCapacity(1);
        Assert.Equal(ErrorCode.SessionFull, (await manager.AddPeerAsync(OtherGuestId, "epoch")).result);
        Assert.Null((await manager.AddPeerAsync(HostId, "epoch")).result);
        model.ChangeCapacity(3);
        Assert.Null((await manager.AddPeerAsync(OtherGuestId, "epoch")).result);
    }

    [Fact]
    public async Task RemovePeer_AnnouncesLeaveBeforeSfuCleanup_AndReleasesResourcesInParallel()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        await manager.StartVoiceShareAsync(GuestId, VoiceOffer);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);
        _gateway.MediaRemovalGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var removal = manager.RemovePeerAsync(HostId);
        try
        {
            Assert.False(removal.IsCompleted);
            Assert.False(manager.HasPeer(HostId));
            Assert.Equal(HostId, Assert.Single(_events.Of<HybridSessionPeerLeftEvent>()).UserId);
            Assert.Equal(3, _gateway.Calls.Count(c => c.StartsWith("RemoveOutbound:")));
            Assert.Single(_gateway.Calls, c => c.StartsWith($"RemoveInbound:in-{HostId}-"));
            Assert.Empty(_events.Of<HybridSessionPeerStoppedVoiceShareEvent>());
            Assert.Empty(_events.Of<HybridSessionPeerStoppedScreenShareEvent>());
        }
        finally
        {
            _gateway.MediaRemovalGate.TrySetResult();
            await removal;
        }
        Assert.Equal(1, _gateway.CallCount($"ClosePeerTransport:{HostId}"));
    }

    [Fact]
    public async Task Rejoin_WhenOneResourceCleanupFails_ReleasesTheOthersAndForgetsOldRoutes()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, guestVoice) = await manager.StartVoiceShareAsync(GuestId, VoiceOffer);
        var (_, voice) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        var (_, screen, audio) = await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);
        var failedInbound = $"RemoveInbound:in-{HostId}-{guestVoice!.Id}";
        _gateway.FailRemovalFor.Add(failedInbound);

        Assert.Null((await manager.AddPeerAsync(HostId, "new-epoch")).result);

        Assert.Equal(1, _gateway.CallCount(failedInbound));
        foreach (var outbound in new[] { voice!, screen!, audio! })
            Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{outbound.Id}"));
        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsMicrophoneMuted);
        Assert.False(manager.GetAllPeerSnapshots()[HostId].IsScreenShareActive);
        var (_, nextVoice) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        Assert.NotEqual(voice!.Id, nextVoice!.Id);
    }

    [Fact]
    public async Task RemovePeer_ReleasesVoiceWithoutAnnouncingAnIntermediateMute()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, outbound) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        await manager.RemovePeerAsync(HostId);

        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{outbound!.Id}"));
        Assert.Empty(_events.Of<HybridSessionPeerStoppedVoiceShareEvent>());
        Assert.Empty(_events.Of<HybridSessionPeerMuteMicrophoneEvent>());
        Assert.Equal(HostId, Assert.Single(_events.Of<HybridSessionPeerLeftEvent>()).UserId);
    }

    [Fact]
    public async Task Microphone_StaysMutedUntilVoiceStarts_AndMuteStateIsAnnounced()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);

        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsMicrophoneMuted);
        Assert.True(Assert.Single(_events.Of<HybridSessionPeerJoinedEvent>()).Peer.IsMicrophoneMuted);

        await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        Assert.False(manager.GetAllPeerSnapshots()[HostId].IsMicrophoneMuted);
        Assert.Equal(HostId, Assert.Single(_events.Of<HybridSessionPeerUnmuteMicrophoneEvent>()).UserId);

        await manager.StopVoiceShareAsync(HostId, HostId);

        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsMicrophoneMuted);
        Assert.Equal(HostId, Assert.Single(_events.Of<HybridSessionPeerMuteMicrophoneEvent>()).UserId);
    }

    [Fact]
    public async Task AddPeer_WhenSfuIsNotConnected_JoinsWhileWaitingForServer()
    {
        var manager = await CreateManager();
        _gateway.IsConnected = false;

        var (result, transport) = await manager.AddPeerAsync(HostId, "epoch");

        Assert.Null(result);
        Assert.Null(transport);
        Assert.True(manager.HasPeer(HostId));
        Assert.Equal(HybridSessionPeerState.WaitingForServer, StateOf(manager, HostId));
        Assert.Empty(_gateway.Calls);
        Assert.Equal(HybridSessionPeerState.WaitingForServer,
            Assert.Single(_events.Of<HybridSessionPeerJoinedEvent>()).Peer.State);
    }

    [Fact]
    public async Task AddPeer_LoadsTheSfuSessionOnlyForTheFirstPeer()
    {
        var manager = await CreateManager();

        var (result, transport) = await manager.AddPeerAsync(HostId, "epoch");
        await manager.AddPeerAsync(GuestId, "epoch");

        Assert.Equal(null, result);
        Assert.NotNull(transport);
        Assert.Equal(1, _gateway.CallCount("LoadSession"));
        Assert.Equal(2, _events.Of<HybridSessionPeerJoinedEvent>().Count);
    }

    [Fact]
    public async Task AddPeer_WhenTransportFails_LeavesNoPeerAndUnloadsTheSession()
    {
        var manager = await CreateManager();
        _gateway.TransportResult = SFUTransportCreateResult.SFUNodeError;

        var (result, _) = await manager.AddPeerAsync(HostId, "epoch");

        Assert.Equal(ErrorCode.SFUError, result);
        Assert.False(manager.HasPeer(HostId));
        Assert.Equal(1, _gateway.CallCount("UnloadSession"));
        Assert.Empty(_events.Of<HybridSessionPeerJoinedEvent>());
    }

    [Fact]
    public async Task AddPeer_AfterTheSfuNodeChanged_LoadsTheSessionOnTheNewNode()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);

        var newNode = new FakeSfuGateway { NodeId = 2 };
        await manager.ChangeGatewayAsync(newNode);
        Assert.Equal(HybridSessionPeerState.WaitingForServer, StateOf(manager, HostId));

        var (result, _) = await manager.AddPeerAsync(HostId, "epoch");

        Assert.Equal(null, result);
        Assert.Equal(1, newNode.CallCount("LoadSession"));
        Assert.Single(_events.Of<HybridSessionSFUNodeChangedEvent>());
    }

    [Fact]
    public async Task ChangeGateway_UnloadsTheSessionFromTheOldNode()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);

        await manager.ChangeGatewayAsync(new FakeSfuGateway { NodeId = 2 });

        Assert.Equal(1, _gateway.CallCount("UnloadSession"));
    }

    [Fact]
    public async Task ChangeGateway_ToNoNode_KeepsThePeersWaitingForANode()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        await manager.ChangeGatewayAsync(null);

        Assert.Null(manager.CurrentGateway);
        Assert.False(manager.IsReady);
        Assert.Equal(HybridSessionPeerState.WaitingForServer, StateOf(manager, HostId));
        Assert.Equal(HybridSessionPeerState.WaitingForServer, StateOf(manager, GuestId));
        Assert.Empty(_events.Of<HybridSessionPeerKickedEvent>());
        var changed = Assert.Single(_events.Of<HybridSessionStateChangedEvent>());
        Assert.Equal(HybridSessionNodeState.WaitingForSFUNode, changed.State);
        Assert.Equal(1, _gateway.CallCount("UnloadSession"));
        var (result, transport) = await manager.AddPeerAsync(HostId, "epoch");
        Assert.Null(result);
        Assert.Null(transport);

        // The detached node is not followed any more
        await _gateway.RaiseConnectionLost();
        Assert.Empty(_events.Of<HybridSessionSFUNodeDisconnectedEvent>());
    }

    [Fact]
    public async Task ChangeGateway_ToNoNode_WhenTheNodeIsDown_DoesNotCallIt()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await _gateway.RaiseConnectionLost();
        var callsBefore = _gateway.Calls.Count;

        await manager.ChangeGatewayAsync(null);

        Assert.True(manager.HasPeer(HostId));
        Assert.Equal(callsBefore, _gateway.Calls.Count);
    }

    [Fact]
    public async Task ChangeGateway_FromNoNode_ActivatesTheSessionAndLetsThePeersRejoin()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await manager.ChangeGatewayAsync(null);

        var newNode = new FakeSfuGateway { NodeId = 2 };
        await manager.ChangeGatewayAsync(newNode);

        Assert.Equal([HybridSessionNodeState.WaitingForSFUNode, HybridSessionNodeState.Active],
            _events.Of<HybridSessionStateChangedEvent>().Select(changed => changed.State));
        Assert.Single(_events.Of<HybridSessionSFUNodeChangedEvent>());
        Assert.Equal(HybridSessionPeerState.WaitingForServer, StateOf(manager, HostId));
        Assert.Equal(null, (await manager.AddPeerAsync(HostId, "epoch")).result);
        Assert.Equal(1, newNode.CallCount("LoadSession"));
    }

    [Fact]
    public async Task ChangeGateway_ToNoNode_Twice_ReportsTheStateOnce()
    {
        var manager = await CreateManager();

        await manager.ChangeGatewayAsync(null);
        await manager.ChangeGatewayAsync(null);

        Assert.Single(_events.Of<HybridSessionStateChangedEvent>());
    }

    [Fact]
    public async Task RemovePeer_WhenTheNodeIsDown_StillLetsThePeerLeave()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await _gateway.RaiseConnectionLost();
        var callsBefore = _gateway.Calls.Count;

        Assert.Equal(null, await manager.RemovePeerAsync(HostId));

        Assert.False(manager.HasPeer(HostId));
        Assert.Equal(callsBefore, _gateway.Calls.Count);
    }

    [Fact]
    public async Task AddPeer_AfterTheSfuConnectionWasLost_LoadsTheSessionAgain()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);

        await _gateway.RaiseConnectionLost();
        Assert.Equal(HybridSessionPeerState.WaitingForServer, StateOf(manager, HostId));
        Assert.Single(_events.Of<HybridSessionSFUNodeDisconnectedEvent>());

        await _gateway.RaiseConnected();
        await manager.AddPeerAsync(HostId, "epoch");

        Assert.Equal(2, _gateway.CallCount("LoadSession"));
    }

    [Fact]
    public async Task AddPeer_RejectedPeer_WaitsForApprovalAgain()
    {
        var manager = await CreateManager(isApprovalRequired: true);
        await manager.AddPeerAsync(HostId, "epoch");
        await manager.AddPeerAsync(GuestId, "epoch");
        await manager.RejectPeerAsync(HostId, GuestId);

        var (result, _) = await manager.AddPeerAsync(GuestId, "epoch");

        Assert.Equal(null, result);
        Assert.Equal(HybridSessionPeerState.WaitingForApprove, StateOf(manager, GuestId));
    }

    // Devices

    [Fact]
    public async Task AddPeer_WithoutAnAssignedNode_JoinsAndCanLeave()
    {
        var manager = await CreateManager();
        await manager.ChangeGatewayAsync(null);

        var (result, transport) = await manager.AddPeerAsync(GuestId, "epoch", "device");

        Assert.Null(result);
        Assert.Null(transport);
        Assert.True(manager.IsPeerOf(GuestId, "device"));
        Assert.Equal(HybridSessionPeerState.WaitingForServer, StateOf(manager, GuestId));
        Assert.Equal(ErrorCode.SFUUnavailable, await manager.ConnectPeerAsync(GuestId, FakeSfuGateway.Dtls()));
        Assert.Null(await manager.RemovePeerAsync(GuestId));
        Assert.False(manager.HasPeer(GuestId));
        Assert.Empty(_gateway.Calls);
    }

    [Fact]
    public async Task AddPeer_WhileWaitingForNode_CanTakeOverFromAnotherDevice()
    {
        var manager = await CreateManager();
        await manager.ChangeGatewayAsync(null);
        await manager.AddPeerAsync(GuestId, "epoch", "old");

        var (result, transport) = await manager.AddPeerAsync(GuestId, "epoch", "new");

        Assert.Null(result);
        Assert.Null(transport);
        Assert.True(manager.IsPeerOf(GuestId, "new"));
        Assert.False(manager.IsPeerOf(GuestId, "old"));
        Assert.Single(manager.GetAllPeerSnapshots());
        Assert.Single(_events.Of<HybridSessionPeerReplacedEvent>());
        Assert.Empty(_gateway.Calls);
    }

    [Fact]
    public async Task AddPeer_JoinedWithoutANode_CreatesTransportOnceANodeIsAssigned()
    {
        var manager = await CreateManager();
        await manager.ChangeGatewayAsync(null);
        await manager.AddPeerAsync(GuestId, "epoch");
        var replacement = new FakeSfuGateway { NodeId = 2 };

        await manager.ChangeGatewayAsync(replacement);
        var (result, transport) = await manager.AddPeerAsync(GuestId, "new-epoch");

        Assert.Null(result);
        Assert.NotNull(transport);
        Assert.Single(manager.GetAllPeerSnapshots());
        Assert.Equal(1, replacement.CallCount("LoadSession"));
        Assert.Null(await manager.ConnectPeerAsync(GuestId, FakeSfuGateway.Dtls()));
        Assert.Equal(HybridSessionPeerState.Connected, StateOf(manager, GuestId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WaitingForNode_DoesNotBypassHostAdmission(bool approve)
    {
        var manager = await CreateManager(isApprovalRequired: true);
        await manager.ChangeGatewayAsync(null);
        await manager.AddPeerAsync(GuestId, "epoch");

        var result = approve
            ? await manager.ApprovePeerAsync(HostId, GuestId)
            : await manager.RejectPeerAsync(HostId, GuestId);

        Assert.Null(result);
        if (approve)
        {
            Assert.True(manager.GetAllPeerSnapshots()[GuestId].IsApproved);
            Assert.Equal(HybridSessionPeerState.WaitingForServer, StateOf(manager, GuestId));
        }
        else
            Assert.False(manager.HasPeer(GuestId));
        Assert.Empty(_gateway.Calls);
    }

    [Fact]
    public async Task GatewayEvents_UpdateTheSessionAvailability()
    {
        var manager = await CreateManager();

        await _gateway.RaiseConnectionLost();
        await _gateway.RaiseConnected();

        Assert.Equal([HybridSessionNodeState.WaitingForSFUNode, HybridSessionNodeState.Active],
            _events.Of<HybridSessionStateChangedEvent>().Select(e => e.State));
        Assert.True(manager.IsReady);
    }

    [Fact]
    public async Task ChangeGateway_ToAnUnavailableNode_WaitsUntilItConnects()
    {
        var manager = await CreateManager();
        var replacement = new FakeSfuGateway { NodeId = 2, IsConnected = false };

        await manager.ChangeGatewayAsync(replacement);
        Assert.False(manager.IsReady);
        Assert.Equal(HybridSessionNodeState.WaitingForSFUNode,
            Assert.Single(_events.Of<HybridSessionStateChangedEvent>()).State);

        await replacement.RaiseConnected();
        Assert.True(manager.IsReady);
        Assert.Equal(HybridSessionNodeState.Active, _events.Of<HybridSessionStateChangedEvent>().Last().State);
    }

    [Fact]
    public async Task ChangeGateway_IgnoresAlreadyQueuedEventsFromTheOldNode()
    {
        var manager = await CreateManager();
        var lost = _gateway.CaptureConnectionLostHandlers()!;
        var connected = _gateway.CaptureConnectedHandlers()!;
        var replacement = new FakeSfuGateway { NodeId = 2 };
        await manager.ChangeGatewayAsync(replacement);
        await JoinAndConnect(manager, HostId);

        _gateway.IsConnected = false;
        await lost();
        _gateway.IsConnected = true;
        await connected();

        Assert.Same(replacement, manager.CurrentGateway);
        Assert.Empty(_events.Of<HybridSessionSFUNodeDisconnectedEvent>());
        Assert.Empty(_events.Of<HybridSessionSFUNodeConnectedEvent>());
        Assert.NotEqual(HybridSessionPeerState.WaitingForServer, StateOf(manager, HostId));
        Assert.Null(await manager.ConnectPeerAsync(HostId, FakeSfuGateway.Dtls()));
        Assert.Equal(1, replacement.CallCount("LoadSession"));
    }

    [Fact]
    public async Task AddPeer_FromAnotherConnection_TakesThePeerOverAndReportsTheOldOne()
    {
        var manager = await CreateManager();
        await manager.AddPeerAsync(GuestId, "epoch", "phone");
        await manager.ConnectPeerAsync(GuestId, FakeSfuGateway.Dtls());

        var (result, transport) = await manager.AddPeerAsync(GuestId, "epoch", "desktop");

        Assert.Equal(null, result);
        Assert.NotNull(transport);
        var replaced = Assert.Single(_events.Of<HybridSessionPeerReplacedEvent>());
        Assert.Equal(new HybridSessionPeerReplacedEvent(7, GuestId, "phone"), replaced);
        Assert.Equal(HybridSessionPeerState.Connecting, StateOf(manager, GuestId));
        Assert.True(manager.IsPeerOf(GuestId, "desktop"));
        Assert.False(manager.IsPeerOf(GuestId, "phone"));
    }

    [Fact]
    public async Task AddPeer_AgainFromTheSameConnection_ReplacesNothing()
    {
        var manager = await CreateManager();
        await manager.AddPeerAsync(GuestId, "epoch", "phone");

        await manager.AddPeerAsync(GuestId, "epoch", "phone");

        Assert.Empty(_events.Of<HybridSessionPeerReplacedEvent>());
    }

    [Fact]
    public async Task IsPeerOf_UserNotInTheSession_IsTrue()
    {
        var manager = await CreateManager();

        Assert.True(manager.IsPeerOf(GuestId, "phone"));
    }

    [Fact]
    public async Task RemovePeerOfConnection_TheConnectionTheUserLeft_KeepsThePeer()
    {
        var manager = await CreateManager();
        await manager.AddPeerAsync(GuestId, "epoch", "phone");
        await manager.AddPeerAsync(GuestId, "epoch", "desktop");

        Assert.Equal(ErrorCode.PeerNotFound, await manager.RemovePeerOfConnectionAsync(GuestId, "phone"));
        Assert.True(manager.HasPeer(GuestId));

        Assert.Equal(null, await manager.RemovePeerOfConnectionAsync(GuestId, "desktop"));
        Assert.False(manager.HasPeer(GuestId));
        Assert.Single(_events.Of<HybridSessionPeerLeftEvent>());
    }

    [Fact]
    public async Task StartVoiceShare_GoesToTheConnectionTheListenerTakesPartFrom()
    {
        var manager = await CreateManager();
        await manager.AddPeerAsync(HostId, "epoch", "host");
        await manager.ConnectPeerAsync(HostId, FakeSfuGateway.Dtls());
        await manager.AddPeerAsync(GuestId, "epoch", "guest");
        await manager.ConnectPeerAsync(GuestId, FakeSfuGateway.Dtls());

        await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        var started = Assert.Single(_events.Of<HybridSessionPeerStartedVoiceShareEvent>());
        Assert.Equal(GuestId, started.ListenerUserId);
        Assert.Equal("guest", started.ListenerConnectionId);
    }

    [Fact]
    public async Task Poke_GoesToTheConnectionThePokedUserTakesPartFrom()
    {
        var manager = await CreateManager();
        await manager.AddPeerAsync(HostId, "epoch", "host");
        await manager.AddPeerAsync(GuestId, "epoch", "guest");

        await manager.PokeAsync(HostId, GuestId, "hi");

        Assert.Equal("guest", Assert.Single(_events.Of<HybridSessionPeerPokedEvent>()).ConnectionId);
    }

    // Admission

    [Fact]
    public async Task ApprovePeer_PendingGuest_BecomesConnectedAndIsAnnouncedOnce()
    {
        var manager = await CreateManager(isApprovalRequired: true);
        await JoinAndConnect(manager, HostId);
        await manager.AddPeerAsync(GuestId, "epoch");
        await manager.ConnectPeerAsync(GuestId, FakeSfuGateway.Dtls());
        Assert.Equal(HybridSessionPeerState.WaitingForApprove, StateOf(manager, GuestId));

        Assert.Equal(null, await manager.ApprovePeerAsync(HostId, GuestId));
        Assert.Equal(null, await manager.ApprovePeerAsync(HostId, GuestId));

        Assert.Equal(HybridSessionPeerState.Connected, StateOf(manager, GuestId));
        var approved = Assert.Single(_events.Of<HybridSessionPeerApprovedEvent>());
        Assert.Equal(HostId, approved.InitiatorUserId);
    }

    [Fact]
    public async Task ApprovePeer_GuestThatNeedsNoApproval_IsNotAnnounced()
    {
        var manager = await CreateManager(isApprovalRequired: false);
        await JoinAndConnect(manager, HostId, GuestId);

        Assert.Equal(null, await manager.ApprovePeerAsync(HostId, GuestId));

        Assert.Empty(_events.Of<HybridSessionPeerApprovedEvent>());
    }

    [Fact]
    public async Task RejectPeer_RemovesThePeerAndClosesItsTransport()
    {
        var manager = await CreateManager(isApprovalRequired: true);
        await manager.AddPeerAsync(HostId, "epoch");
        await manager.AddPeerAsync(GuestId, "epoch");

        Assert.Equal(null, await manager.RejectPeerAsync(HostId, GuestId, "no"));

        Assert.False(manager.HasPeer(GuestId));
        Assert.Equal(1, _gateway.CallCount($"ClosePeerTransport:{GuestId}"));
        Assert.Single(_events.Of<HybridSessionPeerRejectedEvent>());
    }

    [Fact]
    public async Task PendingGuest_CannotShareMedia_UntilApproved()
    {
        var manager = await CreateManager(isApprovalRequired: true);
        await JoinAndConnect(manager, HostId);
        await manager.AddPeerAsync(GuestId, "epoch");
        await manager.ConnectPeerAsync(GuestId, FakeSfuGateway.Dtls());

        Assert.Equal(ErrorCode.NotAdmitted, (await manager.StartVoiceShareAsync(GuestId, VoiceOffer)).result);
        Assert.Equal(ErrorCode.NotAdmitted, (await manager.StartVideoShareAsync(GuestId, CameraOffer)).result);
        Assert.Equal(ErrorCode.NotAdmitted, (await manager.StartScreenShareAsync(GuestId, ScreenOffer, ScreenAudioOffer)).result);
        Assert.Equal(0, _gateway.CallCount($"AddOutbound:{GuestId}"));

        await manager.ApprovePeerAsync(HostId, GuestId);

        Assert.Equal(null, (await manager.StartVoiceShareAsync(GuestId, VoiceOffer)).result);
    }

    // Leaving

    [Fact]
    public async Task AddPeer_PastCapacity_JoinsAFullSession_ButStillWaitsForApproval()
    {
        var model = HybridSessionModel.Create("coordinator", "room", 2, WebRTCEngine.Mediasoup, true);
        var manager = await CreateManager(model: model);
        await JoinAndConnect(manager, HostId);
        await manager.AddPeerAsync(GuestId, "epoch");

        Assert.Equal(ErrorCode.SessionFull, (await manager.AddPeerAsync(OtherGuestId, "epoch")).result);
        Assert.Null((await manager.AddPeerAsync(OtherGuestId, "epoch", options: new PeerJoinOptions(PastCapacity: true))).result);

        Assert.Equal(HybridSessionPeerState.WaitingForApprove, StateOf(manager, OtherGuestId));
    }

    [Fact]
    public async Task KickPeer_RemovesTheTargetAndNotTheInitiator()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        var result = await manager.KickPeerAsync(HostId, GuestId, "bye");

        Assert.Equal(null, result);
        Assert.True(manager.HasPeer(HostId));
        Assert.False(manager.HasPeer(GuestId));
        var kicked = Assert.Single(_events.Of<HybridSessionPeerKickedEvent>());
        Assert.Equal((GuestId, HostId, "bye"), (kicked.UserId, kicked.InitiatorUserId, kicked.Reason));
    }

    [Fact]
    public async Task KickPeer_Self_IsRefusedAndKeepsThePeer()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        var result = await manager.KickPeerAsync(HostId, HostId);

        Assert.Equal(ErrorCode.CannotTargetSelf, result);
        Assert.True(manager.HasPeer(HostId));
        Assert.Empty(_events.Of<HybridSessionPeerKickedEvent>());
    }

    [Fact]
    public async Task RemovePeer_LastPeerLeaving_UnloadsTheSession()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        await manager.RemovePeerAsync(GuestId);
        Assert.Equal(0, _gateway.CallCount("UnloadSession"));

        await manager.RemovePeerAsync(HostId);

        Assert.Equal(1, _gateway.CallCount("UnloadSession"));
        Assert.Equal(2, _events.Of<HybridSessionPeerLeftEvent>().Count);
    }

    [Fact]
    public async Task RemovePeer_UnknownPeer_ReturnsPeerNotExists()
    {
        var manager = await CreateManager();

        Assert.Equal(ErrorCode.PeerNotFound, await manager.RemovePeerAsync(GuestId));
    }

    [Fact]
    public async Task KickAllPeers_KicksEveryoneWithoutInitiatorAndUnloads()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        await manager.KickAllPeersAsync("closing");

        Assert.Empty(manager.GetAllPeerSnapshots());
        var kicked = _events.Of<HybridSessionPeerKickedEvent>();
        Assert.Equal(2, kicked.Count);
        Assert.All(kicked, e => Assert.Null(e.InitiatorUserId));
        Assert.Equal(1, _gateway.CallCount("UnloadSession"));
    }

    // Voice

    [Fact]
    public async Task StartVoiceShare_IsConsumedOnlyByConnectedListeners()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        await manager.AddPeerAsync(OtherGuestId, "epoch"); // joined, transport not connected yet

        var (result, outbound) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        Assert.Equal(null, result);
        Assert.NotNull(outbound);
        var started = Assert.Single(_events.Of<HybridSessionPeerStartedVoiceShareEvent>());
        Assert.Equal((HostId, GuestId), (started.UserId, started.ListenerUserId));
        Assert.Equal(0, _gateway.CallCount($"AddInbound:{OtherGuestId}"));
    }

    [Fact]
    public async Task StartVoiceShare_Twice_ReturnsTheSameOutbound()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        var (_, first) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        var (_, second) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        Assert.Equal(first, second);
        Assert.Equal(1, _gateway.CallCount($"AddOutbound:{HostId}"));
        Assert.Equal(1, _gateway.CallCount($"AddInbound:{GuestId}"));
    }

    [Fact]
    public async Task ConnectPeer_ConsumesVoiceThatIsAlreadyShared()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        await JoinAndConnect(manager, GuestId);

        var started = Assert.Single(_events.Of<HybridSessionPeerStartedVoiceShareEvent>());
        Assert.Equal(GuestId, started.ListenerUserId);
    }

    [Fact]
    public async Task StartVoiceShare_CreatesTheInboundsOfAllListenersInParallel()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId, OtherGuestId, 4);
        _gateway.InboundGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var start = manager.StartVoiceShareAsync(HostId, VoiceOffer);
        await WaitUntil(() => _gateway.InboundsInFlight == 3);
        _gateway.InboundGate.SetResult();
        var (result, _) = await start;

        Assert.Equal(null, result);
        Assert.Equal(3, _gateway.MaxInboundsInFlight);
        Assert.Equal(3, _events.Of<HybridSessionPeerStartedVoiceShareEvent>().Count);
    }

    [Fact]
    public async Task StartVoiceShare_OneFailedListener_DoesNotFailTheOthers()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId, OtherGuestId);
        _gateway.FailInboundFor.Add(GuestId);

        var (result, _) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        Assert.Equal(null, result);
        var started = Assert.Single(_events.Of<HybridSessionPeerStartedVoiceShareEvent>());
        Assert.Equal(OtherGuestId, started.ListenerUserId);
    }

    [Fact]
    public async Task StopVoiceShare_RemovesTheOutboundAndAnnouncesIt()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, outbound) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        var result = await manager.StopVoiceShareAsync(HostId, HostId);

        Assert.Equal(null, result);
        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{outbound!.Id}"));
        var stopped = Assert.Single(_events.Of<HybridSessionPeerStoppedVoiceShareEvent>());
        Assert.Null(stopped.InitiatorUserId);
    }

    [Fact]
    public async Task StartScreenShare_IsAnnouncedButConsumedByNobody()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        var (result, outbound, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);

        Assert.Equal(null, result);
        Assert.Equal((MediaSourceType.Screen, MediaType.Video), (outbound!.SourceType, outbound.MediaType));
        var started = Assert.Single(_events.Of<HybridSessionPeerStartedScreenShareEvent>());
        Assert.Equal((HostId, null, null), (started.UserId, started.ListenerUserId, started.Inbound));
        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsScreenShareActive);
        Assert.False(manager.GetAllPeerSnapshots()[GuestId].IsScreenShareActive);
        Assert.Empty(_events.Of<HybridSessionPeerStartedVoiceShareEvent>());
        Assert.Equal(0, _gateway.CallCount($"AddInbound:{GuestId}"));
    }

    [Fact]
    public async Task WatchScreenShare_CreatesOneInboundForTheWatcherOnly()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId, OtherGuestId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);

        var (result, inbound, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        var (againResult, again, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Equal(null, result);
        Assert.NotNull(inbound);
        Assert.Equal(null, againResult);
        Assert.Equal(inbound, again);
        Assert.Equal(1, _gateway.CallCount($"AddInbound:{GuestId}"));
        Assert.Equal(0, _gateway.CallCount($"AddInbound:{OtherGuestId}"));
        Assert.Equal(0, _gateway.CallCount($"ResumeInbound:{inbound!.Id}"));
    }

    [Fact]
    public async Task WatchScreenShare_ThatIsNotShared_IsRefused()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        var (neverShared, _, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);
        await manager.StopScreenShareAsync(HostId, HostId);
        var (stopped, _, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Equal(ErrorCode.MediaNotActive, neverShared);
        Assert.Equal(ErrorCode.MediaNotActive, stopped);
        Assert.Equal(0, _gateway.CallCount($"AddInbound:{GuestId}"));
    }

    [Fact]
    public async Task UnwatchScreenShare_PausesTheInbound_AndWatchingAgainResumesIt()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);
        var (_, inbound, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        await manager.ResumeInboundsAsync(GuestId, [inbound!.Id]);

        var (unwatchResult, _, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, false);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, false);
        var (rewatchResult, resumed, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Equal(null, unwatchResult);
        Assert.Equal(null, rewatchResult);
        Assert.Equal(inbound, resumed);
        Assert.Equal(1, _gateway.CallCount($"PauseInbound:{inbound.Id}"));
        Assert.Equal(2, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));
        Assert.Equal(1, _gateway.CallCount($"AddInbound:{GuestId}"));
        Assert.Equal(0, _gateway.CallCount($"RemoveInbound:{inbound.Id}"));
    }

    [Fact]
    public async Task ResumeInbounds_StartsAVoiceInbound_Once()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        var inbound = Assert.Single(_events.Of<HybridSessionPeerStartedVoiceShareEvent>()).Inbound;

        Assert.Equal(0, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));

        var result = await manager.ResumeInboundsAsync(GuestId, [inbound.Id]);
        var repeated = await manager.ResumeInboundsAsync(GuestId, [inbound.Id]);

        Assert.Equal(null, result);
        Assert.Equal(null, repeated);
        Assert.Equal(1, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));
    }

    [Fact]
    public async Task ResumeInbounds_IgnoresInboundsOfOtherListeners_AndUnknownOnes()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId, OtherGuestId);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        var inbound = _events.Of<HybridSessionPeerStartedVoiceShareEvent>()
            .Single(started => started.ListenerUserId == GuestId).Inbound;

        var result = await manager.ResumeInboundsAsync(OtherGuestId, [inbound.Id, "unknown"]);
        var notPeer = await manager.ResumeInboundsAsync(99, [inbound.Id]);

        Assert.Equal(null, result);
        Assert.Equal(ErrorCode.PeerNotFound, notPeer);
        Assert.Equal(0, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));
    }

    [Fact]
    public async Task ResumeInbounds_OfAScreenThatIsNoLongerWatched_KeepsItPaused_UntilWatchedAgain()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);
        var (_, inbound, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, false);

        await manager.ResumeInboundsAsync(GuestId, [inbound!.Id]);

        Assert.Equal(0, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));

        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Equal(1, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));
    }

    [Fact]
    public async Task WatchScreenShare_Again_BeforeTheInboundIsReady_ResumesItOnlyOnceReady()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);
        var (_, inbound, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, false);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Equal(0, _gateway.CallCount($"ResumeInbound:{inbound!.Id}"));

        await manager.ResumeInboundsAsync(GuestId, [inbound.Id]);

        Assert.Equal(1, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));
    }

    [Fact]
    public async Task StartScreenShare_Twice_ReturnsTheSameOutbound()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        var (_, first, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);
        var (_, second, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);

        Assert.Equal(first, second);
        Assert.Equal(1, _gateway.CallCount($"AddOutbound:{HostId}"));
    }

    [Fact]
    public async Task StartScreenShare_AgainWithSound_AddsItAndHandsItToThoseWhoWatch()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId, OtherGuestId);
        var (_, screen, silent) = await manager.StartScreenShareAsync(HostId, ScreenOffer);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        Assert.Null(silent);

        var (result, again, audio) = await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);

        Assert.Null(result);
        Assert.Equal(screen, again);
        Assert.NotNull(audio);
        Assert.Equal(ScreenAudioOffer.SSRC, audio!.SSRC);
        Assert.Equal(2, _gateway.CallCount($"AddOutbound:{HostId}"));
        // The watcher gets the sound, the peer that does not watch does not
        Assert.Equal(2, _gateway.CallCount($"AddInbound:{GuestId}"));
        Assert.Equal(0, _gateway.CallCount($"AddInbound:{OtherGuestId}"));
        var handed = Assert.Single(_events.Of<HybridSessionPeerStartedScreenShareEvent>(), evt => evt.ListenerUserId != null);
        Assert.Equal(GuestId, handed.ListenerUserId);
        Assert.NotNull(handed.Inbound);
        Assert.True(handed.HasAudio);

        // A later watcher gets both, and asking once more changes nothing
        var (_, _, heard) = await manager.SetVideoWatchAsync(OtherGuestId, HostId, MediaSourceType.Screen, true);
        Assert.NotNull(heard);
        var (_, _, same) = await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);
        Assert.Equal(audio, same);
        Assert.Equal(2, _gateway.CallCount($"AddOutbound:{HostId}"));
    }

    [Fact]
    public async Task StartScreenShare_AgainWithSound_ThatTheSfuRefuses_KeepsThePicture()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, screen, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);

        var (result, again, audio) = await manager.StartScreenShareAsync(HostId, ScreenOffer,
            ScreenAudioOffer with { Codecs = [] });

        Assert.NotNull(result);
        Assert.Null(again);
        Assert.Null(audio);
        var (_, stillRunning, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);
        Assert.Equal(screen, stillRunning);
    }

    [Fact]
    public async Task ConnectPeer_ConsumesTheVoiceThatIsAlreadyShared_ButNotTheScreen()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);

        await JoinAndConnect(manager, GuestId);

        Assert.Equal(GuestId, Assert.Single(_events.Of<HybridSessionPeerStartedVoiceShareEvent>()).ListenerUserId);
        Assert.DoesNotContain(_events.Of<HybridSessionPeerStartedScreenShareEvent>(),
            started => started.ListenerUserId != null);
        Assert.Equal(1, _gateway.CallCount($"AddInbound:{GuestId}"));
        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsScreenShareActive);
    }

    [Fact]
    public async Task StopScreenShare_RemovesTheOutboundAndKeepsTheVoice()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, voice) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        var (_, screen, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);

        var result = await manager.StopScreenShareAsync(HostId, HostId);

        Assert.Equal(null, result);
        Assert.Equal(1, _gateway.CallCount($"PauseOutbound:{screen!.Id}"));
        Assert.Equal(0, _gateway.CallCount($"RemoveOutbound:{screen.Id}"));
        Assert.Equal(0, _gateway.CallCount($"RemoveOutbound:{voice!.Id}"));
        Assert.Null(Assert.Single(_events.Of<HybridSessionPeerStoppedScreenShareEvent>()).InitiatorUserId);
        Assert.False(manager.GetAllPeerSnapshots()[HostId].IsScreenShareActive);
        Assert.Empty(_events.Of<HybridSessionPeerStoppedVoiceShareEvent>());
    }

    [Fact]
    public async Task WatchScreenShare_TellsTheSessionWhoWatches_OnceEachWay()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);

        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        var started = Assert.Single(_events.Of<HybridSessionPeerStartedWatchingScreenShareEvent>());
        Assert.Equal((GuestId, HostId), (started.UserId, started.SharerUserId));
        Assert.Equal([HostId], manager.GetAllPeerSnapshots()[GuestId].WatchedScreenShares!);

        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, false);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, false);

        var stopped = Assert.Single(_events.Of<HybridSessionPeerStoppedWatchingScreenShareEvent>());
        Assert.Equal((GuestId, HostId), (stopped.UserId, stopped.SharerUserId));
        Assert.Empty(manager.GetAllPeerSnapshots()[GuestId].WatchedScreenShares!);
    }

    [Fact]
    public async Task StopScreenShare_TellsTheSessionItsWatchersStoppedWatching()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId, OtherGuestId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        await manager.StopScreenShareAsync(HostId, HostId);

        var stopped = Assert.Single(_events.Of<HybridSessionPeerStoppedWatchingScreenShareEvent>());
        Assert.Equal((GuestId, HostId), (stopped.UserId, stopped.SharerUserId));
        Assert.Empty(manager.GetAllPeerSnapshots()[GuestId].WatchedScreenShares!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopScreenShare_TellsWhetherTheShareStartsAgain(bool isRestarting)
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);

        await manager.StopScreenShareAsync(HostId, HostId, isRestarting);

        Assert.Equal(isRestarting, Assert.Single(_events.Of<HybridSessionPeerStoppedScreenShareEvent>()).IsRestarting);
    }

    [Fact]
    public async Task WatcherLeaving_IsNotToldAsStoppedWatching()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        await manager.RemovePeerAsync(GuestId);

        Assert.Empty(_events.Of<HybridSessionPeerStoppedWatchingScreenShareEvent>());
    }

    [Fact]
    public async Task StopScreenShare_ThenStartInAnotherStream_ReplacesThePausedOutbound()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, first, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);
        await manager.StopScreenShareAsync(HostId, HostId);

        var (result, second, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer with { SSRC = 99 });

        Assert.Null(result);
        Assert.NotEqual(first!.Id, second!.Id);
        Assert.Equal(99u, second.SSRC);
        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{first.Id}"));
        Assert.Equal(0, _gateway.CallCount($"ResumeOutbound:{first.Id}"));
    }

    [Fact]
    public async Task StopScreenShare_ThenStartInAnotherProfile_ReplacesThePausedOutbound()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, first, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer with { H264Profile = H264Profile.High });
        await manager.StopScreenShareAsync(HostId, HostId);

        var (result, second, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);

        Assert.Null(result);
        Assert.NotEqual(first!.Id, second!.Id);
        Assert.Equal(H264Profile.ConstrainedBaseline, second.Profile);
        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{first.Id}"));
        Assert.Equal(0, _gateway.CallCount($"ResumeOutbound:{first.Id}"));
    }

    [Fact]
    public async Task StartVoice_OfferedAgain_KeepsTheSameStream_AndReplacesAnotherOne()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, first) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        var (_, same) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        var (result, other) = await manager.StartVoiceShareAsync(HostId, VoiceOffer with { SSRC = 77 });

        Assert.Equal(first!.Id, same!.Id);
        Assert.Null(result);
        Assert.Equal(77u, other!.SSRC);
        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{first.Id}"));
        Assert.Equal(VoiceOffer with { SSRC = 77 }, _gateway.Offers.Last());
    }

    [Fact]
    public async Task StopScreenShare_ThenStart_ResumesTheSameOutbound_ButNotItsWatchers()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, first, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);
        var (_, inbound, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        await manager.ResumeInboundsAsync(GuestId, [inbound!.Id]);
        await manager.StopScreenShareAsync(HostId, HostId);

        var (result, second, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);

        Assert.Equal(null, result);
        Assert.Equal(first!.Id, second!.Id);
        Assert.Equal(1, _gateway.CallCount($"AddOutbound:{HostId}"));
        Assert.Equal(1, _gateway.CallCount($"ResumeOutbound:{first.Id}"));
        Assert.Equal(1, _gateway.CallCount($"PauseInbound:{inbound.Id}"));
        Assert.Equal(1, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));
        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsScreenShareActive);

        var (_, resumed, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Equal(inbound, resumed);
        Assert.Equal(2, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));
        Assert.Equal(1, _gateway.CallCount($"AddInbound:{GuestId}"));
    }

    [Fact]
    public async Task RestartScreenShare_AfterMediaSettingsChange_ReplacesTracksInsideTheSameTransport()
    {
        var model = HybridSessionModel.Create("coordinator", "room", 10, WebRTCEngine.Mediasoup);
        var manager = await CreateManager(model: model);
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, firstVideo, firstAudio) = await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);
        var (_, firstInbound, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        await manager.StopScreenShareAsync(HostId, HostId);

        var picture = new OutboundStreamSettings
        {
            VideoCodec = WebRTCVideoCodecs.AV1, IsRtxEnabled = false, KeyFrameRequestDelayMs = 500
        };
        var sound = new OutboundStreamSettings { IsFecEnabled = false };
        var (result, video, audio) = await manager.StartScreenShareAsync(HostId,
            ScreenOffer with { Settings = picture }, ScreenAudioOffer with { Settings = sound });
        var (watchResult, inbound, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Null(result);
        Assert.Null(watchResult);
        Assert.NotEqual(firstVideo!.Id, video!.Id);
        Assert.NotEqual(firstAudio!.Id, audio!.Id);
        Assert.NotEqual(firstInbound!.Id, inbound!.Id);
        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{firstVideo.Id}"));
        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{firstAudio.Id}"));
        Assert.Equal(0, _gateway.CallCount($"ResumeOutbound:{firstVideo.Id}"));
        Assert.Equal(2, _gateway.CallCount("CreatePeerTransport"));
        Assert.Equal(0, _gateway.CallCount("ClosePeerTransport"));
        Assert.Equal(HybridSessionPeerState.Connected, StateOf(manager, HostId));
        Assert.Equal(TrackMediaSettings.ForOutbound(MediaSourceType.Screen, MediaType.Video, picture.ToModel()),
            _gateway.OutboundSettings.ToArray()[2]);
        Assert.Equal(TrackMediaSettings.ForOutbound(MediaSourceType.Screen, MediaType.Audio, sound.ToModel()),
            _gateway.OutboundSettings.Last());
    }

    [Fact]
    public async Task ReceiveSettings_AreThoseOfEachListener_AndReplacedByTheNextJoin()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, OtherGuestId);
        Assert.Null((await manager.AddPeerAsync(GuestId, "epoch",
            options: new PeerJoinOptions(ReceiveSettings: new ReceiveSettings(IsVideoNackEnabled: false, IsAudioNackEnabled: true)))).result);
        Assert.Null(await manager.ConnectPeerAsync(GuestId, FakeSfuGateway.Dtls()));
        await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);

        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        Assert.Equal([new InboundMediaSettings(false), new InboundMediaSettings(true)], _gateway.InboundSettings);

        await manager.SetVideoWatchAsync(OtherGuestId, HostId, MediaSourceType.Screen, true);
        Assert.Equal([new InboundMediaSettings(true), new InboundMediaSettings(false)], _gateway.InboundSettings.Skip(2));

        // An older client on another device asks for nothing
        Assert.Null((await manager.AddPeerAsync(GuestId, "next")).result);
        Assert.Null(await manager.ConnectPeerAsync(GuestId, FakeSfuGateway.Dtls()));
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        Assert.Equal([new InboundMediaSettings(true), new InboundMediaSettings(false)], _gateway.InboundSettings.Skip(4));
    }

    [Fact]
    public async Task StartScreenShare_WithAudio_PublishesThePictureAndTheSound()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        var (result, outbound, audioOutbound) = await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);

        Assert.Equal(null, result);
        Assert.Equal((MediaSourceType.Screen, MediaType.Video), (outbound!.SourceType, outbound.MediaType));
        Assert.Equal((MediaSourceType.Screen, MediaType.Audio), (audioOutbound!.SourceType, audioOutbound.MediaType));
        Assert.True(Assert.Single(_events.Of<HybridSessionPeerStartedScreenShareEvent>()).HasAudio);
        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsScreenAudioActive);
        Assert.Equal(0, _gateway.CallCount($"AddInbound:{GuestId}"));
    }

    [Fact]
    public async Task StartScreenShare_WithoutAudio_PublishesNoSound()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        var (_, _, audioOutbound) = await manager.StartScreenShareAsync(HostId, ScreenOffer);
        var (_, _, audioInbound) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Null(audioOutbound);
        Assert.Null(audioInbound);
        Assert.False(Assert.Single(_events.Of<HybridSessionPeerStartedScreenShareEvent>()).HasAudio);
        Assert.False(manager.GetAllPeerSnapshots()[HostId].IsScreenAudioActive);
        Assert.Equal(1, _gateway.CallCount($"AddOutbound:{HostId}"));
    }

    [Fact]
    public async Task WatchScreenShare_WithAudio_ReceivesThePictureAndTheSound()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId, OtherGuestId);
        var (_, outbound, audioOutbound) = await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);

        var (result, inbound, audioInbound) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Equal(null, result);
        Assert.Equal(outbound!.SSRC, inbound!.SSRC);
        Assert.Equal(audioOutbound!.SSRC, audioInbound!.SSRC);
        Assert.Equal(2, _gateway.CallCount($"AddInbound:{GuestId}"));
        Assert.Equal(0, _gateway.CallCount($"AddInbound:{OtherGuestId}"));
    }

    [Fact]
    public async Task UnwatchScreenShare_WithAudio_PausesThePictureAndTheSound()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);
        var (_, inbound, audioInbound) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        await manager.ResumeInboundsAsync(GuestId, [inbound!.Id, audioInbound!.Id]);

        var (result, watched, heard) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, false);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Equal(null, result);
        Assert.Equal((inbound, audioInbound), (watched, heard));
        Assert.Equal(1, _gateway.CallCount($"PauseInbound:{audioInbound.Id}"));
        Assert.Equal(2, _gateway.CallCount($"ResumeInbound:{audioInbound.Id}"));
        Assert.Equal(2, _gateway.CallCount($"AddInbound:{GuestId}"));
    }

    [Fact]
    public async Task ResumeInbounds_OfTheScreenSound_ThatIsNoLongerWatched_KeepsItPaused()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);
        var (_, _, audioInbound) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, false);

        await manager.ResumeInboundsAsync(GuestId, [audioInbound!.Id]);

        Assert.Equal(0, _gateway.CallCount($"ResumeInbound:{audioInbound.Id}"));
    }

    [Fact]
    public async Task StopScreenShare_WithAudio_PausesBothOutbounds_AndTheirWatchers()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, outbound, audioOutbound) = await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);
        var (_, _, audioInbound) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        var result = await manager.StopScreenShareAsync(HostId, HostId);

        Assert.Equal(null, result);
        Assert.Equal(1, _gateway.CallCount($"PauseOutbound:{outbound!.Id}"));
        Assert.Equal(1, _gateway.CallCount($"PauseOutbound:{audioOutbound!.Id}"));
        Assert.Equal(1, _gateway.CallCount($"PauseInbound:{audioInbound!.Id}"));
        Assert.False(manager.GetAllPeerSnapshots()[HostId].IsScreenAudioActive);
    }

    [Fact]
    public async Task StartScreenShare_AgainWithAudio_ResumesTheSound_AndAgainWithout_LeavesItPaused()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, _, first) = await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);
        await manager.StopScreenShareAsync(HostId, HostId);

        var (_, _, resumed) = await manager.StartScreenShareAsync(HostId, ScreenOffer, ScreenAudioOffer);
        await manager.StopScreenShareAsync(HostId, HostId);
        var (_, _, silent) = await manager.StartScreenShareAsync(HostId, ScreenOffer);
        var (_, _, audioInbound) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);

        Assert.Equal(first!.Id, resumed!.Id);
        Assert.Null(silent);
        Assert.Null(audioInbound);
        Assert.Equal(1, _gateway.CallCount($"ResumeOutbound:{first.Id}"));
        Assert.Equal(2, _gateway.CallCount($"PauseOutbound:{first.Id}"));
        Assert.Equal(2, _gateway.CallCount($"AddOutbound:{HostId}"));
        Assert.Equal(1, _gateway.CallCount($"AddInbound:{GuestId}"));
    }

    [Fact]
    public async Task RemovePeer_RemovesTheScreenSound()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, _, audioOutbound) = await manager.StartScreenShareAsync(GuestId, ScreenOffer, ScreenAudioOffer);

        await manager.RemovePeerAsync(GuestId);

        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{audioOutbound!.Id}"));
    }

    [Fact]
    public async Task RemovePeer_RemovesAStoppedScreenShare()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);
        var (_, screen, _) = await manager.StartScreenShareAsync(GuestId, ScreenOffer);
        await manager.StopScreenShareAsync(GuestId, GuestId);

        await manager.RemovePeerAsync(GuestId);

        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{screen!.Id}"));
    }

    [Fact]
    public async Task RemovePeer_ReleasesTheInboundsItConsumed()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId, OtherGuestId);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        await manager.StartVoiceShareAsync(OtherGuestId, VoiceOffer);

        await manager.RemovePeerAsync(GuestId);

        Assert.Equal(2, _gateway.Calls.Count(call => call.StartsWith($"RemoveInbound:in-{GuestId}-")));
    }

    [Fact]
    public async Task SetMicrophoneMuted_WithoutVoice_ReturnsVoiceNotStarted()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);

        Assert.Equal(ErrorCode.MediaNotActive, await manager.SetMicrophoneMutedAsync(HostId, HostId, true));
    }

    [Fact]
    public async Task SetMicrophoneMuted_PausesTheOutboundOnce()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        var (_, outbound) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        Assert.Equal(null, await manager.SetMicrophoneMutedAsync(GuestId, HostId, true));
        Assert.Equal(null, await manager.SetMicrophoneMutedAsync(GuestId, HostId, true));

        Assert.Equal(1, _gateway.CallCount($"PauseOutbound:{outbound!.Id}"));
        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsMicrophoneMuted);
        var muted = Assert.Single(_events.Of<HybridSessionPeerMuteMicrophoneEvent>());
        Assert.Equal(GuestId, muted.InitiatorUserId);
    }

    [Fact]
    public async Task SetSoundMuted_IsKeptAndAnnouncedOnce()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);

        Assert.Equal(null, await manager.SetSoundMutedAsync(HostId, HostId, true));
        Assert.Equal(null, await manager.SetSoundMutedAsync(HostId, HostId, true));

        Assert.True(manager.GetAllPeerSnapshots()[HostId].IsSoundMuted);
        Assert.Single(_events.Of<HybridSessionPeerMuteSoundEvent>());

        Assert.Equal(null, await manager.SetSoundMutedAsync(HostId, HostId, false));

        Assert.False(manager.GetAllPeerSnapshots()[HostId].IsSoundMuted);
        Assert.Single(_events.Of<HybridSessionPeerUnmuteSoundEvent>());
    }

    [Fact]
    public async Task SetAfk_KeepsTheReasonAndAnnouncesEachChange()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);

        Assert.Equal(null, await manager.SetAfkAsync(HostId, true, "  lunch "));
        Assert.Equal(null, await manager.SetAfkAsync(HostId, true, "lunch"));

        var peer = manager.GetAllPeerSnapshots()[HostId];
        Assert.True(peer.IsAfk);
        Assert.Equal("lunch", peer.AfkReason);
        Assert.Equal("lunch", Assert.Single(_events.Of<HybridSessionPeerAfkEvent>()).Reason);

        Assert.Equal(null, await manager.SetAfkAsync(HostId, false, "ignored"));

        peer = manager.GetAllPeerSnapshots()[HostId];
        Assert.False(peer.IsAfk);
        Assert.Null(peer.AfkReason);
        Assert.Single(_events.Of<HybridSessionPeerNotAfkEvent>());
    }

    [Fact]
    public async Task SetAfk_OfAPeerNotInTheSession_IsRefused()
    {
        var manager = await CreateManager();

        Assert.Equal(ErrorCode.PeerNotFound, await manager.SetAfkAsync(HostId, true, null));
    }

    [Fact]
    public async Task Poke_GoesToThePokedPeerWithTheMessage()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await JoinAndConnect(manager, GuestId);

        Assert.Equal(null, await manager.PokeAsync(GuestId, HostId, " wake up "));

        var poked = Assert.Single(_events.Of<HybridSessionPeerPokedEvent>());
        Assert.Equal(HostId, poked.UserId);
        Assert.Equal(GuestId, poked.InitiatorUserId);
        Assert.Equal("wake up", poked.Message);
    }

    [Fact]
    public async Task Poke_OfOneselfOrOfAnAbsentPeer_IsRefused()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);

        Assert.Equal(ErrorCode.CannotTargetSelf, await manager.PokeAsync(HostId, HostId, null));
        Assert.Equal(ErrorCode.PeerNotFound, await manager.PokeAsync(HostId, GuestId, null));
        Assert.Equal(ErrorCode.PeerNotFound, await manager.PokeAsync(GuestId, HostId, null));
        Assert.Empty(_events.Of<HybridSessionPeerPokedEvent>());
    }

    // Timeouts

    [Fact]
    public async Task SfuTimeout_IsReportedAsTimedOut_AndDoesNotBlockTheSession()
    {
        var manager = await CreateManager();
        _gateway.TimesOut = true;

        var (result, _) = await manager.AddPeerAsync(HostId, "epoch");
        Assert.Equal(ErrorCode.TimedOut, result);
        Assert.False(manager.HasPeer(HostId));

        _gateway.TimesOut = false;
        var joinAgain = manager.AddPeerAsync(HostId, "epoch");

        Assert.Same(joinAgain, await Task.WhenAny(joinAgain, Task.Delay(TimeSpan.FromSeconds(5))));
        Assert.Equal(null, (await joinAgain).result);
    }

    [Fact]
    public async Task SfuTimeout_WhileStartingVoice_IsReportedAsTimedOut()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        _gateway.TimesOut = true;

        var (result, outbound) = await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        Assert.Equal(ErrorCode.TimedOut, result);
        Assert.Null(outbound);
    }

    private static async Task JoinBotAndConnect(HybridSessionPeerManager manager, int userId)
    {
        Assert.Null((await manager.AddPeerAsync(userId, "epoch", options: new PeerJoinOptions(IsBot: true))).result);
        Assert.Null(await manager.ConnectPeerAsync(userId, FakeSfuGateway.Dtls()));
    }

    private bool IsListening(HybridSessionPeerManager manager, int userId) =>
        manager.GetAllPeerSnapshots()[userId].IsListening;

    private List<bool> ListeningChanges(int userId) =>
        _events.Of<HybridSessionPeerListeningChangedEvent>().Where(e => e.UserId == userId)
            .Select(e => e.IsListening).ToList();

    [Fact]
    public async Task Bot_ReceivesNoVoicesOrCameras_UntilItAsks()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        await JoinBotAndConnect(manager, GuestId);
        await manager.StartVideoShareAsync(HostId, CameraOffer);

        Assert.Equal(0, _gateway.CallCount($"AddInbound:{GuestId}"));
        Assert.False(IsListening(manager, GuestId));
        Assert.Empty(ListeningChanges(GuestId));
    }

    [Fact]
    public async Task Bot_AskingForVoices_GetsTheRunningAndLaterOnes_AndIsListening()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        await JoinBotAndConnect(manager, GuestId);

        Assert.Null(await manager.SetMediaSubscriptionAsync(GuestId, voices: true, cameras: false));
        Assert.Equal(GuestId, Assert.Single(_events.Of<HybridSessionPeerStartedVoiceShareEvent>()).ListenerUserId);
        Assert.True(IsListening(manager, GuestId));
        Assert.Equal([true], ListeningChanges(GuestId));

        await JoinAndConnect(manager, OtherGuestId);
        await manager.StartVoiceShareAsync(OtherGuestId, VoiceOffer);
        await manager.StartVideoShareAsync(OtherGuestId, CameraOffer);
        Assert.Equal(2, _gateway.CallCount($"AddInbound:{GuestId}"));
        Assert.Empty(_events.Of<HybridSessionPeerStartedVideoShareEvent>().Where(e => e.ListenerUserId == GuestId));
    }

    [Fact]
    public async Task Bot_GivingUpVoices_DropsItsInbounds_AndStopsListening()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        await JoinBotAndConnect(manager, GuestId);
        await manager.SetMediaSubscriptionAsync(GuestId, voices: true, cameras: false);
        var inbound = Assert.Single(_events.Of<HybridSessionPeerStartedVoiceShareEvent>()).Inbound;

        Assert.Null(await manager.SetMediaSubscriptionAsync(GuestId, voices: false, cameras: false));

        Assert.Equal(1, _gateway.CallCount($"RemoveInbound:{inbound.Id}"));
        Assert.False(IsListening(manager, GuestId));
        Assert.Equal([true, false], ListeningChanges(GuestId));
        await JoinAndConnect(manager, OtherGuestId);
        await manager.StartVoiceShareAsync(OtherGuestId, VoiceOffer);
        Assert.Equal(1, _gateway.CallCount($"AddInbound:{GuestId}"));
    }

    [Fact]
    public async Task Bot_WatchingAScreen_IsListening_OnlyWhileItWatches()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await JoinBotAndConnect(manager, GuestId);
        await manager.StartScreenShareAsync(HostId, ScreenOffer);

        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        Assert.True(IsListening(manager, GuestId));
        // The paused inbound of a screen no longer watched does not count
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, false);
        Assert.False(IsListening(manager, GuestId));
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Screen, true);
        await manager.StopScreenShareAsync(HostId, HostId);
        Assert.False(IsListening(manager, GuestId));
        Assert.Equal([true, false, true, false], ListeningChanges(GuestId));
    }

    [Fact]
    public async Task Bot_Rejoining_StartsAgainWithoutVoices()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        await JoinBotAndConnect(manager, GuestId);
        await manager.SetMediaSubscriptionAsync(GuestId, voices: true, cameras: true);

        await JoinBotAndConnect(manager, GuestId);

        Assert.False(manager.GetAllPeerSnapshots()[GuestId].IsListening);
        Assert.Equal(1, _gateway.CallCount($"AddInbound:{GuestId}"));
        Assert.Equal([true, false], ListeningChanges(GuestId));
    }

    [Fact]
    public async Task Person_ReceivesVoicesFromJoining_AndIsListening()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, GuestId);

        await manager.StartVoiceShareAsync(HostId, VoiceOffer);

        Assert.True(IsListening(manager, GuestId));
        Assert.False(IsListening(manager, HostId));
        Assert.True(manager.GetAllPeerSnapshots()[GuestId].ToDto().IsListening);
    }

    private static async Task JoinOnDemandAndConnect(HybridSessionPeerManager manager, int userId)
    {
        Assert.Null((await manager.AddPeerAsync(userId, "epoch", options: new PeerJoinOptions(IsCameraOnDemand: true))).result);
        Assert.Null(await manager.ConnectPeerAsync(userId, FakeSfuGateway.Dtls()));
    }

    [Fact]
    public async Task DecodedCodecs_AreToldToTheOthers_AndReplacedByTheNextJoin()
    {
        var manager = await CreateManager();

        await manager.AddPeerAsync(GuestId, "epoch",
            options: new PeerJoinOptions(DecodedCodecs:
                [WebRTCVideoCodecs.H264, WebRTCVideoCodecs.H264, (WebRTCVideoCodecs)99, WebRTCVideoCodecs.Undefined]));
        Assert.Equal([WebRTCVideoCodecs.H264], manager.GetAllPeerSnapshots()[GuestId].ToDto().DecodedCodecs!);

        // An older client on another device does not tell
        await manager.AddPeerAsync(GuestId, "epoch");
        Assert.Null(manager.GetAllPeerSnapshots()[GuestId].ToDto().DecodedCodecs);
    }

    [Fact]
    public async Task CameraOnDemand_GetsVoices_ButACameraOnlyOnceAsked()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId, OtherGuestId);
        await manager.StartVoiceShareAsync(HostId, VoiceOffer);
        await JoinOnDemandAndConnect(manager, GuestId);
        await manager.StartVideoShareAsync(HostId, CameraOffer);

        // The voice only; the client that does not ask gets the camera as before
        Assert.Equal(1, _gateway.CallCount($"AddInbound:{GuestId}"));
        Assert.Equal(OtherGuestId, Assert.Single(_events.Of<HybridSessionPeerStartedVideoShareEvent>()).ListenerUserId);

        var (result, inbound, audio) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Camera, true);

        Assert.Null(result);
        Assert.Equal((MediaSourceType.Camera, HostId), (inbound!.SourceType, inbound.UserId));
        Assert.Null(audio);
        Assert.Equal(2, _gateway.CallCount($"AddInbound:{GuestId}"));
        // Only the screen has an audience
        Assert.Empty(_events.Of<HybridSessionPeerStartedWatchingScreenShareEvent>());
    }

    [Fact]
    public async Task CameraOnDemand_NoLongerWatched_IsPaused_AndComesBackInTheSameInbound()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await JoinOnDemandAndConnect(manager, GuestId);
        await manager.StartVideoShareAsync(HostId, CameraOffer);
        var (_, inbound, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Camera, true);
        await manager.ResumeInboundsAsync(GuestId, [inbound!.Id]);

        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Camera, false);
        Assert.Equal(1, _gateway.CallCount($"PauseInbound:{inbound.Id}"));
        Assert.False(IsListening(manager, GuestId));

        var (_, again, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Camera, true);
        Assert.Equal(inbound, again);
        Assert.Equal(2, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));
        Assert.True(IsListening(manager, GuestId));
    }

    [Fact]
    public async Task CameraOnDemand_HiddenBeforeItIsReady_StaysPaused()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await JoinOnDemandAndConnect(manager, GuestId);
        await manager.StartVideoShareAsync(HostId, CameraOffer);
        var (_, inbound, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Camera, true);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Camera, false);

        await manager.ResumeInboundsAsync(GuestId, [inbound!.Id]);

        Assert.Equal(0, _gateway.CallCount($"ResumeInbound:{inbound.Id}"));
    }

    [Fact]
    public async Task WatchCamera_ThatIsOff_IsRefused()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await JoinOnDemandAndConnect(manager, GuestId);
        // A screen is not the camera
        await manager.StartScreenShareAsync(HostId, ScreenOffer);

        Assert.Equal(ErrorCode.MediaNotActive,
            (await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Camera, true)).result);
        Assert.Equal(ErrorCode.UnsupportedMedia,
            (await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Microphone, true)).result);
    }

    [Fact]
    public async Task CameraOnDemand_SubscribingToAll_SendsAPausedCameraAnew()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        await JoinOnDemandAndConnect(manager, GuestId);
        await manager.StartVideoShareAsync(HostId, CameraOffer);
        var (_, paused, _) = await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Camera, true);
        await manager.SetVideoWatchAsync(GuestId, HostId, MediaSourceType.Camera, false);

        await manager.SetMediaSubscriptionAsync(GuestId, voices: true, cameras: true);

        Assert.Equal(1, _gateway.CallCount($"RemoveInbound:{paused!.Id}"));
        Assert.Equal(GuestId, Assert.Single(_events.Of<HybridSessionPeerStartedVideoShareEvent>()).ListenerUserId);
    }

    [Fact]
    public async Task AStreamIsSentByItsOwnSettings_AndAnnouncedWithThem()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);

        await manager.StartScreenShareAsync(HostId, ScreenOffer with
        {
            RtxSSRC = 77,
            Settings = new OutboundStreamSettings { VideoCodec = WebRTCVideoCodecs.AV1, IsRtxEnabled = true }
        });

        Assert.Equal(WebRTCVideoCodecs.AV1, _gateway.OutboundSettings.Last().VideoCodec);
        var expected = new VideoStreamInfo { Codec = WebRTCVideoCodecs.AV1, IsRtxEnabled = true };
        Assert.Equal(expected, Assert.Single(_events.Of<HybridSessionPeerStartedScreenShareEvent>()).Stream?.ToDto());
        Assert.Equal(expected, manager.GetAllPeerSnapshots()[HostId].ToDto().ScreenShareStream);

        await manager.StopScreenShareAsync(HostId, HostId);
        Assert.Null(manager.GetAllPeerSnapshots()[HostId].ToDto().ScreenShareStream);
    }

    [Fact]
    public async Task AScreenSharedAgainInAnotherCodec_GetsANewProducer()
    {
        var manager = await CreateManager();
        await JoinAndConnect(manager, HostId);
        var (_, first, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer);
        await manager.StopScreenShareAsync(HostId, HostId);

        var (_, second, _) = await manager.StartScreenShareAsync(HostId, ScreenOffer with
        {
            Settings = new OutboundStreamSettings { VideoCodec = WebRTCVideoCodecs.AV1 }
        });

        Assert.NotEqual(first!.Id, second!.Id);
        Assert.Equal(1, _gateway.CallCount($"RemoveOutbound:{first.Id}"));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException("The condition was not met in time.");
            await Task.Delay(10);
        }
    }
}
