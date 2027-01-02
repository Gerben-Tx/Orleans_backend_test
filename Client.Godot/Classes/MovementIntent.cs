using Godot;
using Godot.Collections;

namespace Client.Godot.Classes;

public record MovementIntent {
    public string PlayerName { get; }
    public int DestinationX { get; }
    public int DestinationY { get; }
    public ulong Tick { get; }
    public ulong Id { get; }
    public bool IsSentToServer { get; set; }
    public Array<Vector2I> ClientPredictedPath { get; set; } = [];

    public MovementIntent(
        string playerName,
        int destinationX,
        int destinationY,
        ulong tick,
        ulong id
    ) {
        PlayerName = playerName;
        DestinationX = destinationX;
        DestinationY = destinationY;
        Tick = tick;
        Id = id;
    }

    public override string ToString() {
        return
            $"[[{DestinationX}, {DestinationY}], {Tick}, {Id}, {IsSentToServer}, {string.Join(",", ClientPredictedPath)}]";
    }
}