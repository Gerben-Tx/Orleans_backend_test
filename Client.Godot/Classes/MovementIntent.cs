namespace Client.Godot.Classes;

public record MovementIntent {
    public string PlayerName { get; }
    public int DestinationX { get; }
    public int DestinationY { get; }
    public ulong Tick { get; }
    public ulong Id { get; }

    public MovementIntent(
        string playerName,
        int destinationX,
        int destinationY,
        ulong tick,
        ulong id
    ) {
        this.PlayerName = playerName;
        this.DestinationX = destinationX;
        this.DestinationY = destinationY;
        this.Tick = tick;
        this.Id = id;
    }
}