using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Backend.Orleans.SharedContracts;
using Backend.Orleans.SharedContracts.Serialization;
using Backend.SignalR.SharedContracts;
using Microsoft.Extensions.Logging;
using Roy_T.AStar.Graphs;
using Path = Roy_T.AStar.Paths.Path;

namespace Backend.Orleans.GrainClasses;

public class PlayerGrain : BaseGrain, IPlayerGrain {
    private const double MinTickOffset = 2;
    private const double MaxTickOffset = 10;
    private static readonly TimeSpan RTT_SAMPLE_TIMEOUT = TimeSpan.FromSeconds(10); // TODO: Determine the right value
    private readonly List<PlayerInput> _inputs = new();
    private readonly ILogger<PlayerGrain> _logger;
    private readonly int _maxPendingRttSamples;
    private readonly IMetrics _metrics;
    private readonly IPathfindingService _pathFindingService;
    private readonly Dictionary<int, RttSample> _pendingRttSamples = new();
    private readonly IPersistentState<PlayerState> _playerState;
    private readonly IRealtimeUpdatesOrleans _realtimeUpdates;
    private readonly int _rttSampleWindowSize;
    private readonly List<RttSample> _rttSamples;
    private readonly ITickManager _tickManager;
    private int _chunkVisibileRadius = 1;
    private int _nextRttSampleIndex;
    private Queue<SerializableVector2> _path = new();
    private string? _realtimeUpdatesConnectionId;
    private int _tickOffset = -1;

    public PlayerGrain(
        [PersistentState("player", "tableStore")]
        IPersistentState<PlayerState> playerState,
        ILogger<PlayerGrain> logger,
        IRealtimeUpdatesOrleans realtimeUpdates,
        IPathfindingService pathfindingService,
        ITickManager tickManager,
        IMetrics metrics
    ) : base(logger) {
        _playerState = playerState;
        _logger = logger;
        _realtimeUpdates = realtimeUpdates;
        _pathFindingService = pathfindingService;
        _tickManager = tickManager;
        _metrics = metrics;
        _maxPendingRttSamples = Math.Max(10, 10 * (int)_tickManager.GetTicksPerSecond() / 5);
        _rttSampleWindowSize = Math.Max(10, 10 * (int)_tickManager.GetTicksPerSecond() / 5);
        _rttSamples = new(_rttSampleWindowSize);
    }

    public async Task EnterChunk(
        IWorldChunkGrain targetChunk
    ) {
        bool isPlayerInChunk = await targetChunk.IsPlayerInChunk(await GetKey());
        if (!isPlayerInChunk) {
            IWorldChunkGrain currentChunk = await GetCurrentChunk();

            _logger.LogDebug(
                "Moving player from chunk {CurrentChunkId} to chunk {NewChunkId}",
                await currentChunk.GetKey(),
                await targetChunk.GetKey()
            );

            // Exit from the current chunk
            await LeaveChunk(currentChunk);

            // Join realtime updates group for visible chunks
            List<Task> parallelizeTasks = [];
            VisibleWorldChunk[] visibleChunks = await targetChunk.GetVisibleChunks(_chunkVisibileRadius);
            foreach (VisibleWorldChunk visibleChunk in visibleChunks) {
                parallelizeTasks.Add(
                    JoinRealtimeUpdatesGroup(
                        await GrainFactory.GetGrain<IWorldChunkGrain>(visibleChunk.Id).GetRealtimeUpdatesGroupName()
                    ));
            }

            // Enter the new chunk
            // Must be below JoinRealtimeUpdatesGroup, otherwise the client won't receive this update
            await targetChunk.AddPlayer(
                this.GetPrimaryKeyString(),
                await GetName(),
                _playerState.State.Position,
                _path);

            await Task.WhenAll(parallelizeTasks);
        }

        // Update new chunk id in state
        if (_playerState.State.ChunkGrain != targetChunk) {
            _playerState.State.ChunkGrain = targetChunk;
            await _playerState.WriteStateAsync();
        }
    }

