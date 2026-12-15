using System.Diagnostics;

namespace Backend.Orleans.GrainClasses;

/// <summary>
/// An RTT sample is a Round Trip Time sample.
/// It is used to track the round trip time of a ping which helps us calculate the tick offset a client needs to apply to its clock.
/// </summary>
internal class RttSample {
    public long StartTime { get; }
    public long? EndTime { get; set; }

    public RttSample(
        long startTime,
        long? endTime = null
    ) {
        StartTime = startTime;
        EndTime = endTime;
    }

    public double? GetElapsedMilliseconds() {
        if (EndTime == null || EndTime < StartTime) {
            return null;
        }

        return Stopwatch.GetElapsedTime(StartTime, EndTime.Value).TotalMilliseconds;
    }
}