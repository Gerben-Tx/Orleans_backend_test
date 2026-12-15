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
    private const int MovementIntentTickDelay = 1; // Delay in ticks before sending the movement intent
    private readonly ClientSimulation _clientSimulation;
    private readonly PathfindingService _pathfindingService;
    private readonly RandomNumberGenerator _randomNumberGenerator = new();
    private ulong _lastSendMovementIntentId = 0;
    private System.Collections.Generic.Dictionary<ulong, MovementIntent> _movementIntents = new();
    /// <summary>
    /// Contains the whole path we generated ourselves. This includes vectors we may have already visited.
    /// Used to compare against the path we get from the server to see if we need to update our path or not.
    /// </summary>
    private Array<Vector2I>? PredictedPath { get; set; }
    private Array<Vector2I>? ServerPath { get; set; }
    private int _remainingPointsOnPath => Path?.Count ?? 0;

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
    }

    public ClientPlayer(
        ClientSimulation clientSimulation,
        Player player,
        PathfindingService pathfindingService
    ) : this(player.Id, player.Name, player.PlayerNode, clientSimulation, pathfindingService) { }

    public void MoveTo(
        Vector2I newPosition
    ) {
        MovementIntent intent = new MovementIntent(
            Name,
            newPosition.X,
            newPosition.Y,
            _clientSimulation.Ticks + MovementIntentTickDelay,
            ++_lastSendMovementIntentId
        );
        _movementIntents[_clientSimulation.Ticks] = intent;

        ApplyClientSidePrediction(newPosition);
    }

    private void ApplyClientSidePrediction(
        Vector2I newPosition
    ) {
        // Use pathfinding service to get the path locally
        Task<Path?> path = _pathfindingService.FindPath(
            new System.Numerics.Vector2(Position.X, Position.Y),
            new System.Numerics.Vector2(newPosition.X, newPosition.Y)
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
        });
    }

    public void HandleTick(
        WorldInfoMessage worldInfo
    ) {
        // Send movement intent to server (if we have one for this tick)
        _movementIntents.Remove(_clientSimulation.Ticks, out MovementIntent? movementIntent);
        if (movementIntent != null) {
            GD.Print(
                $"Sending movement intent ({movementIntent.DestinationX},{movementIntent.DestinationY},{_clientSimulation.Ticks})");
            ServerCommunicator.Instance.HubProxy.SendMovementIntent(
                movementIntent.PlayerName,
                movementIntent.DestinationX,
                movementIntent.DestinationY,
                movementIntent.Tick,
                movementIntent.Id
            );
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

        #region Move debug clients into random positions

        if (DisplayServer.WindowCanDraw()) {
            // Ignore real clients
            // so we only move debug clients
            return;
        }

        if (Path?.Count > 0) {
            return;
        }

        Vector2I randomPos = new(
            _randomNumberGenerator.RandiRange(0, worldInfo.WorldSizeX * worldInfo.ChunkSizeX),
            _randomNumberGenerator.RandiRange(0, worldInfo.WorldSizeY * worldInfo.ChunkSizeY)
        );
        MoveTo(randomPos);

        #endregion

#endif
    }

    public void ApplyServerReconciliation(
        Array<Vector2I> serverPath,
        ulong? id
    ) {
        if (id != null && id != _lastSendMovementIntentId) {
            // If we have an id and it doesn't match the last send movement intent id, ignore the new path
            GD.Print("Ignoring new path with id: ", id);
            return;
        }

        ServerPath = serverPath;

        // Override path if we don't have one yet locally
        if (Path == null || PredictedPath == null) {
            GD.Print("Override path because we don't have one yet locally");
            SetPathFromArray(serverPath);
            return;
        }

        // Check if server path matches predicted path
        Array<Vector2I> serverPathSliced = serverPath.GetSliceRange(
            _remainingPointsOnPath * -1,
            serverPath.Count); // Only verify the remaining points on the path
        Array<Vector2I> predictedPathSliced = PredictedPath.GetSliceRange(
            _remainingPointsOnPath * -1,
            PredictedPath.Count);

#if DEBUG
        GD.Print($"Remaining points on path: {_remainingPointsOnPath}");
        GD.Print($"Current position: [{Position.X}, {Position.Y}]");
        GD.Print(
            $"Current path:          {string.Join(" | ", Path.Select(row => $"[{string.Join(", ", row)}]"))}");
        GD.Print(
            $"Predicted path:        {string.Join(" | ", PredictedPath.Select(row => $"[{string.Join(", ", row)}]"))}");
        GD.Print(
            $"Predicted sliced path: {string.Join(" | ", predictedPathSliced.Select(row => $"[{string.Join(", ", row)}]"))}");
        GD.Print(
            $"Server path:           {string.Join(" | ", serverPath.Select(row => $"[{string.Join(", ", row)}]"))}");
        GD.Print(
            $"Server sliced path:    {string.Join(" | ", serverPathSliced.Select(row => $"[{string.Join(", ", row)}]"))}");
#endif

        bool predictedPathValid = false;
        foreach (Vector2I serverVector in serverPathSliced) {
            int serverIndex = serverPathSliced.IndexOf(serverVector);

            // Validate that the client vector and server vector match
            Vector2 clientVector = predictedPathSliced[serverIndex];
            if (clientVector.Equals(serverVector)) {
                // Client vector and server match, so continue to next vector
                predictedPathValid = true;
                continue;
            }

            // Predicted path doesn't match server path, override path with server path
            predictedPathValid = false;
            break;
        }

        if (predictedPathValid) {
            return; // Don't do anything if predicted path is valid
        }

        GD.Print("Predicted path doesn't match server path, override path with server path");
#if DEBUG
        DebugDraw2D.Config.TextBlockOffset = new Vector2I(
            (int)PlayerNode.GetViewport().GetVisibleRect().Size.X / 2,
            (int)PlayerNode.GetViewport().GetVisibleRect().Size.Y / 2);
        DebugDraw2D.SetText("Overriding path!", duration: 3);
#endif
        PredictedPath = null;
        SetPathFromArray(serverPathSliced);
        // SetPathFromArray(serverPath);
    }
}