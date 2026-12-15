using System.Diagnostics.Metrics;
using Backend.Orleans.SharedContracts;

namespace Backend.Orleans.Silo;

public class Metrics : IMetrics {
    public const string MeterName = "Backend.Orleans.Silo";
    private readonly Counter<double> _jitterCounter;
    private readonly Counter<double> _requiredLeadMillisecondsCounter;
    private readonly Counter<double> _rttSampleDurationCounter;
    private readonly Counter<int> _tickOffsetCounter;

    public Metrics(
        IMeterFactory meterFactory
    ) {
        Meter meter = meterFactory.Create(MeterName);
        _tickOffsetCounter = meter.CreateCounter<int>(
            $"{MeterName}.tick_offset",
            description: "Cumulative sum of calculated client tick offsets");
        _jitterCounter = meter.CreateCounter<double>(
            $"{MeterName}.jitter",
            description: "Cumulative sum of measured RTT variation used when calculating client tick synchronization");
        _requiredLeadMillisecondsCounter = meter.CreateCounter<double>(
            $"{MeterName}.required_lead_milliseconds",
            description:
            "Cumulative sum of the safety lead time, in milliseconds, calculated for client tick synchronization");
        _rttSampleDurationCounter = meter.CreateCounter<double>(
            $"{MeterName}.rtt_sample_duration",
            description:
            "Cumulative sum of the RTT sample duration, in milliseconds. Each sample represents one ping round trip, including synthetic `10,000 ms` samples for timed-out pings");
    }

    public void IncrementTickOffsetCounter(
        int value,
        string playerId
    ) {
        _tickOffsetCounter.Add(value, new KeyValuePair<string, object?>("player.id", playerId));
    }

    public void IncrementJitterCounter(
        double value,
        string playerId
    ) {
        _jitterCounter.Add(value, new KeyValuePair<string, object?>("player.id", playerId));
    }

    public void IncrementRequiredLeadMillisecondsCounter(
        double value,
        string playerId
    ) {
        _requiredLeadMillisecondsCounter.Add(value, new KeyValuePair<string, object?>("player.id", playerId));
    }

    public void IncrementRttSampleDuration(
        double getElapsedMilliseconds,
        string playerId
    ) {
        _rttSampleDurationCounter.Add(getElapsedMilliseconds, new KeyValuePair<string, object?>("player.id", playerId));
    }
}