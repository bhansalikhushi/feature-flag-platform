using System.Diagnostics.Metrics;

namespace FeatureFlags.Api.Observability;

/// <summary>Application metrics. Tags are deliberately low-cardinality: no flag keys, user ids or organization ids.</summary>
public class Telemetry
{
    public const string MeterName = "FeatureFlags";

    private readonly Counter<long> _evaluations;
    private readonly Counter<long> _cacheLookups;

    public Telemetry(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _evaluations = meter.CreateCounter<long>("ff.evaluations", description: "Flag evaluations served.");
        _cacheLookups = meter.CreateCounter<long>("ff.cache.lookups", description: "Redis cache lookups.");
    }

    public void Evaluated(bool value, string reason) =>
        _evaluations.Add(1, new("value", value), new("reason", reason));

    /// <param name="kind">"flag" or "apikey".</param>
    /// <param name="result">"hit", "miss" or "error".</param>
    public void CacheLookup(string kind, string result) =>
        _cacheLookups.Add(1, new("kind", kind), new("result", result));
}