    public Task<IWorldChunkGrain> GetCurrentChunk() {
        return Task.FromResult(_playerState.State.ChunkGrain ?? GrainFactory.GetGrain<IWorldChunkGrain>(0L));
    }

    public async Task Initialize(
        string connectionId,
        string playerName
    ) {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        // The Name property is only null before this function. After it, it is always set.
        // We don't want to mark it nullable in PlayerState, because then we'd need to
        // always check for nulls which will never really happen.
        if (_playerState.State.Name == null) {
            _playerState.State.Name = playerName;
            await _playerState.WriteStateAsync();
        }

        _realtimeUpdatesConnectionId = connectionId;

        // Join players own realtime updates group (for things like ticks)
        await JoinRealtimeUpdatesGroup(await GetKey());

        // Move player to his last known chunk
        await EnterChunk(await GetCurrentChunk());
    }

    public async Task OnTickAsync() {
        // if (_inputs.Count == 0) {
        //     return;
        // }

        ulong currentTick = _tickManager.GetTicks();

        // _logger.LogDebug(
        //     $"[{currentTick}] Player position: ({_playerState.State.Position.X},{_playerState.State.Position.Y})");

        // _logger.LogDebug(
        //     $"All inputs: {_inputs.Count}, Old inputs: {_inputs.Count(input => input.Tick < currentTick)}");

        // Dequeue inputs and apply them
        _inputs.RemoveAll(input => input.Tick < currentTick); // Remove old inputs
        List<PlayerInput> inputsForThisTick = _inputs.Where(input => input.Tick == currentTick).ToList();
        foreach (PlayerInput playerInput in inputsForThisTick) {
            _inputs.Remove(playerInput);
            playerInput.Apply(this);

            _logger.LogDebug("Applied input: {InputId}", playerInput.Id);
        }

        // Simulate movement
        await MovementUpdate();

        // Calculate tick offset
        await SendPing(currentTick);

        // Send current offset every 2 seconds
        // if we have an offset (-1 means no offset yet)
        if (currentTick % (_tickManager.GetTicksPerSecond() * 2) == 0 && _tickOffset != -1) {
            await _realtimeUpdates.SendTickOffset(
                await GetKey(),
                this.GetPrimaryKeyString(),
                _tickOffset,
                _tickManager.GetTicks());
        }
    }

    public Task<SerializableVector2> GetPosition() {
        return Task.FromResult(_playerState.State.Position);
    }

    public Task<string> GetName() {
        return Task.FromResult(_playerState.State.Name);
    }

    public new Task DeactivateOnIdle() {
        base.DeactivateOnIdle();

        return Task.CompletedTask;
    }

    public Task<string> GetKey() => Task.FromResult(this.GetPrimaryKeyString());
    public Task<int> GetChunkVisibilityRadius() => Task.FromResult(_chunkVisibileRadius);

    public void SetChunkVisibilityRadius(
        int radius
    ) {
        _chunkVisibileRadius = radius;
    }

    [ExcludeFromCodeCoverage(Justification = "This is just for debugging purposes")]
    public async Task DebugMoveToChunk(
        IWorldChunkGrain chunkGrain
    ) {
        // Make sure we are not following a path anymore
        _path.Clear();


        #region Move player to the center of the chunk

        // We update the player position first so that when EnterChunk
        // sends its broadcast, the new player position is send with it
        // and the player is rendered in the chunk, rather than on it's old pos

        WorldChunkGrainPosition? chunkGrainPosition = await chunkGrain.GetPosition();
        if (chunkGrainPosition == null) {
            _logger.LogWarning("Could not find position for chunk {ChunkId}!", chunkGrain.GetKey());
            return;
        }

        _playerState.State.Position = new SerializableVector2(
            (chunkGrainPosition.X * IWorldChunkGrain.SizeX) + (IWorldChunkGrain.SizeX / 2),
            (chunkGrainPosition.Y * IWorldChunkGrain.SizeY) + (IWorldChunkGrain.SizeY / 2)
        );
        await _playerState.WriteStateAsync();

        #endregion

        await EnterChunk(chunkGrain);
    }

