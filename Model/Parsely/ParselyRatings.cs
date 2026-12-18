using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SWTORCombatParser.Model.Overlays;
using SWTORCombatParser.Utilities;

namespace SWTORCombatParser.Model.Parsely;

internal sealed class ParselyThresholds(double[] values, bool lowerIsBetter)
{
    public double Top => values[0];

    public int? Rank(double value)
    {
        if (!double.IsFinite(value)) return null;
        for (var i = 0; i < values.Length; i++)
            if (lowerIsBetter ? value <= values[i] : value >= values[i])
                return 100 - i;
        return 0;
    }
}

internal sealed class ParselyRatings
{
    private readonly Dictionary<(OverlayType, string), ParselyThresholds> _thresholds = new();
    // Only compare metrics with a corresponding combat overlay and matching units.
    private static readonly Dictionary<OverlayType, string> Metrics = new()
    {
        [OverlayType.DPS] = "dps", [OverlayType.FocusDPS] = "boss_dps",
        [OverlayType.HPS] = "hps", [OverlayType.EHPS] = "ehps",
        [OverlayType.DamageTaken] = "dtps", [OverlayType.APM] = "apm"
    };

    public static bool Supports(OverlayType type) => Metrics.ContainsKey(type);

    public ParselyThresholds? For(OverlayType type, string? discipline) =>
        discipline == null ? null : _thresholds.GetValueOrDefault((type, discipline.ToLowerInvariant().Replace(' ', '-')));

    internal static ParselyRatings? Parse(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return null;
        var result = new ParselyRatings();
        foreach (var (type, metric) in Metrics)
        {
            if (!json.TryGetProperty(metric, out var groups) || groups.ValueKind != JsonValueKind.Object) continue;
            var lowerIsBetter = type == OverlayType.DamageTaken;
            foreach (var group in groups.EnumerateObject())
            {
                if (group.Value.ValueKind != JsonValueKind.Array || group.Value.GetArrayLength() != 100) continue;
                var values = new double[100];
                int i = 0;
                foreach (var threshold in group.Value.EnumerateArray())
                {
                    if (threshold.ValueKind != JsonValueKind.Number || !threshold.TryGetDouble(out var value) ||
                        !double.IsFinite(value) || (i > 0 && (lowerIsBetter ? value < values[i - 1] : value > values[i - 1]))) break;
                    values[i++] = value;
                }
                if (i != values.Length) continue;

                var thresholds = new ParselyThresholds(values, lowerIsBetter);
                // Parsely shares a table between mirror disciplines using a comma-separated key.
                if (!group.Name.Contains(','))
                {
                    result._thresholds[(type, group.Name)] = thresholds;
                    continue;
                }

                foreach (var discipline in group.Name.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    result._thresholds.TryAdd((type, discipline), thresholds);
            }
        }
        return result._thresholds.Count == 0 ? null : result;
    }
}

internal sealed class ParselyRatingsClient(HttpClient http)
{
    public static ParselyRatingsClient Shared { get; } = new(OfflineHttpHandler.CreateClient(
        new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }));
    private const string BaseUrl = "https://parsely.io/api/";
    private readonly object _gate = new();
    private readonly Dictionary<ParselyEncounter, Cached<ParselyRatings?>> _ratings = new();
    private Cached<JsonElement?>? _names;

    private sealed record Cached<T>(Task<T> Request, DateTime Created)
    {
        public bool IsFresh(TimeSpan lifetime) => !Request.IsCompleted ||
            DateTime.UtcNow - Created < (Request.IsCompletedSuccessfully && Request.Result != null ? lifetime : TimeSpan.FromSeconds(30));
    }

    public Task<ParselyRatings?> GetAsync(ParselyEncounter encounter)
    {
        lock (_gate)
        {
            if (_ratings.TryGetValue(encounter, out var cached) && cached.IsFresh(TimeSpan.FromMinutes(10)))
                return cached.Request;
            if (_names == null || !_names.IsFresh(TimeSpan.FromHours(12)))
                _names = new(GetCatalogAsync(), DateTime.UtcNow);
            if (_ratings.Count >= 16)
                _ratings.Remove(_ratings.MinBy(item => item.Value.Created).Key);
            var request = LoadAsync(encounter, _names.Request);
            _ratings[encounter] = new(request, DateTime.UtcNow);
            return request;
        }
    }

    private async Task<JsonElement?> GetCatalogAsync()
    {
        var catalog = await GetJsonAsync("names").ConfigureAwait(false);
        return catalog is { ValueKind: JsonValueKind.Object } names &&
            (names.TryGetProperty("op", out _) || names.TryGetProperty("fp", out _) || names.TryGetProperty("operations-dummy", out _))
            ? names : null;
    }

    private async Task<ParselyRatings?> LoadAsync(ParselyEncounter encounter, Task<JsonElement?> names)
    {
        var catalog = await names.ConfigureAwait(false);
        if (catalog?.ValueKind != JsonValueKind.Object) return null;
        var path = encounter.RatingPath(catalog.Value);
        if (path == null) return null;
        var ratings = await GetJsonAsync("rating/" + path).ConfigureAwait(false);
        return ratings == null ? null : ParselyRatings.Parse(ratings.Value);
    }

    private async Task<JsonElement?> GetJsonAsync(string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            return await http.GetFromJsonAsync<JsonElement?>(BaseUrl + path, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
