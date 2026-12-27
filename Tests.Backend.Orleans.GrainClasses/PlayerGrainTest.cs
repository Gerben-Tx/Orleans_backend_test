using System.Numerics;
using Backend.Orleans.GrainClasses;
using Backend.Orleans.SharedContracts;
using Backend.Orleans.SharedContracts.Serialization;
using Backend.SignalR.SharedContracts;
using JetBrains.Annotations;
using Moq;
using Orleans.TestKit;
using Roy_T.AStar.Graphs;
using Roy_T.AStar.Grids;
using Roy_T.AStar.Paths;
using Roy_T.AStar.Primitives;
using Path = Roy_T.AStar.Paths.Path;

namespace Tests.Backend.Orleans.GrainClasses;

[TestSubject(typeof(PlayerGrain))]
public class PlayerGrainTest : TestKitBase {
    public PlayerGrainTest() { }

    [Fact]
    public async Task CreateNewPathAndNotify_ShouldAnnouncePlayerNewPathCreated() {
        // Arrange
        int destinationX = 12;
        int destinationY = 123;
        string realtimeUpdatesGroupName = "Test Group";
        Node node1 = new(new Position(1, 1));
        Node node2 = new(new Position(2, 1));
        Guid playerGrainGuid = Guid.NewGuid();
        Path path = new(
            PathType.Complete,
            [new Edge(node1, node2, Velocity.FromMetersPerSecond(1))]
        );

        PlayerState state = new() {
            Name = "Some name",
            Position = new SerializableVector2(0, 0)
        };

        Silo.AddPersistentState("player", "tableStore", state);
        Mock<IWorldChunkGrain> currentChunk = Silo.AddProbe<IWorldChunkGrain>(0L);
        Mock<IPathfindingService> pathfindingService = Silo.AddServiceProbe<IPathfindingService>();
        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();

        PlayerGrain grain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        currentChunk.Setup(x => x.GetRealtimeUpdatesGroupName())
            .Returns(Task.FromResult(realtimeUpdatesGroupName))
            .Verifiable(Times.Once);

        pathfindingService.Setup(x => x.FindPath(
                It.Is<Vector2>(vector => vector.X == state.Position.X && vector.Y == state.Position.Y),
                It.Is<Vector2>(vector => vector.X == destinationX && vector.Y == destinationY),
                It.IsAny<CancellationToken>()
            ))
            .Returns(Task.FromResult<Path?>(path))
            .Verifiable(Times.Once);

        realtimeUpdatesMock.Setup(x => x.PlayerNewPathCreated(
                realtimeUpdatesGroupName,
                grain.GetPrimaryKeyString(),
                It.Is<int[][]>(array =>
                    array.Length == 1 &&
                    array[0].Length == 2 &&
                    array[0][0] == node2.Position.X &&
                    array[0][1] == node2.Position.Y
                ),
                It.IsAny<ulong?>()
            ))
            .Verifiable(Times.Once);

        // Act
        await grain.CreateNewPathAndNotify(destinationX, destinationY, null);

        // Assert
        realtimeUpdatesMock.Verify();
    }

    [Fact]
    public async Task DeactivateOnIdle_ShouldComplete() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";

        PlayerState initialState = new PlayerState {
            Name = playerName,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        // Act
        Task result = playerGrain.DeactivateOnIdle();

        // Assert
        Assert.True(result.IsCompleted);
    }

    [Fact]
    public async Task EnterChunk_ShouldMovePlayerToNewChunk() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        string connectionId = "Connection123";
        long currentChunkId = 1L;
        long targetChunkId = 2L;
        string currentChunkGroupName = "Current Chunk Group";
        string targetChunkGroupName = "Target Chunk Group";

