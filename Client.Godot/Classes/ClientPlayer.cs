using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Backend.SignalR.SharedContracts;
using Godot;
using Godot.Collections;
using Roy_T.AStar.Paths;
using Shared.Pathfinding;

namespace Client.Godot.Classes;

public class ClientPlayer : Player {
    private readonly ClientSimulation _clientSimulation;
    private readonly PathfindingService _pathfindingService;
    private readonly RandomNumberGenerator _randomNumberGenerator = new();
    private System.Collections.Generic.Dictionary<ulong, MovementIntent> _movementIntents = new();

#if DEBUG
    public bool DebugEnableHeadlessAutoMovement { get; set; } = true;
#endif

    /// <summary>
    /// Contains the whole path we generated ourselves. This includes vectors we may have already visited.
    /// Used to compare against the path we get from the server to see if we need to update our path or not.
    /// </summary>
    private Array<Vector2I>? PredictedPath { get; set; }
    private Array<Vector2I>? ServerPath { get; set; }

    public ClientPlayer(
        string id,
        string name,
        PlayerNode playerNode,
        ClientSimulation clientSimulation,
        PathfindingService pathfindingService
    ) : base(id, name, playerNode) {
        _clientSimulation = clientSimulation;
        _pathfindingService = pathfindingService;

        PlayerNode.GetNode<Camera3D>("Camera3D").Current = true;

#if DEBUG
        DebugDraw2D.Config.TextBlockPosition = DebugDraw2DConfig.BlockPosition.LeftBottom;
#endif
    }

    public ClientPlayer(
        ClientSimulation clientSimulation,
        Player player,
        PathfindingService pathfindingService
    ) : this(player.Id, player.Name, player.PlayerNode, clientSimulation, pathfindingService) { }

    public void MoveTo(
        Vector2I newPosition
    ) {
        ulong ticks = _clientSimulation.Ticks;
        ulong id = _clientSimulation.Ticks;
        MovementIntent movementIntent = new(
            Name,
            newPosition.X,
            newPosition.Y,
            ticks,
            id
        );
        _movementIntents[id] = movementIntent;
    }

    private void ApplyClientSidePrediction(
        MovementIntent movementIntent
    ) {
        // Use pathfinding service to get the path locally
        Task<Path?> path = _pathfindingService.FindPath(
            new System.Numerics.Vector2(Position.X, Position.Y),
            new System.Numerics.Vector2(movementIntent.DestinationX, movementIntent.DestinationY)
        );

        // Give new path to player
        path.ContinueWith(task => {
            if (task.Result == null) {
                Path = null;
                PredictedPath = null;

                return;
            }

            Path = new Queue<Vector2I>(
                task.Result.Edges.ToList()
                    .ConvertAll(input => new Vector2I((int)input.End.Position.X, (int)input.End.Position.Y)));
            PredictedPath = (Array<Vector2I>)[.. Path];
            movementIntent.ClientPredictedPath = PredictedPath;
        });
    }

