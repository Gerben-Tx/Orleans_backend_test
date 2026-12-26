# Godot integration tests

These xUnit tests launch independent headless Godot .NET clients against the real backend. Start Azurite, the Orleans silo and SignalR hub first (the client expects the hub at `http://localhost:5202`). Use Godot 4.6.1 .NET and the .NET SDK.

From the repository root:

```powershell
# Set this if Godot is not on PATH or installed in the default Windows location.
$env:GODOT_MONO = 'C:\path\to\Godot_v4.6.1-stable_mono_win64_console.exe'
dotnet test Tests.Client.Godot/Tests.Client.Godot.csproj --configuration Debug
```

The test project builds the Godot C# project. Debug configuration is required because the editor runtime loads its Debug assembly. The project is separate from the solution so ordinary backend unit tests do not require a running game stack. The test stops its clients on completion and uses a unique player name per run. Player registrations and state persist in the backend storage; use isolated development storage when that matters.

`GodotClient` owns a process and exchanges JSON requests with `TestWorker.tscn` over a loopback connection. The worker executes requests and samples `PlayerNode` positions on Godot's main thread. The shared `TestProtocol.cs` defines the messages. To add a scenario, reuse the process driver and existing `status`, `observe`, `observation`, and `move` commands; add a protocol field and worker handler when a new kind of action or observation is needed. Observations include rendered positions and the ordered simulation targets so assertions can distinguish actual movement from a path message alone.
