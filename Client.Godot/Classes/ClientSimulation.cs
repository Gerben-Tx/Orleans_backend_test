using System;
using System.Threading.Tasks;
using Backend.SignalR.SharedContracts;
using Godot;

namespace Client.Godot.Classes;

public class ClientSimulation {
    /// <summary>
    /// Maximum number of simulation steps per frame.
    /// If needed, we can perform multiple simulation steps per frame
    /// (for example, when we accumulated multiple ticks due to a lagging process).
    /// </summary>
    private const int MaxSimulationStepsPerFrame = 5;

    /// <summary>
    /// The time between ticks in seconds. Should be fetched from the server.
    /// </summary>
    private readonly double _tickDurationSeconds;
    private readonly Action _tickHandler;

    /// <summary>
    /// Accumulates the time between frames and is decremented on each frame by the <see cref="_tickDurationSeconds"/>
    /// </summary>
    private double _accumulator;
    /// <summary>
    /// The offset between the server ticks and the client ticks. This is needed to make sure the client is always running in the future.
    /// This accounts for potentially laggy clients.
    /// </summary>
    private int _tickOffset = 10;
    public ulong Ticks { get; private set; }

    public ClientSimulation(
        ulong ticks,
        uint serverTicksPerSecond,
        Action tickHandler
    ) {
        _tickHandler = tickHandler; // TODO: Not sure how to design this yet, for now it is just 1 handler
        _tickDurationSeconds = 1.0 / serverTicksPerSecond;
        Ticks = ticks + (ulong)_tickOffset;

        // SynchronizeTicks(ticks);
    }

    public void _Process(
        double delta
    ) {
        double tickDurationSeconds = _tickDurationSeconds;

        if (tickDurationSeconds <= 0) {
            return;
        }

        // Prevent a pause / debugger break from accumulating
        // tons of simulation steps
        // NOTE: Not sure if 0.25 is a good value, need to test more
        delta = Math.Min(delta, 0.25);
        _accumulator += delta;

        // Handle each tick we've accumulated.
        // If everything is running perfectly, the steps should be 1
        // (meaning we have accumulated only 1 tick)
        int steps = 0;
        while (_accumulator >= tickDurationSeconds && steps < MaxSimulationStepsPerFrame) {
            // Subtract one tick from the accumulator
            _accumulator -= tickDurationSeconds;

            // Handle the tick
            HandleTick();

            // Increment counters
            steps++;

            // GD.Print($"Tick: {Ticks}, Step: {steps}");
        }
    }

    private void HandleTick(
        bool blockSynchronize = false
    ) {
        _tickHandler();
        Ticks++;

        // Synchronize the client tick with the server tick periodically.
        // This prevents the client from being out of sync with the server
        // and never catching up.
        // Do this every 20 seconds
        // if (_clientSimulation.Ticks % 100 == 0) {
        if (!blockSynchronize && Ticks % (20 / _tickDurationSeconds) == 0) {
            WorldInfoMessage worldInfoMessage = Task.Run(() => ServerCommunicator.Instance.HubProxy.GetWorldInfo())
                .GetAwaiter().GetResult();
            SynchronizeTicks(worldInfoMessage.CurrentTick);
        }
    }

    private void SynchronizeTicks(
        ulong ticks
    ) {
        GD.Print(
            $"Synchronizing ticks: current ticks:{Ticks}, target ticks:{ticks}, offset:{_tickOffset}, result:{ticks + (ulong)_tickOffset}");

        ulong catchupTicks = ticks + (ulong)_tickOffset;
        if (catchupTicks < Ticks) {
            // We are running too far ahead, so we need to dial back
            // No need to execute ticks, because we are already ahead
            Ticks = catchupTicks;
        } else {
            // We are running behind, so we need to catch up
            // Catchup by executing the ticks
            for (ulong i = Ticks; i < ticks + (ulong)_tickOffset; i++) {
                HandleTick(true); // Handle catchup ticks directly
            }
        }
    }

    public void UpdateTickOffset(
        int tickOffset,
        ulong serverTicks
    ) {
        _tickOffset = tickOffset;
        SynchronizeTicks(serverTicks);
    }
}