        Mock<IWorldChunkGrain> currentChunkMock = Silo.AddProbe<IWorldChunkGrain>(currentChunkId);
        currentChunkMock.Setup(x => x.GetRealtimeUpdatesGroupName())
            .Returns(Task.FromResult(currentChunkGroupName));
        currentChunkMock.Setup(x => x.RemovePlayer(It.IsAny<string>(), playerName))
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Exactly(2)); // Once due to Initialize, once due to EnterChunk
        currentChunkMock.Setup(x => x.GetVisibleChunks(It.IsAny<int>()))
            .Returns(
                Task.FromResult<VisibleWorldChunk[]>(
                    [new VisibleWorldChunk(currentChunkId, new WorldChunkGrainPosition(0, 0))]));

        Mock<IWorldChunkGrain> targetChunkMock = Silo.AddProbe<IWorldChunkGrain>(targetChunkId);
        targetChunkMock.Setup(x => x.GetRealtimeUpdatesGroupName())
            .Returns(Task.FromResult(targetChunkGroupName));
        targetChunkMock.Setup(x => x.AddPlayer(
                It.IsAny<string>(),
                playerName,
                It.IsAny<SerializableVector2>(),
                It.IsAny<Queue<SerializableVector2>>()))
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Once);
        targetChunkMock.Setup(x => x.GetVisibleChunks(It.IsAny<int>()))
            .Returns(
                Task.FromResult<VisibleWorldChunk[]>(
                    [new VisibleWorldChunk(targetChunkId, new WorldChunkGrainPosition(1, 0))]));

        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.RemoveFromGroupAsync(currentChunkGroupName, connectionId))
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Exactly(2)); // Once due to Initialize, once due to EnterChunk
        realtimeUpdatesMock.Setup(x => x.AddToGroupAsync(targetChunkGroupName, connectionId))
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Once);

        PlayerState initialState = new PlayerState {
            Name = playerName,
            ChunkGrain = currentChunkMock.Object,
            Position = new SerializableVector2(10, 20)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);
        await playerGrain.Initialize(connectionId, playerName);

        // Act
        await playerGrain.EnterChunk(targetChunkMock.Object);

        // Assert
        IWorldChunkGrain currentChunk = await playerGrain.GetCurrentChunk();
        Assert.Equal(targetChunkMock.Object, currentChunk);
        currentChunkMock.Verify();
        targetChunkMock.Verify();
        realtimeUpdatesMock.Verify();
    }

    [Fact]
    public async Task EnterChunk_ShouldNotChangeChunkIfAlreadyInTargetChunk() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        long chunkId = 1L;
        string chunkGroupName = "Chunk Group";

        Mock<IWorldChunkGrain> chunkMock = Silo.AddProbe<IWorldChunkGrain>(chunkId);
        chunkMock.Setup(x => x.GetRealtimeUpdatesGroupName())
            .Returns(Task.FromResult(chunkGroupName));
        chunkMock.Verify(
            x => x.AddPlayer(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<SerializableVector2>(),
                It.IsAny<Queue<SerializableVector2>>()),
            Times.Never);
        chunkMock.Setup(x => x.IsPlayerInChunk(It.IsAny<string>()))
            .Returns(Task.FromResult(true))
            .Verifiable(Times.Once);

        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Verify(x => x.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);

        PlayerState initialState = new PlayerState {
            Name = playerName,
            ChunkGrain = chunkMock.Object,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        // No need for initialize() here since we don't care about the connection id

        // Act
        await playerGrain.EnterChunk(chunkMock.Object);

        // Assert
        chunkMock.Verify(x => x.RemovePlayer(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        chunkMock.Verify();
        realtimeUpdatesMock.Verify();
    }

    [Fact]
    public async Task GetChunkVisibilityRadius_ShouldReturnTheVisibleRadius() {
        // Arrange
        PlayerGrain grain = await Silo.CreateGrainAsync<PlayerGrain>(Guid.NewGuid());

        // Act
        int visibleRadius = await grain.GetChunkVisibilityRadius();

        // Assert
        Assert.Equal(1, visibleRadius);
    }

    [Fact]
    public async Task GetCurrentChunk_ShouldReturnChunkFromState() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        long chunkId = 5L;

        Mock<IWorldChunkGrain> chunkMock = Silo.AddProbe<IWorldChunkGrain>(chunkId);

        PlayerState initialState = new PlayerState {
            Name = playerName,
            ChunkGrain = chunkMock.Object,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        // Act
        IWorldChunkGrain currentChunk = await playerGrain.GetCurrentChunk();

        // Assert
        Assert.Equal(chunkMock.Object, currentChunk);
    }

    [Fact]
    public async Task GetCurrentChunk_ShouldReturnDefaultChunkWhenStateIsNull() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";

        Mock<IWorldChunkGrain> defaultChunkMock = Silo.AddProbe<IWorldChunkGrain>(0L);

        PlayerState initialState = new PlayerState {
            Name = playerName,
            ChunkGrain = null,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        // Act
        IWorldChunkGrain currentChunk = await playerGrain.GetCurrentChunk();

        // Assert
        Assert.Equal(defaultChunkMock.Object, currentChunk);
    }

    [Fact]
    public async Task GetName_ShouldReturnPlayerName() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string expectedName = "Test Player";

        PlayerState initialState = new PlayerState {
            Name = expectedName,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        // Act
        string actualName = await playerGrain.GetName();

        // Assert
        Assert.Equal(expectedName, actualName);
    }

    [Fact]
    public async Task GetPosition_ShouldReturnPlayerPosition() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        SerializableVector2 expectedPosition = new SerializableVector2(100, 200);

        PlayerState initialState = new PlayerState {
            Name = playerName,
            Position = expectedPosition
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        // Act
        SerializableVector2 actualPosition = await playerGrain.GetPosition();

        // Assert
        Assert.Equal(expectedPosition.X, actualPosition.X);
        Assert.Equal(expectedPosition.Y, actualPosition.Y);
    }

    [Fact]
    public async Task Initialize_ShouldNotOverwriteExistingPlayerName() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string existingPlayerName = "Existing Player";
        string newPlayerName = "New Player";
        string connectionId = "Connection123";
        long chunkId = 0L;
        string chunkGroupName = "Chunk Group";

        Mock<IWorldChunkGrain> chunkMock = Silo.AddProbe<IWorldChunkGrain>(chunkId);
        chunkMock.Setup(x => x.GetRealtimeUpdatesGroupName())
            .Returns(Task.FromResult(chunkGroupName));
        chunkMock.Setup(x => x.AddPlayer(
                It.IsAny<string>(),
                existingPlayerName,
                It.IsAny<SerializableVector2>(),
                It.IsAny<Queue<SerializableVector2>>()))
            .Returns(Task.CompletedTask);
        chunkMock.Setup(x => x.GetVisibleChunks(It.IsAny<int>()))
            .Returns(Task.FromResult<VisibleWorldChunk[]>([]));

        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.AddToGroupAsync(chunkGroupName, connectionId))
            .Returns(Task.CompletedTask);

        PlayerState initialState = new PlayerState {
            Name = existingPlayerName,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        // Act
        await playerGrain.Initialize(connectionId, newPlayerName);

        // Assert
        string actualName = await playerGrain.GetName();
        Assert.Equal(existingPlayerName, actualName);
    }

    [Fact]
    public async Task Initialize_ShouldSetPlayerNameAndConnectionId() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        string connectionId = "Connection123";
        long chunkId = 0L;
        string chunkGroupName = "Chunk Group";

        Mock<IWorldChunkGrain> chunkMock = Silo.AddProbe<IWorldChunkGrain>(chunkId);
        chunkMock.Setup(x => x.GetRealtimeUpdatesGroupName())
            .Returns(Task.FromResult(chunkGroupName));
        chunkMock.Setup(x => x.AddPlayer(
                It.IsAny<string>(),
                playerName,
                It.IsAny<SerializableVector2>(),
                It.IsAny<Queue<SerializableVector2>>()))
            .Returns(Task.CompletedTask);
        chunkMock.Setup(x => x.GetVisibleChunks(It.IsAny<int>()))
            .Returns(Task.FromResult<VisibleWorldChunk[]>([]));

        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.AddToGroupAsync(chunkGroupName, connectionId))
            .Returns(Task.CompletedTask);

        PlayerState initialState = new PlayerState {
            Name = null!,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        // Act
        await playerGrain.Initialize(connectionId, playerName);

        // Assert
        string actualName = await playerGrain.GetName();
        Assert.Equal(playerName, actualName);
    }

    [Fact]
    public async Task JoinRealtimeUpdatesGroup_ShouldAddConnectionToGroup() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        string connectionId = "Connection123";
        string groupName = "Test Group";
        long chunkId = 0L;

        Mock<IWorldChunkGrain> chunkMock = Silo.AddProbe<IWorldChunkGrain>(chunkId);
        chunkMock.Setup(x => x.GetRealtimeUpdatesGroupName())
            .Returns(Task.FromResult(groupName));
        chunkMock.Setup(x => x.AddPlayer(
                It.IsAny<string>(),
                playerName,
                It.IsAny<SerializableVector2>(),
                It.IsAny<Queue<SerializableVector2>>()))
            .Returns(Task.CompletedTask);
        chunkMock.Setup(x => x.GetVisibleChunks(It.IsAny<int>()))
            .Returns(Task.FromResult<VisibleWorldChunk[]>([]));

        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.AddToGroupAsync(groupName, connectionId))
            .Returns(Task.CompletedTask)
            .Verifiable(Times.AtLeastOnce);

        PlayerState initialState = new PlayerState {
            Name = playerName,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);
        await playerGrain.Initialize(connectionId, playerName);

        // Act
        await playerGrain.JoinRealtimeUpdatesGroup(groupName);

        // Assert
        realtimeUpdatesMock.Verify();
    }

    [Fact]
    public async Task JoinRealtimeUpdatesGroup_ShouldDoNothingWhenConnectionIdIsNull() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        string groupName = "Test Group";

        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();

        PlayerState initialState = new PlayerState {
            Name = playerName,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        // Act
        await playerGrain.JoinRealtimeUpdatesGroup(groupName);

        // Assert
        realtimeUpdatesMock.Verify(
            x => x.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task LeaveChunk_ShouldRemovePlayerFromChunk() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        string connectionId = "Connection123";
        long chunkId = 1L;
        string chunkGroupName = "Chunk Group";

        Mock<IWorldChunkGrain> chunkMock = Silo.AddProbe<IWorldChunkGrain>(chunkId);
        chunkMock.Setup(x => x.GetRealtimeUpdatesGroupName())
            .Returns(Task.FromResult(chunkGroupName));
        chunkMock.Setup(x => x.RemovePlayer(It.IsAny<string>(), playerName))
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Exactly(2)); // Once due to Initialize, once due to LeaveChunk
        chunkMock.Setup(x => x.GetVisibleChunks(It.IsAny<int>()))
            .Returns(
                Task.FromResult<VisibleWorldChunk[]>(
                    [new VisibleWorldChunk(chunkId, new WorldChunkGrainPosition(0, 0))]));

        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.RemoveFromGroupAsync(chunkGroupName, connectionId))
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Exactly(2)); // Once due to Initialize, once due to LeaveChunk

        PlayerState initialState = new PlayerState {
            Name = playerName,
            ChunkGrain = chunkMock.Object,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);
        await playerGrain.Initialize(connectionId, playerName);

        // Act
        await playerGrain.LeaveChunk(chunkMock.Object);

        // Assert
        chunkMock.Verify();
        realtimeUpdatesMock.Verify();
    }

    [Fact]
    public async Task LeaveRealtimeUpdatesGroup_ShouldDoNothingWhenConnectionIdIsNull() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        string groupName = "Test Group";

        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();

        PlayerState initialState = new PlayerState {
            Name = playerName,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        // Act
        await playerGrain.LeaveRealtimeUpdatesGroup(groupName);

        // Assert
        realtimeUpdatesMock.Verify(
            x => x.RemoveFromGroupAsync(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task LeaveRealtimeUpdatesGroup_ShouldRemoveConnectionFromGroup() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        string connectionId = "Connection123";
        string groupName = "Test Group";
        long chunkId = 0L;

        Mock<IWorldChunkGrain> chunkMock = Silo.AddProbe<IWorldChunkGrain>(chunkId);
        chunkMock.Setup(x => x.GetRealtimeUpdatesGroupName())
            .Returns(Task.FromResult(groupName));
        chunkMock.Setup(x => x.AddPlayer(
                It.IsAny<string>(),
                playerName,
                It.IsAny<SerializableVector2>(),
                It.IsAny<Queue<SerializableVector2>>()))
            .Returns(Task.CompletedTask);
        chunkMock.Setup(x => x.GetVisibleChunks(It.IsAny<int>()))
            .Returns(
                Task.FromResult<VisibleWorldChunk[]>(
                    [new VisibleWorldChunk(chunkId, new WorldChunkGrainPosition(0, 0))]));

        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.AddToGroupAsync(groupName, connectionId))
            .Returns(Task.CompletedTask);
        realtimeUpdatesMock.Setup(x => x.RemoveFromGroupAsync(groupName, connectionId))
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Exactly(2)); // Once due to Initialize, once due to LeaveRealtimeUpdatesGroup

        PlayerState initialState = new PlayerState {
            Name = playerName,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);
        await playerGrain.Initialize(connectionId, playerName);

        // Act
        await playerGrain.LeaveRealtimeUpdatesGroup(groupName);

        // Assert
        realtimeUpdatesMock.Verify();
    }

    [Fact]
    public async Task OnDeactivateAsync_ShouldLeaveTheCurrentChunk() {
        // Arrange
        Guid playerGrainGuid = Guid.NewGuid();
        string playerName = "Test Player";
        long chunkId = 1L;
        string chunkGroupName = "Test Group";
        string connectionId = "Some Connection Id";

        // Create a mock chunk grain
        Mock<IWorldChunkGrain> chunkMock = Silo.AddProbe<IWorldChunkGrain>(chunkId);
        chunkMock.Setup(x => x.IsPlayerInChunk(It.IsAny<string>()))
            .Returns(Task.FromResult(true))
            .Verifiable(Times.Once);
        chunkMock.Setup(x => x.GetRealtimeUpdatesGroupName())
            .Returns(Task.FromResult(chunkGroupName))
            .Verifiable(Times.Exactly(1));
        chunkMock.Setup(x => x.GetVisibleChunks(It.IsAny<int>()))
            .Returns(
                Task.FromResult<VisibleWorldChunk[]>(
                    [new VisibleWorldChunk(chunkId, new WorldChunkGrainPosition(0, 0))]));

        // Create the realtime updates mock
        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.RemoveFromGroupAsync(chunkGroupName, connectionId))
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Once);

        // Set up the initial state
        PlayerState initialState = new PlayerState {
            Name = playerName,
            ChunkGrain = chunkMock.Object,
            Position = new SerializableVector2(0, 0)
        };
        Silo.AddPersistentState("player", "tableStore", initialState);

        // Create the player grain
        PlayerGrain playerGrain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);

        await playerGrain.Initialize(connectionId, playerName); // Needed to initialize the _realtimeUpdatesConnectionId

        // Act
        await playerGrain.OnDeactivateAsync(new DeactivationReason(), CancellationToken.None);

        // Assert
        chunkMock.Verify(
            x => x.RemovePlayer(playerGrain.GetPrimaryKeyString(), initialState.Name),
            Times.Once);
        chunkMock.Verify();
        realtimeUpdatesMock.Verify();
    }

    [Fact]
    public async Task OnPong_ShouldIgnorePingEvictedFromBoundedPendingWindow() {
        // Arrange
        ulong currentTick = 0;
        Mock<ITickManager> tickManagerMock = Silo.AddServiceProbe<ITickManager>();
        tickManagerMock.Setup(x => x.GetTicks()).Returns(() => currentTick);
        tickManagerMock.Setup(x => x.GetTicksPerSecond()).Returns(5);
        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.SendPing(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .Returns(Task.CompletedTask);
        realtimeUpdatesMock.Setup(x => x.SendTickOffset(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<int>(),
                It.IsAny<ulong>()))
            .Returns(Task.CompletedTask);
        PlayerGrain grain = await Silo.CreateGrainAsync<PlayerGrain>(Guid.NewGuid());
        string playerId = grain.GetPrimaryKeyString();

        // Act
        int pings = 0;
        for (currentTick = 0; currentTick <= 50; currentTick++) {
            await grain.OnTickAsync();
            if (currentTick % 5 == 0) {
                // We only send out pings on every 5th tick
                // So a pong should be received around that time
                await grain.OnPong(pings++);
            }
        }

        // Assert
        realtimeUpdatesMock.Verify(
            x => x.SendTickOffset(playerId, playerId, It.IsAny<int>(), It.IsAny<ulong>()),
            Times.Once);
        // We expect 1 SendTickOffset when the tick reaches 50
        // Because the _tickOffset must be -1 and is calculated after 10 samples have been collected
        // Each sample is created on the 5th tick (and tick 0)
        // So 10 * 5 = 50 ticks - 1 tick for tick 0 = 45 ticks.
        // At 45 ticks, the _tickOffset is calculated
        // Now we have to wait until currentTick % (_tickManager.GetTicksPerSecond() * 2) == 0
        // which is when currentTick = 50
    }

    [Fact]
    public async Task OnPong_ShouldIgnoreUnknownAndDuplicateSamplesAndRecalculateOnRollingWindow() {
        // Arrange
        ulong currentTick = 0;
        Mock<ITickManager> tickManagerMock = Silo.AddServiceProbe<ITickManager>();
        tickManagerMock.Setup(x => x.GetTicks()).Returns(() => currentTick);
        tickManagerMock.Setup(x => x.GetTicksPerSecond()).Returns(5);
        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.SendPing(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .Returns(Task.CompletedTask);
        realtimeUpdatesMock.Setup(x => x.SendTickOffset(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<int>(),
                It.IsAny<ulong>()))
            .Returns(Task.CompletedTask);
        PlayerGrain grain = await Silo.CreateGrainAsync<PlayerGrain>(Guid.NewGuid());
        string playerId = grain.GetPrimaryKeyString();

        for (currentTick = 0; currentTick <= 45; currentTick++) {
            await grain.OnTickAsync();
        }

        // Act
        await grain.OnPong(999);
        await grain.OnPong(0);
        await grain.OnPong(0);
        for (int sampleIndex = 9; sampleIndex >= 1; sampleIndex--) {
            await grain.OnPong(sampleIndex);
        }

        // Assert
        // The latest ten completed samples are retained and each subsequent pong refreshes the estimate.
        currentTick = 50;
        await grain.OnTickAsync();
        await grain.OnPong(10);
        realtimeUpdatesMock.Verify(
            x => x.SendTickOffset(playerId, playerId, It.Is<int>(offset => offset >= 1), currentTick),
            Times.Exactly(1));
    }

    [Fact]
    public async Task OnTickAsync_ShouldProcessInputsForCurrentTickAndUpdateMovement() {
        // Arrange
        ulong currentTick = 1234567890;
        ulong oldTick = currentTick - 1;
        Guid playerGrainGuid = Guid.NewGuid();
        Tuple<int, int, ulong, ulong>[] inputs = [
            new(1, 1, oldTick, 1),
            new(1, 2, currentTick, 2)
        ];
        Node node1 = new(new Position(1, 1));
        Node node2 = new(new Position(2, 1));
        Path path = new(
            PathType.Complete,
            [new Edge(node1, node2, Velocity.FromMetersPerSecond(1))]
        );

        // Current chunk is used when updating the movement
        Mock<IWorldChunkGrain> currentChunkMock = Silo.AddProbe<IWorldChunkGrain>(0L);
        currentChunkMock.Setup(x => x.GetPosition())
            .Returns(
                Task.FromResult<WorldChunkGrainPosition?>(
                    new WorldChunkGrainPosition(
                        inputs[1].Item1 + 1,
                        inputs[1].Item2 + 1)))
            .Verifiable(Times.Once);
        currentChunkMock.Setup(x => x.GetChunkIdByPosition(
                new WorldChunkGrainPosition(
                    inputs[1].Item1 / IWorldChunkGrain.SizeX,
                    inputs[1].Item2 / IWorldChunkGrain.SizeY)))
            .Returns(Task.FromResult<long?>(123L))
            .Verifiable(Times.Once);

        Mock<ITickManager> tickManagerMock = Silo.AddServiceProbe<ITickManager>();
        tickManagerMock.Setup(x => x.GetTicks())
            .Returns(currentTick)
            .Verifiable(Times.Exactly(2)); // 2 times in OnTickAsync method
        tickManagerMock.Setup(x => x.GetTicksPerSecond())
            .Returns(5)
            .Verifiable(Times.Exactly(3)); // 2 times for PlayerGrain constructor and once in the OnTickAsync method

        // Eventually called by the grain when applying the input
        Mock<IPathfindingService> pathfindingServiceMock = Silo.AddServiceProbe<IPathfindingService>();
        pathfindingServiceMock.Setup(x => x.FindPath(
                It.IsAny<Vector2>(),
                It.Is<Vector2>(v => v.X == inputs[0].Item1 && v.Y == inputs[0].Item2),
                It.IsAny<CancellationToken>()))
            .Verifiable(Times.Never); // It should NEVER be called for the old tick
        pathfindingServiceMock.Setup(x => x.FindPath(
                It.IsAny<Vector2>(),
                It.Is<Vector2>(v => v.X == inputs[1].Item1 && v.Y == inputs[1].Item2),
                It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Path?>(path))
            .Verifiable(Times.Once);

        // Eventually called by the grain when applying the input
        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.PlayerNewPathCreated(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<int[][]>(),
                It.IsAny<ulong?>())
            )
            .Verifiable(Times.Once);

        PlayerGrain grain = await Silo.CreateGrainAsync<PlayerGrain>(playerGrainGuid);
        foreach (var input in inputs) {
            await grain.ReceiveMovementIntent(input.Item1, input.Item2, input.Item3, input.Item4);
        }

        // Act
        await grain.OnTickAsync();

        // Assert
    }

    [Fact]
    public async Task OnTickAsync_ShouldSendPingsEveryFiveTicksToPlayerGroup() {
        // Arrange
        ulong currentTick = 0;
        Mock<ITickManager> tickManagerMock = Silo.AddServiceProbe<ITickManager>();
        tickManagerMock.Setup(x => x.GetTicks()).Returns(() => currentTick);
        tickManagerMock.Setup(x => x.GetTicksPerSecond()).Returns(5);
        Mock<IRealtimeUpdatesOrleans> realtimeUpdatesMock = Silo.AddServiceProbe<IRealtimeUpdatesOrleans>();
        realtimeUpdatesMock.Setup(x => x.SendPing(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .Returns(Task.CompletedTask);
        PlayerGrain grain = await Silo.CreateGrainAsync<PlayerGrain>(Guid.NewGuid());
        string playerId = grain.GetPrimaryKeyString();

        // Act
        for (currentTick = 0; currentTick <= 10; currentTick++) {
            await grain.OnTickAsync();
        }

        // Assert
        realtimeUpdatesMock.Verify(x => x.SendPing(playerId, playerId, 0), Times.Once);
        realtimeUpdatesMock.Verify(x => x.SendPing(playerId, playerId, 1), Times.Once);
        realtimeUpdatesMock.Verify(x => x.SendPing(playerId, playerId, 2), Times.Once);
        realtimeUpdatesMock.Verify(
            x => x.SendPing(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
            Times.Exactly(3));
    }

    [Fact]
    public async Task SetChunkVisibilityRadius_ShouldUpdateTheVisibleRadius() {
        // Arrange
        PlayerGrain grain = await Silo.CreateGrainAsync<PlayerGrain>(Guid.NewGuid());

        // Act
        grain.SetChunkVisibilityRadius(2);

        // Assert
        Assert.Equal(2, await grain.GetChunkVisibilityRadius());
    }
}