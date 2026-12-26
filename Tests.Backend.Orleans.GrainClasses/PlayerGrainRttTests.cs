using System.Diagnostics;
using Backend.Orleans.GrainClasses;

namespace Tests.Backend.Orleans.GrainClasses;

public class PlayerGrainRttTests {
    private double _jitterRef;
    private double _requiredLeadMillisecondsRef;

    [Theory]
    [InlineData(5, 3)]
    [InlineData(10, 4)]
    [InlineData(20, 5)]
    public void CalculateTickOffset_ShouldUseConfiguredTickRate(
        uint ticksPerSecond,
        int expectedOffset
    ) {
        double[] rttSamples = [150, 150, 150, 150, 150, 150, 150, 150, 150, 150];

        int tickOffset = PlayerGrain.CalculateTickOffset(
            rttSamples,
            ticksPerSecond,
            ref _jitterRef,
            ref _requiredLeadMillisecondsRef);

        Assert.Equal(expectedOffset, tickOffset);
    }

    [Fact]
    public void CalculateTickOffset_ShouldIgnoreInvalidSamplesAndZeroTickRate() {
        double[] invalidSamples = [double.NaN, double.PositiveInfinity, -1];

        Assert.Equal(
            0,
            PlayerGrain.CalculateTickOffset(invalidSamples, 5, ref _jitterRef, ref _requiredLeadMillisecondsRef));
        Assert.Equal(0, PlayerGrain.CalculateTickOffset([100], 0, ref _jitterRef, ref _requiredLeadMillisecondsRef));
    }

    [Fact]
    public void CalculateTickOffset_ShouldIncludeAverageDeviationAsJitter() {
        double[] rttSamples = [100, 100, 100, 100, 100, 100, 100, 100, 100, 300];

        int tickOffset = PlayerGrain.CalculateTickOffset(
            rttSamples,
            20,
            ref _jitterRef,
            ref _requiredLeadMillisecondsRef);

        Assert.Equal(7, tickOffset);
    }

    [Fact]
    public void CalculateTickOffset_ShouldUseSmoothedRttAndSafetyMargin() {
        double[] rttSamples = [100, 100, 100, 100, 100, 100, 100, 100, 100, 100];

        int tickOffset = PlayerGrain.CalculateTickOffset(
            rttSamples,
            5,
            ref _jitterRef,
            ref _requiredLeadMillisecondsRef);

        Assert.Equal(3, tickOffset);
    }

    [Fact]
    public void RttSample_ShouldMeasureMonotonicElapsedTimeAndRejectIncompleteOrReversedTimes() {
        long startTime = Stopwatch.GetTimestamp();
        RttSample completeSample = new(startTime, startTime + Stopwatch.Frequency / 10);

        Assert.InRange(completeSample.GetElapsedMilliseconds()!.Value, 99.9, 100.1);
        Assert.Null(new RttSample(startTime).GetElapsedMilliseconds());
        Assert.Null(new RttSample(startTime, startTime - 1).GetElapsedMilliseconds());
    }
}