    public async Task CreateNewPathAndNotify(
        int destinationX,
        int destinationY,
        ulong? id
    ) {
        // Clear current path
        _path.Clear();

        IWorldChunkGrain currentChunk = await GetCurrentChunk();

        Path? newPath = await _pathFindingService.FindPath(
            _playerState.State.Position.ToVector2(),
            new Vector2(
                destinationX,
                destinationY
            )
        );
        if (newPath is null) {
            _logger.LogWarning("Could not find a path!");
            return;
        }

        Queue<SerializableVector2> newQueue = new();
        foreach (IEdge? edge in newPath.Edges) {
            newQueue.Enqueue(new SerializableVector2((int)edge.End.Position.X, (int)edge.End.Position.Y));
        }

        // Clone the queue to the _path
        // this is necessary because when we modify the queue, before sending it to the client,
        // the original queue is modified as well and the client receives only part of the path
        //
        // We have to set the _path before sending it to the client
        // so we don't lag behind. Otherwise, we would need to wait for the client's response.
        _path = new Queue<SerializableVector2>(newQueue);

        _logger.LogDebug(
            "New path created: {Path}",
            string.Join(" | ", newQueue.ToList().ConvertAll<string>(x => $"{x.X},{x.Y}").ToArray()));

        await _realtimeUpdates.PlayerNewPathCreated(
            await currentChunk.GetRealtimeUpdatesGroupName(),
            this.GetPrimaryKeyString(),
            newQueue.ToList().ConvertAll<int[]>(x => x.ToArray()).ToArray(),
            id
        );
    }

    public Task ReceiveMovementIntent(
        int destinationX,
        int destinationY,
        ulong tick,
        ulong id
    ) {
        _inputs.Add(new MovementInput(destinationX, destinationY, tick, id));
        _logger.LogDebug($"Received movement intent: {destinationX},{destinationY} for tick {tick} with id {id}");

        return Task.CompletedTask;
    }

    public async Task OnPong(
        int sampleIndex
    ) {
        if (!_pendingRttSamples.Remove(sampleIndex, out RttSample? rttSample)) {
            return;
        }

        long endTime = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(rttSample.StartTime, endTime) > RTT_SAMPLE_TIMEOUT) {
            return;
        }

        rttSample.EndTime = endTime;
        if (rttSample.GetElapsedMilliseconds() is not double elapsedMilliseconds ||
            !double.IsFinite(elapsedMilliseconds) ||
            elapsedMilliseconds < 0) {
            return;
        }