    public void HandleTick(
        WorldChunkList worldChunkList
    ) {
        // GD.Print($"[{_clientSimulation.Ticks}] Player position: ({Position.X},{Position.Y})");
        GD.Print(
            $"[{_clientSimulation.Ticks}] {_movementIntents.Count} {(_movementIntents.Count > 0 ? _movementIntents.First().ToString() : "")}");

#if DEBUG

        #region Move debug clients into random positions in visible chunks (must be before sending intent to server)

        if (DebugEnableHeadlessAutoMovement) {
            ulong waitDelayInTicks = (ulong)_randomNumberGenerator.RandiRange(4, 40);
            if (_movementIntents.Count == 0 &&
                (Path == null || Path.Count == 0) &&
                _clientSimulation.Ticks % waitDelayInTicks == 0
               ) {
                int randomChunkIndex = _randomNumberGenerator.RandiRange(0, worldChunkList.Count - 1);
                if (worldChunkList[randomChunkIndex].Tiles.Count > 0) {
                    int randomChunkTileIndex = _randomNumberGenerator.RandiRange(
                        0,
                        worldChunkList[randomChunkIndex].Tiles.Count - 1);

                    MoveTo(worldChunkList[randomChunkIndex].Tiles[randomChunkTileIndex].ServerPosition);
                }
            }
        }

        #endregion

#endif

        // Send movement intent to server (if we have one for this tick)
        _movementIntents.TryGetValue(_clientSimulation.Ticks, out MovementIntent? movementIntent);
        if (movementIntent != null) {
            ApplyClientSidePrediction(movementIntent);

            GD.Print(
                $"Sending movement intent {movementIntent}");
            ServerCommunicator.Instance.HubProxy.SendMovementIntent(
                movementIntent.PlayerName,
                movementIntent.DestinationX,
                movementIntent.DestinationY,
                movementIntent.Tick,
                movementIntent.Id
            );
            movementIntent.IsSentToServer = true;
        }

#if DEBUG
        PlayerPositionMessage? debugPlayerPositionMessage = Task.Run(() =>
            ServerCommunicator.Instance.HubProxy.DebugGetPlayerPosition(Name)).GetAwaiter().GetResult();
        if (debugPlayerPositionMessage != null) {
            DebugDraw3D.DrawCapsule(
                new Vector3(debugPlayerPositionMessage.X, 1, debugPlayerPositionMessage.Y),
                Quaternion.Identity,
                0.5f,
                2.0f,
                new Color(0, 0, 1),
                1.0f);
        }

        if (PredictedPath != null) {
            DebugDraw3D.DrawArrowPath(
                PredictedPath.Select(vector2I => new Vector3(vector2I.X, 1, vector2I.Y)).ToArray(),
                new Color(1, 0, 0),
                duration: 4.0f,
                is_absolute_size: true,
                arrow_size: 1.5f);
        }

        if (ServerPath != null) {
            DebugDraw3D.DrawArrowPath(
                ServerPath.Select(vector2I => new Vector3(vector2I.X, 1, vector2I.Y)).ToArray(),
                new Color(0, 0, 1),
                duration: 4.0f,
                is_absolute_size: true,
                arrow_size: 1.5f);
        }

        #region Show movement intents

        DebugDraw2D.BeginTextGroup("Movement intents:", 1);

        if (_movementIntents.Count > 0) {
            foreach (KeyValuePair<ulong, MovementIntent> keyValuePair in _movementIntents) {
                DebugDraw2D.SetText(keyValuePair.Key.ToString(), keyValuePair.Value.ToString(), duration: 10);
            }
        } else {
            DebugDraw2D.SetText("None");
        }

        DebugDraw2D.EndTextGroup();

        #endregion

#endif
    }

    public void ApplyServerReconciliation(
        Array<Vector2I> serverPath,
        ulong? id
    ) {
        if (id == null) {
            GD.Print("Ignoring new path, because of missing id");
            return;
        }

        // Get the current movement intent
        _movementIntents.Remove(id.Value, out MovementIntent? movementIntent);

        // Remove all intents with id smaller than the received id
        // This cleans up intents that are no longer relevant
        foreach (KeyValuePair<ulong, MovementIntent> keyValuePair in from keyValuePair in _movementIntents
                 let intent = keyValuePair.Value
                 where intent.Id < id.Value
                 select keyValuePair) {
            _movementIntents.Remove(keyValuePair.Key);
        }

        if (movementIntent == null) {
            // If we have an id, and it doesn't match any movement intents, ignore the new path
            GD.Print($"Ignoring new path with id: {id}, because of missing local movement intent");
            return;
        }

        ServerPath = serverPath;

        // Override path if we don't have one yet locally
        if (Path == null || PredictedPath == null) {
            GD.Print("Override path because we don't have one yet locally");
            SetPathFromArray(serverPath);
            return;
        }

#if DEBUG
        GD.Print($"Current position: [{Position.X}, {Position.Y}]");
        GD.Print(
            $"Current path:          {string.Join(" | ", Path.Select(row => $"[{string.Join(", ", row)}]"))}");
        GD.Print(
            $"Predicted path:        {string.Join(" | ", movementIntent.ClientPredictedPath.Select(row => $"[{string.Join(", ", row)}]"))}");
        GD.Print(
            $"Server path:           {string.Join(" | ", serverPath.Select(row => $"[{string.Join(", ", row)}]"))}");
#endif

        bool predictedPathValid = false;
        foreach (Vector2I serverVector in serverPath) {
            int serverIndex = serverPath.IndexOf(serverVector);

            // Validate that the client vector and server vector match
            Vector2 clientVector = movementIntent.ClientPredictedPath[serverIndex];
            if (clientVector.Equals(serverVector)) {
                // Client vector and server match, so continue to next vector
                predictedPathValid = true;
                continue;
            }

            // Predicted path doesn't match server path, override path with server path
            predictedPathValid = false;
            break;
        }

#if DEBUG
        DebugDraw2D.SetText(
            "Path status",
            predictedPathValid ? "OK" : "Overriding path!",
            duration: 10,
            color_of_value: predictedPathValid ? Colors.Green : Colors.Red);
#endif

        if (predictedPathValid) {
            return; // Don't do anything if predicted path is valid
        }

        GD.Print("Predicted path doesn't match server path, override path with server path");

        PredictedPath = null;
        SetPathFromArray(serverPath);
    }
}