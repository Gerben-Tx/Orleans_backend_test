using System.Collections.Generic;

namespace IntegrationTesting;

// Shared between the Godot worker and the external test driver. Add commands and
// fields here when new scenarios need more control or observations.
public sealed class TestRequest {
    public int Id { get; set; }
    public string Command { get; set; } = "";
    public string PlayerId { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
}

public sealed class TestPoint {
    public float X { get; set; }
    public float Y { get; set; }

    public override string ToString() => $"({X}, {Y})";
}

public sealed class TestPlayer {
    public string Id { get; set; } = "";
    public TestPoint Position { get; set; } = new();
}

public sealed class TestObservation {
    public List<TestPoint> Positions { get; set; } = new();
    public List<TestPoint> Targets { get; set; } = new();
}

public sealed class TestResponse {
    public int Id { get; set; }
    public string? Error { get; set; }
    public bool Ready { get; set; }
    public string PlayerId { get; set; } = "";
    public List<TestPlayer> Players { get; set; } = new();
    public TestObservation? Observation { get; set; }
}