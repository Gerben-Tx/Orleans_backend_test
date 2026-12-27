using IntegrationTesting;
using Xunit;
using Xunit.Sdk;

namespace Tests.Client.Godot;

public class MultiplayerMovementTests {
    private static bool _headless = true;

    private static async Task<TestResponse> WaitUntilAsync(
        GodotClient client,
        Func<TestResponse, bool> condition,
        CancellationToken ct
    ) {
        TestResponse? last = null;
        try {
            while (true) {
                last = await client.SendAsync("status", cancellationToken: ct);
                if (condition(last)) return last;
                await Task.Delay(50, ct);
            }
        } catch (Exception ex) when (ct.IsCancellationRequested) {
            string visible = last == null
                ? "no response"
                : $"ready={last.Ready}, local={last.PlayerId}, visible={string.Join(", ", last.Players.Select(p => p.Id))}";
            throw new TimeoutException($"Timed out waiting for the Godot world: {visible}\n{client.Log}", ex);
        }
    }

    private static async Task<TestObservation> WaitForArrivalAsync(
        GodotClient client,
        string playerId,
        TestPoint end,
        CancellationToken ct
    ) {
        TestObservation? last = null;
        try {
            while (true) {
                last = (await client.SendAsync("observation", playerId, cancellationToken: ct)).Observation!;
                if (last.Positions.Any(p => Distance(p, end) <= 0.6f)) return last;
                await Task.Delay(50, ct);
            }
        } catch (Exception ex) when (ct.IsCancellationRequested) {
            TestPoint? position = last?.Positions.LastOrDefault();
            string actual = position == null ? "no position" : $"({position.X}, {position.Y})";
            string targets = last == null ? "none" : string.Join(", ", last.Targets.Select(p => $"({p.X}, {p.Y})"));
            throw new TimeoutException(
                $"Player {playerId} did not reach ({end.X}, {end.Y}); last position: {actual}; targets: {targets}.\n{client.Log}",
                ex);
        }
    }

    private static void AssertMovement(
        TestObservation observation,
        TestPoint start,
        TestPoint middle,
        TestPoint end
    ) {
        Assert.True(
            observation.Positions.Any(p => Distance(p, start) > 0.6f && Distance(p, end) > 0.6f),
            "Player never visibly moved through an intermediate position.");
        Assert.All(
            observation.Positions,
            p => Assert.True(
                MathF.Abs(p.Y - start.Y) <= 0.6f && p.X >= start.X - 0.6f && p.X <= end.X + 0.6f,
                $"Player left the expected route at ({p.X}, {p.Y})."));
        int first = observation.Targets.FindIndex(p => Distance(p, middle) < 0.01f);
        int last = observation.Targets.FindIndex(p => Distance(p, end) < 0.01f);
        Assert.True(
            first >= 0 && last > first,
            $"Expected targets ({middle.X},{middle.Y}) then ({end.X},{end.Y}); got {string.Join(", ", observation.Targets.Select(p => $"({p.X},{p.Y})"))}.");
        AssertNear(end, observation.Positions.Last());
    }

    private static void AssertNear(
        TestPoint expected,
        TestPoint actual
    ) =>
        Assert.True(
            Distance(expected, actual) <= 0.6f,
            $"Expected ({expected.X},{expected.Y}), got ({actual.X},{actual.Y}).");

    private static float Distance(
        TestPoint a,
        TestPoint b
    ) => MathF.Sqrt(MathF.Pow(a.X - b.X, 2) + MathF.Pow(a.Y - b.Y, 2));

    private static string FindGodotProject() {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null) {
            string path = Path.Combine(directory.FullName, "Client.Godot");
            if (File.Exists(Path.Combine(path, "project.godot"))) return path;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            "Could not find Client.Godot/project.godot above the test output directory.");
    }

    /// <summary>
    /// The example selects chunk 12 and a straight two-cell route. It waits for initialization and player visibility,
    /// records both clients' views, and checks intermediate movement, route targets, and arrival.
    /// </summary>
    [Fact]
    public async Task LocalAndRemoteClientsSeeMovementAlongTheExpectedPath() {
        // Arrange
        // _headless = false;
        // using CancellationTokenSource timeout = new(); // No timeout

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10)); // Timeout until test is failed
        string projectPath = FindGodotProject();
        string logFolderPath = Path.Combine(AppContext.BaseDirectory, "logs");
        string runId = Guid.NewGuid().ToString("N");
        CancellationToken ct = timeout.Token;
        await using GodotClient first = await GodotClient.StartAsync(
            projectPath,
            logFolderPath,
            $"test_{runId}_1",
            12,
            ct,
            _headless);
        TestResponse firstReady = await WaitUntilAsync(
            first,
            r => r.Ready && r.Players.Any(p => p.Id == r.PlayerId),
            ct);
        await using GodotClient second = await GodotClient.StartAsync(
            projectPath,
            logFolderPath,
            $"test_{runId}_2",
            12,
            ct,
            _headless);
        TestResponse secondReady = await WaitUntilAsync(
            second,
            r => r.Ready && r.Players.Any(p => p.Id == firstReady.PlayerId),
            ct);
        await WaitUntilAsync(first, r => r.Players.Any(p => p.Id == secondReady.PlayerId), ct);
        string playerId = firstReady.PlayerId;

        // Act
        TestPoint start = new() { X = 75, Y = 45 };
        TestPoint middle = new() { X = 80, Y = 45 };
        TestPoint end = new() { X = 85, Y = 45 };
        AssertNear(start, firstReady.Players.Single(p => p.Id == playerId).Position);
        AssertNear(start, secondReady.Players.Single(p => p.Id == playerId).Position);
        await first.SendAsync("observe", playerId, cancellationToken: ct);
        await second.SendAsync("observe", playerId, cancellationToken: ct);
        await first.SendAsync("move", x: (int)end.X, y: (int)end.Y, cancellationToken: ct);

        // Assert
        TestObservation local = await WaitForArrivalAsync(first, playerId, end, ct);
        TestObservation remote = await WaitForArrivalAsync(second, playerId, end, ct);
        AssertMovement(local, start, middle, end);
        AssertMovement(remote, start, middle, end);
    }
}