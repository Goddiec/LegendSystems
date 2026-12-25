namespace LegendSystems.API.Services;

internal sealed record IntelligenceForecast(decimal[] Values, string Method, decimal MeanAbsoluteError, decimal? Wape, int Holdout);

internal static class IntelligenceForecasting
{
    internal static IntelligenceForecast Evaluate(IReadOnlyList<decimal> actual, int horizon)
    {
        if (actual.Count < 42 || horizon is < 1 or > 365)
            throw new ArgumentException("The forecast needs at least 42 complete daily observations and a supported horizon.");
        const int holdout = 14;
        decimal Average(int end) => Enumerable.Range(end - 28, 28).Select(index => actual[index]).Average();
        decimal Seasonal(int end) => actual[end - 7];
        var start = actual.Count - holdout;
        decimal Error(Func<int, decimal> predict) =>
            Enumerable.Range(start, holdout).Sum(index => Math.Abs(actual[index] - predict(index)));
        var meanError = Error(Average);
        var seasonalError = Error(Seasonal);
        var useSeasonal = seasonalError < meanError;
        var error = useSeasonal ? seasonalError : meanError;
        var denominator = Enumerable.Range(start, holdout).Sum(index => Math.Abs(actual[index]));
        var prediction = Enumerable.Range(0, horizon).Select(step =>
            useSeasonal ? actual[actual.Count - 7 + step % 7] : Average(actual.Count)).ToArray();
        return new(prediction, useSeasonal ? "Weekly seasonal naive" : "28-day moving average", error / holdout,
            denominator == 0 ? null : error * 100 / denominator, holdout);
    }
}