        await AddRttSample(rttSample, elapsedMilliseconds);
    }

    private async Task AddRttSample(
        RttSample rttSample,
        double elapsedMilliseconds
    ) {
        if (_rttSamples.Count == _rttSampleWindowSize) {
            _rttSamples.RemoveAt(0);
        }

        _logger.LogDebug("Adding RTT sample elapsed: {ElapsedMilliseconds} ms", elapsedMilliseconds);
        _rttSamples.Add(rttSample);

        _metrics.IncrementRttSampleDuration(elapsedMilliseconds, await GetKey());

        if (_rttSamples.Count < _rttSampleWindowSize) {
            return;
        }

        await CalculateOffset(_rttSamples.ToArray());
    }

    private async Task SendPing(
        ulong currentTick
    ) {
        if (currentTick % 5 != 0) {
            return;
        }

        long startTime = Stopwatch.GetTimestamp();

        // Remove timed out samples
        // and calculate them as being timed-out
        foreach (KeyValuePair<int, RttSample> pendingSample in _pendingRttSamples.ToArray()) {
            if (Stopwatch.GetElapsedTime(pendingSample.Value.StartTime, startTime) > RTT_SAMPLE_TIMEOUT) {
                _logger.LogWarning("RTT sample timed out: {SampleIndex}", pendingSample.Key);

                _pendingRttSamples.Remove(pendingSample.Key);
                pendingSample.Value.EndTime = pendingSample.Value.StartTime +
                                              (long)(Stopwatch.Frequency * RTT_SAMPLE_TIMEOUT.TotalSeconds);
                await AddRttSample(pendingSample.Value, RTT_SAMPLE_TIMEOUT.TotalMilliseconds);
            }
        }

        // Remove oldest sample if we have too many pending samples
        if (_pendingRttSamples.Count >= _maxPendingRttSamples) {
            _logger.LogWarning("Max pending RTT samples reached, removing oldest sample");

            KeyValuePair<int, RttSample> oldestSample = _pendingRttSamples.MinBy(sample => sample.Value.StartTime);
            _pendingRttSamples.Remove(oldestSample.Key);
        }

        // Calculate the next sample index, skipping any that are already in use
        int sampleIndex = _nextRttSampleIndex++;
        while (_pendingRttSamples.ContainsKey(sampleIndex)) {
            sampleIndex = _nextRttSampleIndex++;
        }

        // Create the new sample
        _pendingRttSamples.Add(sampleIndex, new RttSample(startTime));

        // Ping client
        await _realtimeUpdates.SendPing(
            await GetKey(),
            this.GetPrimaryKeyString(),
            sampleIndex
        );
    }

    private async Task CalculateOffset(
        RttSample[] rttSamples
    ) {
        double[] elapsedTimes = rttSamples
            .Select(sample => sample.GetElapsedMilliseconds())
            .Where(elapsedMilliseconds => elapsedMilliseconds.HasValue)
            .Select(elapsedMilliseconds => elapsedMilliseconds!.Value)
            .ToArray();
        double jitter = 0;
        double requiredLeadMilliseconds = 0;
        _tickOffset = CalculateTickOffset(
            elapsedTimes,
            _tickManager.GetTicksPerSecond(),
            ref jitter,
            ref requiredLeadMilliseconds);

        _metrics.IncrementTickOffsetCounter(_tickOffset, await GetKey());
        _metrics.IncrementJitterCounter(jitter, await GetKey());
        _metrics.IncrementRequiredLeadMillisecondsCounter(requiredLeadMilliseconds, await GetKey());
    }

    internal static int CalculateTickOffset(
        IReadOnlyCollection<double> rttSamplesMilliseconds,
        uint ticksPerSecond,
        ref double jitter,
        ref double requiredLeadMilliseconds
    ) {
        double[] validSamples = rttSamplesMilliseconds
            .Where(sample => double.IsFinite(sample) && sample >= 0)
            .ToArray();
        if (validSamples.Length == 0 || ticksPerSecond == 0) {
            return 0;
        }

        const double smoothingFactor = 0.2; // TODO: Determine the right value
        double smoothedRtt = validSamples[0];
        foreach (double sample in validSamples.Skip(1)) {
            smoothedRtt = (smoothingFactor * sample) + ((1 - smoothingFactor) * smoothedRtt);
        }

        jitter = validSamples.Average(sample => Math.Abs(sample - smoothedRtt));
        double tickDurationMilliseconds = 1000.0 / ticksPerSecond;
        double safetyMarginMilliseconds = tickDurationMilliseconds;
        requiredLeadMilliseconds = (smoothedRtt / 2) + jitter + safetyMarginMilliseconds;
        requiredLeadMilliseconds *= 2; // Account for the latency when sending this to client
        return (int)Math.Clamp(
            Math.Ceiling(requiredLeadMilliseconds / tickDurationMilliseconds),
            MinTickOffset,
            MaxTickOffset);
    }

    public override async Task OnActivateAsync(
        CancellationToken cancellationToken
    ) {
        await base.OnActivateAsync(cancellationToken);

        _tickManager.RegisterTickCallback(TickCallback);
    }

    public override async Task OnDeactivateAsync(
        DeactivationReason reason,
        CancellationToken cancellationToken
    ) {
        await LeaveChunk(await GetCurrentChunk());

        await base.OnDeactivateAsync(reason, cancellationToken);

        _tickManager.UnregisterTickCallback(TickCallback);
    }

    private void TickCallback() {
        // Make this grain send a message to itself to call OnTickAsync
        // If we called OnTickAsync directly, it wouldn't work
        // because the TickManager cannot execute grain code
        // because it runs outside the grain context (on a thread-pool thread)
        this.AsReference<IPlayerGrain>().OnTickAsync();
    }

    public async Task LeaveChunk(
        IWorldChunkGrain chunk
    ) {
        // Leave the chunk
        await chunk.RemovePlayer(this.GetPrimaryKeyString(), await GetName());

        // Leave realtime updates group for visible chunks
        List<Task> parallelizeTasks = [];
        VisibleWorldChunk?[] visibleChunks = await chunk.GetVisibleChunks(_chunkVisibileRadius);
        foreach (VisibleWorldChunk? visibleChunk in visibleChunks) {
            if (visibleChunk == null) {
                continue;
            }

            parallelizeTasks.Add(
                LeaveRealtimeUpdatesGroup(
                    await GrainFactory.GetGrain<IWorldChunkGrain>(visibleChunk.Id).GetRealtimeUpdatesGroupName()
                ));
        }

        await Task.WhenAll(parallelizeTasks);

        // Persist state
        // Mainly for persisting position, which we don't need to do every tick.
        await _playerState.WriteStateAsync();
    }

    public async Task JoinRealtimeUpdatesGroup(
        string groupName
    ) {
        if (_realtimeUpdatesConnectionId == null) {
            return;
        }

        await _realtimeUpdates.AddToGroupAsync(groupName, _realtimeUpdatesConnectionId);
    }

    public async Task LeaveRealtimeUpdatesGroup(
        string groupName
    ) {
        if (_realtimeUpdatesConnectionId == null) {
            return;
        }

        await _realtimeUpdates.RemoveFromGroupAsync(groupName, _realtimeUpdatesConnectionId);
    }

    private async Task MovementUpdate() {
        // If we somehow have no path, just return
        if (_path.Count == 0) {
            // _logger.LogWarning("Path is empty!");
            return;
        }

        IWorldChunkGrain currentChunk = await GetCurrentChunk();

        // _logger.LogDebug("Sending path movement update...");
        SerializableVector2 newPosition = _path.Dequeue();

        _logger.LogDebug(
            "Current player position: {PlayerStatePosition} | New player position: {NewPosition}",
            _playerState.State.Position.ToArray(),
            newPosition.ToArray());

        _playerState.State.Position = newPosition; // Save position in state
        await _playerState.WriteStateAsync();

        WorldChunkGrainPosition? currentChunkPosition = await currentChunk.GetPosition();
        if (currentChunkPosition == null) {
            _logger.LogWarning("Could not find position for chunk {ChunkId}!", currentChunk.GetKey());
            return;
        }

        var newChunkPosition = new WorldChunkGrainPosition(
            newPosition.X / IWorldChunkGrain.SizeX,
            newPosition.Y / IWorldChunkGrain.SizeY
        );

        // Enter new chunk if we cross borders
        if (newChunkPosition != currentChunkPosition) {
            long? newChunkId = await currentChunk.GetChunkIdByPosition(newChunkPosition);
            if (newChunkId == null) {
                _logger.LogWarning("Could not find chunk id for position {Position}!", newChunkPosition);
                return;
            }

            await EnterChunk(GrainFactory.GetGrain<IWorldChunkGrain>(newChunkId.Value));
        }
    }
}