using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using IntegrationTesting;

namespace Tests.Client.Godot;

// Owns one Godot process. Additional scenarios can reuse SendAsync and the
// protocol without coupling xUnit to Godot's scene tree or frame loop.
internal sealed class GodotClient : IAsyncDisposable {
    private readonly List<string> _log;
    private readonly Process _process;
    private readonly StreamReader _reader;
    private readonly TcpClient _socket;
    private readonly StreamWriter _writer;
    /// <summary>
    /// Unique identifier for each message sent to Godot.
    /// Used to match responses to requests.
    /// </summary>
    private int _nextId;

    public string Log {
        get {
            lock (_log) return string.Join(Environment.NewLine, _log);
        }
    }

    private GodotClient(
        Process process,
        TcpClient socket,
        List<string> log
    ) {
        _process = process;
        _socket = socket;
        _reader = new StreamReader(socket.GetStream());
        _writer = new StreamWriter(socket.GetStream()) { AutoFlush = true };
        _log = log;
    }

    public async ValueTask DisposeAsync() {
        if (!_process.HasExited) {
            try {
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
                await SendAsync("shutdown", cancellationToken: timeout.Token);
                await _process.WaitForExitAsync(timeout.Token);
            } catch {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
        }

        try {
            _writer.Dispose();
        } catch (IOException) { }

        _reader.Dispose();
        _socket.Dispose();
        _process.Dispose();
    }

    public static async Task<GodotClient> StartAsync(
        string projectPath,
        string name,
        int chunk,
        CancellationToken cancellationToken,
        bool headless = true
    ) {
        string? executable = Environment.GetEnvironmentVariable("GODOT_MONO");
        if (string.IsNullOrWhiteSpace(executable)) {
            string windowsDefault = @"C:\Program Files (x86)\Godot\Godot_v4.6.1-stable_mono_win64_console.exe";
            executable = OperatingSystem.IsWindows() && File.Exists(windowsDefault) ? windowsDefault : "godot";
        }

        string? logFolderPath = Environment.GetEnvironmentVariable("GODOT_TEST_LOG_OUTPUT");
        if (string.IsNullOrWhiteSpace(logFolderPath)) {
            logFolderPath = Path.Combine(AppContext.BaseDirectory, "logs");
        }

        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        ProcessStartInfo start = new(executable) {
            WorkingDirectory = projectPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (headless) {
            start.ArgumentList.Add("--headless");
        }

        start.ArgumentList.Add("--path");
        start.ArgumentList.Add(projectPath);
        start.ArgumentList.Add("--log-file");
        start.ArgumentList.Add(Path.Combine(logFolderPath, $"{name}.log"));
        start.ArgumentList.Add("res://Testing/TestWorker.tscn");
        start.Environment["GODOT_TEST_PORT"] = port.ToString();
        start.Environment["GODOT_TEST_PLAYER_NAME"] = name;
        start.Environment["GODOT_TEST_CHUNK"] = chunk.ToString();
        List<string> log = new();
        Process process = new() { StartInfo = start, EnableRaisingEvents = true };

        void Capture(
            string? line
        ) {
            if (line == null) return;
            lock (log) {
                log.Add(line);
                if (log.Count > 200) log.RemoveAt(0);
            }
        }

        process.OutputDataReceived += (_, e) => Capture(e.Data);
        process.ErrorDataReceived += (_, e) => Capture(e.Data);
        bool started = false;
        try {
            if (!(started = process.Start())) throw new InvalidOperationException("Could not start Godot.");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            Task<TcpClient> accept = listener.AcceptTcpClientAsync(cancellationToken).AsTask();
            Task exited = process.WaitForExitAsync(cancellationToken);
            if (await Task.WhenAny(accept, exited) == exited) {
                await exited;
                throw new InvalidOperationException($"Godot exited with code {process.ExitCode} before connecting.");
            }

            return new GodotClient(process, await accept, log);
        } catch (Exception ex) {
            if (started && !process.HasExited) process.Kill(entireProcessTree: true);
            string output;
            lock (log) output = string.Join(Environment.NewLine, log);
            process.Dispose();
            throw new InvalidOperationException($"Failed to start Godot client {name}: {ex.Message}\n{output}", ex);
        }
    }

    public async Task<TestResponse> SendAsync(
        string command,
        string playerId = "",
        int x = 0,
        int y = 0,
        CancellationToken cancellationToken = default
    ) {
        TestRequest request = new() { Id = ++_nextId, Command = command, PlayerId = playerId, X = x, Y = y };
        try {
            await _writer.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), cancellationToken);
            string? line = await _reader.ReadLineAsync(cancellationToken);
            if (line == null) throw new EndOfStreamException("Godot closed its test control connection.");
            TestResponse response = JsonSerializer.Deserialize<TestResponse>(line) ??
                                    throw new InvalidOperationException("Empty Godot response.");
            if (response.Id != request.Id)
                throw new InvalidOperationException($"Expected response {request.Id}, got {response.Id}.");
            if (response.Error != null) throw new InvalidOperationException(response.Error);
            return response;
        } catch (Exception ex) {
            throw new InvalidOperationException($"Godot command '{command}' failed: {ex.Message}\n{Log}", ex);
        }
    }
}