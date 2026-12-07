namespace Backend.Orleans.SharedContracts;

public interface IMetrics {
    public void IncrementTickOffsetCounter(
        int value,
        string playerId
    );

    public void IncrementJitterCounter(
        double value,
        string playerId
    );

    public void IncrementRequiredLeadMillisecondsCounter(
        double value,
        string playerId
    );

    public void IncrementRttSampleDuration(
        double getElapsedMilliseconds,
        string playerId
    );
}