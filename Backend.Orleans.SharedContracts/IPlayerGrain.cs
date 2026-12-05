using Backend.Orleans.SharedContracts.Serialization;

namespace Backend.Orleans.SharedContracts;

public interface IPlayerGrain : IGrainWithGuidKey {
    public Task EnterChunk(
        IWorldChunkGrain targetChunk
    );

    public Task<IWorldChunkGrain> GetCurrentChunk();

    public Task Initialize(
        string connectionId,
        string playerName
    );

    public Task<SerializableVector2> GetPosition();
    public Task<string> GetName();
    public Task DeactivateOnIdle();
    public Task<string> GetKey();
    public Task<int> GetChunkVisibilityRadius();

    public void SetChunkVisibilityRadius(
        int radius
    );

    public Task DebugMoveToChunk(
        IWorldChunkGrain chunkGrain
    );

    public Task OnTickAsync();

    public Task OnPong(
        int sampleIndex
    );

    public Task ReceiveMovementIntent(
        int destinationX,
        int destinationY,
        ulong tick,
        ulong id
    );

    public Task CreateNewPathAndNotify(
        int destinationX,
        int destinationY,
        ulong? id
    );
}