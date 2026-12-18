using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using SWTORCombatParser.DataStructures;
using SWTORCombatParser.DataStructures.EncounterInfo;
using SWTORCombatParser.Model.Overlays;
using SWTORCombatParser.Model.Parsely;

namespace SWTORCombatParser_Test;

public class ParselyRatingsTests
{
    private static readonly JsonElement Catalog = JsonSerializer.Deserialize<JsonElement>("""
        {"operations-dummy":"Operations Training Dummy",
         "fp":{"hk-47":"HK-47","hk-47-fe":"HK-47","revan-foundry":"Revan"},
         "op":{"revan":"Revan","nefra":"Nefra","propagator-core":"Propagator Core XR-53"}}
        """);

    [TestCase("Open World", EncounterType.OpenWorld, "Operations Training Dummy", "6500000HP", "", "operations-dummy")]
    [TestCase("Open World", EncounterType.OpenWorld, "Unknown", "16", "Open World", null)]
    [TestCase("The Foundry", EncounterType.Flashpoint, "Revan", "4", "Veteran", "revan-foundry/hm")]
    [TestCase("Temple of Sacrifice", EncounterType.Operation, "Revan", "8", "Veteran", "revan/hm")]
    [TestCase("The False Emperor", EncounterType.Flashpoint, "HK-47", "4", "Master", "hk-47-fe/mm")]
    [TestCase("Somewhere else", EncounterType.Flashpoint, "HK-47", "4", "Master", null)]
    [TestCase("The Dread Fortress", EncounterType.Operation, "Nefra, Who Bars the Way", "16", "Master", "nefra/mm/16")]
    [TestCase("Propagator Core", EncounterType.Lair, "Propagator Core XR-53", "8", "Story", "propagator-core/sm")]
    [TestCase("The Dread Fortress", EncounterType.Operation, "Missing boss", "8", "Veteran", null)]
    [TestCase("Temple of Sacrifice", EncounterType.Operation, "Revan", "8", "", null)]
    public void ResolvesCombatInTheCorrectCatalog(string area, EncounterType type, string boss, string size,
        string difficulty, string expected)
    {
        var combat = new Combat
        {
            ParentEncounter = new EncounterInfo { Name = area, EncounterType = type },
            EncounterBossDifficultyParts = (boss, size, difficulty)
        };
        Assert.That(ParselyEncounter.FromCombat(combat)?.RatingPath(Catalog), Is.EqualTo(expected));
    }

    [Test]
    public void RanksTiesAndFractionalBoundariesInBothDirections()
    {
        var ascending = Enumerable.Range(0, 100).Select(i => i + 0.25).ToArray();
        var descending = ascending.Reverse().ToArray();
        descending[1] = descending[0];
        var groups = new Dictionary<string, double[]> { ["advanced-prototype"] = descending, ["tactics"] = descending };
        var ratings = ParselyRatings.Parse(JsonSerializer.SerializeToElement(new
        {
            dps = groups, dtps = new { all = ascending }, apm = new { all = ascending },
            hps = new { all = new[] { 5 } }
        }));
        var dps = ratings.For(OverlayType.DPS, "Advanced Prototype");
        Assert.That(dps.Top, Is.EqualTo(99.25));
        Assert.That(dps.Rank(99.25), Is.EqualTo(100));
        Assert.That(dps.Rank(99.24), Is.EqualTo(98));
        Assert.That(dps.Rank(0.24), Is.Zero);
        Assert.That(dps.Rank(double.NaN), Is.Null);
        Assert.That(ratings.For(OverlayType.DPS, "Tactics").Top, Is.EqualTo(dps.Top));
        Assert.That(ratings.For(OverlayType.DPS, "all"), Is.Null);
        var dtps = ratings.For(OverlayType.DamageTaken, "all");
        Assert.That(dtps.Top, Is.EqualTo(0.25));
        Assert.That(dtps.Rank(0), Is.EqualTo(100));
        Assert.That(dtps.Rank(98.5), Is.EqualTo(1));
        Assert.That(dtps.Rank(100), Is.Zero);
        Assert.That(ratings.For(OverlayType.APM, "all"), Is.Null);
        Assert.That(ratings.For(OverlayType.HPS, "all"), Is.Null);
        Assert.That(ratings.For(OverlayType.Mitigation, "all"), Is.Null);
    }

    [Test]
    public void PairedDisciplineKeysBothResolveToTheSamePercentileTable()
    {
        var combined = Enumerable.Range(1, 100).Reverse().ToArray();
        var all = combined.Select(value => value * 2).ToArray();
        var ratings = ParselyRatings.Parse(JsonSerializer.SerializeToElement(new
        {
            dps = new Dictionary<string, int[]>
            {
                ["advanced-prototype,tactics"] = combined,
                ["all"] = all
            },
            ttk = new { all },
            _meta = new { counts = new { all = 300 } }
        }));

        var advancedPrototype = ratings.For(OverlayType.DPS, "Advanced Prototype");
        var tactics = ratings.For(OverlayType.DPS, "Tactics");
        Assert.That(advancedPrototype.Top, Is.EqualTo(100));
        Assert.That(tactics.Rank(75), Is.EqualTo(75));
        Assert.That(tactics, Is.SameAs(advancedPrototype));
        Assert.That(ratings.For(OverlayType.DPS, "all").Top, Is.EqualTo(200));
        Assert.That(ratings.For(OverlayType.DPS, "Arsenal"), Is.Null);
    }

    [Test]
    public async Task OverlaysShareOneRequestAndAnUnavailableBossDoesNotReuseAnotherBoss()
    {
        var handler = new RatingsHandler();
        using var http = new HttpClient(handler);
        var client = new ParselyRatingsClient(http);
        var encounter = new ParselyEncounter("op", "Temple of Sacrifice", "Revan", "hm", true);
        var first = client.GetAsync(encounter);
        Assert.That(client.GetAsync(encounter), Is.SameAs(first));
        handler.Release.SetResult();
        var ratings = await first;
        Assert.That(ratings.For(OverlayType.DPS, "all").Rank(65), Is.EqualTo(65));
        Assert.That(ratings.For(OverlayType.DPS, "Watchman").Rank(65), Is.EqualTo(65));
        Assert.That(await client.GetAsync(encounter with { Mode = "sm" }), Is.Null);
        Assert.That(await client.GetAsync(encounter), Is.SameAs(ratings));
        Assert.That(handler.Paths, Is.EqualTo(new[] { "/api/names", "/api/rating/revan/hm/16", "/api/rating/revan/sm/16" }));
    }

    private sealed class RatingsHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<string> Paths = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri.AbsolutePath;
            Paths.Add(path);
            await Release.Task.WaitAsync(token);
            return path switch
            {
                "/api/names" => new(HttpStatusCode.OK) { Content = JsonContent.Create(Catalog) },
                "/api/rating/revan/hm/16" => new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        dps = new Dictionary<string, IEnumerable<int>>
                        {
                            ["all"] = Enumerable.Range(1, 100).Reverse(),
                            ["annihilation,watchman"] = Enumerable.Range(1, 100).Reverse()
                        }
                    })
                },
                _ => new(HttpStatusCode.NotFound)
            };
        }
    }
}
