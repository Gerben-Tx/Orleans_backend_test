using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.SignalR.SharedContracts;
using Client.Godot.Classes;
using Godot;
using IntegrationTesting;

namespace Client.Godot.Testing;

// This scene is launched explicitly by the external test runner. Requests are
// executed on the Godot thread; the socket reader only enqueues messages.
public partial class TestWorker : Node {
    private readonly Dictionary<string, TestObservation> _observations = new();
    private readonly ConcurrentQueue<TestRequest> _requests = new();
    private TcpClient? _connection;
    private volatile bool _driverDisconnected;
    private string? _startupError;
    private World? _world;
    private StreamWriter? _writer;

    public override async void _Ready() {
        try {
            int port = int.Parse(System.Environment.GetEnvironmentVariable("GODOT_TEST_PORT") ?? "");
            string name = System.Environment.GetEnvironmentVariable("GODOT_TEST_PLAYER_NAME")
                          ?? throw new InvalidOperationException("GODOT_TEST_PLAYER_NAME is required.");
            int chunk = int.Parse(System.Environment.GetEnvironmentVariable("GODOT_TEST_CHUNK") ?? "");
            _connection = new TcpClient();
            await _connection.ConnectAsync(IPAddress.Loopback, port);
            NetworkStream stream = _connection.GetStream();
            _writer = new StreamWriter(stream) { AutoFlush = true };
            _ = ReadRequestsAsync(new StreamReader(stream));

            IRealtimeUpdatesHub hub = await ServerCommunicator.Instance.ConnectToRealtimeUpdates(name);
            ServerCommunicator.Instance.PlayerId = await hub.RegisterPlayerGrain(name);
            await hub.DebugMoveToChunk(name, chunk);
            _world = GD.Load<PackedScene>("res://world.tscn").Instantiate<World>();
            _world.Name = "World";
            _world.DebugEnableHeadlessAutoMovement = false;
            _world.PlayerPositionTargeted += RecordTarget;
            GetTree().Root.AddChild(_world);
        } catch (Exception ex) {
            _startupError = ex.ToString();
            GD.PrintErr(_startupError);
        }
    }

    private async Task ReadRequestsAsync(
        StreamReader reader
    ) {
        try {
            while (await reader.ReadLineAsync() is { } line) {
                TestRequest? request = JsonSerializer.Deserialize<TestRequest>(line);
                if (request != null) _requests.Enqueue(request);
            }
        } catch (Exception ex) {
            GD.PrintErr($"Test control connection failed: {ex}");
        } finally {
            _driverDisconnected = true;
        }
    }

    public override void _Process(
        double delta
    ) {
        if (_driverDisconnected) {
            GetTree().Quit();
            return;
        }

        if (_world != null) {
            foreach (var (playerId, observation) in _observations) {
                PlayerNode? player = FindPlayer(playerId);
                if (player == null) continue;
                TestPoint point = Point(player.Position);
                if (observation.Positions.Count == 0 ||
                    DistanceSquared(observation.Positions[^1], point) >= 0.01f) {
                    observation.Positions.Add(point);
                }
            }
        }

        while (_requests.TryDequeue(out TestRequest? request)) {
            TestResponse response = Handle(request);
            _writer?.WriteLine(JsonSerializer.Serialize(response));

            if (request.Command == "shutdown") GetTree().Quit();
        }
    }

    private TestResponse Handle(
        TestRequest request
    ) {
        TestResponse response = new() {
            Id = request.Id,
            Ready = _world?.IsInitialized == true,
            PlayerId = ServerCommunicator.Instance.PlayerId ?? "",
            Error = _startupError
        };
        try {
            if (response.Error != null) return response;
            if (_world != null) {
                response.Players = _world.GetNode<Node>("Players").GetChildren()
                    .OfType<PlayerNode>().Select(p => new TestPlayer {
                        Id = p.Name.ToString(), Position = Point(p.Position)
                    }).ToList();
            }

            GD.Print(
                $"TestWorker: Request: Command: {request.Command}, PlayerId: {request.PlayerId}, Id: {request.Id}");

            switch (request.Command) {
                case "status": break;
                case "observe":
                    if (!response.Ready || FindPlayer(request.PlayerId) == null)
                        throw new InvalidOperationException($"Player {request.PlayerId} is not visible.");
                    _observations[request.PlayerId] = new TestObservation();
                    _observations[request.PlayerId].Positions.Add(Point(FindPlayer(request.PlayerId)!.Position));
                    GD.Print($"Observation added: Position: {Point(FindPlayer(request.PlayerId)!.Position)}");
                    break;
                case "observation":
                    if (!_observations.TryGetValue(request.PlayerId, out TestObservation? observation))
                        throw new InvalidOperationException($"Not observing {request.PlayerId}.");
                    response.Observation = observation;
                    GD.Print(
                        $"Observation returned: Positions: {string.Join(", ", observation.Positions)}, Targets: {string.Join(", ", observation.Targets)}");
                    break;
                case "move":
                    if (!response.Ready) throw new InvalidOperationException("World is not ready.");
                    _world!.MoveLocalPlayerTo(new Vector2I(request.X, request.Y));
                    GD.Print($"Move: Position: {new Vector2I(request.X, request.Y)}");
                    break;
                case "shutdown": break;
                default: throw new InvalidOperationException($"Unknown command: {request.Command}");
            }
        } catch (Exception ex) {
            response.Error = ex.ToString();
        }

        return response;
    }

    private PlayerNode? FindPlayer(
        string id
    ) => _world?.GetNodeOrNull<PlayerNode>($"Players/{id}");

    private void RecordTarget(
        string id,
        Vector2I position
    ) {
        if (_observations.TryGetValue(id, out TestObservation? observation))
            observation.Targets.Add(new TestPoint { X = position.X, Y = position.Y });
    }

    private static TestPoint Point(
        Vector3 p
    ) => new() { X = p.X, Y = p.Z };

    private static float DistanceSquared(
        TestPoint a,
        TestPoint b
    ) =>
        (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);

    public override void _ExitTree() {
        _connection?.Dispose();
    }
}