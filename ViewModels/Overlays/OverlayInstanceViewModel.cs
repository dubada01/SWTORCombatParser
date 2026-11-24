//using MoreLinq;
using SWTORCombatParser.DataStructures;
using SWTORCombatParser.Model.CloudRaiding;
using SWTORCombatParser.Model.LogParsing;
using SWTORCombatParser.Model.Overlays;
using SWTORCombatParser.Model.Parsely;
using SWTORCombatParser.Utilities;
using SWTORCombatParser.ViewModels.Combat_Monitoring;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ReactiveUI;
using SWTORCombatParser.Views;
using SWTORCombatParser.Views.Overlay;

namespace SWTORCombatParser.ViewModels.Overlays
{
    public class OverlayInstanceViewModel : BaseOverlayViewModel
    {
        public override bool SupportsPresentation => true;
        private readonly object _refreshLock = new();
        private LeaderboardType _leaderboardType;
        private Combat? _displayedCombat;
        private Task<ParselyRatings?>? _ratingsRequest;
        private double sizeScalar = 1d;
        private string metricTotal;
        public override bool ShouldBeVisible => true;

        public string LeaderboardSourceName => _leaderboardType.UsesParsely() ? "Parsely" : "Orbs";

        public bool UsingLeaderboard
        {
            get => _usingLeaderboard;
            set => this.RaiseAndSetIfChanged(ref _usingLeaderboard, value);
        }

        public double SizeScalar
        {
            get => sizeScalar; set
            {
                this.RaiseAndSetIfChanged(ref sizeScalar, value);
                foreach (var bar in _metricBarsDict)
                {
                    bar.Value.SizeScalar = sizeScalar;
                }
            }
        }
        public ConcurrentDictionary<(string, bool), OverlayMetricInfo> _metricBarsDict { get; set; } = new ConcurrentDictionary<(string, bool), OverlayMetricInfo>();

        public ObservableCollection<OverlayMetricInfo> MetricBars
        {
            get => _metricBars;
            set => this.RaiseAndSetIfChanged(ref _metricBars, value);
        }

        public OverlayType CreatedType { get; set; }

        public OverlayType Type
        {
            get => _type;
            set => this.RaiseAndSetIfChanged(ref _type, value);
        }

        public OverlayType SecondaryType { get; set; }
        public string MetricTotal
        {
            get => metricTotal == "0" ? "" : metricTotal; set
            {
                this.RaiseAndSetIfChanged(ref metricTotal, value);
            }
        }
        private LeaderboardEntryType? OrbsMetric => Type switch
        {
            OverlayType.DPS => LeaderboardEntryType.Damage,
            OverlayType.FocusDPS => LeaderboardEntryType.FocusDPS,
            OverlayType.HPS => LeaderboardEntryType.Healing,
            OverlayType.EHPS => LeaderboardEntryType.EffectiveHealing,
            OverlayType.ShieldAbsorb when SecondaryType == OverlayType.DamageAvoided => LeaderboardEntryType.Mitigation,
            _ => null
        };
        public bool HasLeaderboard => UsingLeaderboard && (_leaderboardType.UsesParsely() ? ParselyRatings.Supports(Type) : OrbsMetric.HasValue);
        public GridLength TotalRowHeight => new GridLength(20);
        public double TotalFontSize => Math.Max(9, 12 * SizeScalar);
        public bool AddSecondaryToValue { get; set; } = false;
        public bool FlipSecondaryAndPrimaryBars { get; set; } = false;
        public event Action<OverlayInstanceViewModel> OverlayClosed = delegate { };
        public void OverlayClosing()
        {
            Dispose();
            OverlayClosed(this);
        }
        private void Dispose()
        {
            UnsubscribeFromLogEvents();
            CombatLogStreamer.CombatStarted -= Reset;
            CombatSelectionMonitor.OnInProgressCombatSelected -= UpdateMetrics;
            CombatSelectionMonitor.PhaseSelected -= UpdateMetrics;
            Leaderboards.LeaderboardStandingsAvailable -= UpdateStandings;
            Leaderboards.TopLeaderboardEntriesAvailable -= UpdateTopEntries;
            Leaderboards.LeaderboardTypeChanged -= UpdateLeaderboardType;
            MetricColorLoader.OnOverlayTypeColorUpdated -= UpdateColor;
            _updateSub.Dispose();
            lock (_refreshLock)
            {
                _displayedCombat = null;
                _ratingsRequest = null;
            }
        }
        public OverlayInstanceViewModel(OverlayType type) : base(type.ToString())
        {
            SettingsType = OverlaySettingsType.Character;
            Dispatcher.UIThread.Invoke(() =>
            {
                MainContent = new InfoOverlay(this);
            });

            CloseRequested += OverlayClosing;
            CreatedType = type;
            Type = type;
            if (type == OverlayType.EHPS)
            {
                SecondaryType = OverlayType.ProvidedAbsorb;
                AddSecondaryToValue = true;
            }
            if (type == OverlayType.HPS)
            {
                SecondaryType = OverlayType.ProvidedAbsorb;
                AddSecondaryToValue = true;
            }
            if (type == OverlayType.DPS)
            {
                SecondaryType = OverlayType.FocusDPS;
                AddSecondaryToValue = true;
            }
            if (type == OverlayType.DamageTaken)
            {
                SecondaryType = OverlayType.Mitigation;
                FlipSecondaryAndPrimaryBars = true;
            }
            if (type == OverlayType.Mitigation)
            {
                Type = OverlayType.ShieldAbsorb;
                SecondaryType = OverlayType.DamageAvoided;
                AddSecondaryToValue = true;
            }
            if (type == OverlayType.ShieldAbsorb)
            {
                SecondaryType = OverlayType.DamageAvoided;
                AddSecondaryToValue = true;
            }
            CombatLogStreamer.CombatStarted += Reset;
            CombatSelectionMonitor.OnInProgressCombatSelected += UpdateMetrics;
            _updateSub = Observable.FromEvent<Combat>(manager => CombatSelectionMonitor.CombatSelected += manager,
    manager => CombatSelectionMonitor.CombatSelected -= manager).Subscribe(DisplayFinalMetrics);
            CombatSelectionMonitor.PhaseSelected += UpdateMetrics;
            Leaderboards.LeaderboardStandingsAvailable += UpdateStandings;
            Leaderboards.TopLeaderboardEntriesAvailable += UpdateTopEntries;
            Leaderboards.LeaderboardTypeChanged += UpdateLeaderboardType;
            MetricColorLoader.OnOverlayTypeColorUpdated += UpdateColor;
            UpdateLeaderboardType(LeaderboardSettings.ReadLeaderboardSettings());
            this.WhenAnyValue(x => x.SizeScalar).Subscribe(_ => this.RaisePropertyChanged(nameof(TotalFontSize)));
        }


        private void UpdateColor(OverlayType type)
        {
            if (type == Type)
                this.RaisePropertyChanged(nameof(Type));
            if(type == SecondaryType)
                this.RaisePropertyChanged(nameof(SecondaryType));
        }
        private IDisposable _updateSub;
        private bool _usingLeaderboard;
        private ObservableCollection<OverlayMetricInfo> _metricBars = new ObservableCollection<OverlayMetricInfo>();
        private OverlayType _type;

        private void UpdateLeaderboardType(LeaderboardType obj)
        {
            lock (_refreshLock)
            {
                _leaderboardType = obj;
                UsingLeaderboard = obj != LeaderboardType.Off;
                this.RaisePropertyChanged(nameof(LeaderboardSourceName));
                this.RaisePropertyChanged(nameof(HasLeaderboard));
                _ratingsRequest = null;
                ClearLeaderboardValues();
                if (_displayedCombat != null) RefreshParselyRatings(_displayedCombat);
            }
        }

        private void ClearLeaderboardValues()
        {
            foreach (var bar in _metricBarsDict.Values)
            {
                bar.LeaderboardRank = "";
                bar.RankIsPersonalRecord = false;
            }
            RemoveTopBar();
        }

        private void RemoveTopBar()
        {
            var removed = false;
            foreach (var key in _metricBarsDict.Keys.Where(key => key.Item2))
                removed |= _metricBarsDict.TryRemove(key, out _);
            if (removed) OrderMetricBars();
        }

        private void UpdateTopEntries(Dictionary<LeaderboardEntryType, (string, double)> obj)
        {
            lock (_refreshLock)
            {
                if (_leaderboardType.UsesParsely() || !UsingLeaderboard) return;
                if (OrbsMetric is { } metric && obj.TryGetValue(metric, out var top) && top.Item1 != null)
                    AddLeaderboardBar(top.Item1, top.Item2);
                else RemoveTopBar();
            }
        }

        private void UpdateStandings(Dictionary<Entity, ConcurrentDictionary<LeaderboardEntryType, (double, bool)>> obj)
        {
            lock (_refreshLock)
            {
                if (_leaderboardType.UsesParsely() || !UsingLeaderboard) return;
                AddLeaderboardStandings(obj);
            }
        }

        internal void RoleChanged(string role)
        {
            SetRole(role);
        }

        public void Reset()
        {
            lock (_refreshLock)
            {
                _displayedCombat = null;
                _ratingsRequest = null;
                ResetMetrics();
                MetricBars = new();
            }
        }
        public void Refresh(Combat comb)
        {
            if (comb == null)
                return;
            DisplayFinalMetrics(comb);
            Leaderboards.UpdateOverlaysWithNewLeaderboard(comb, false);
        }
        public void LockOverlays()
        {
            OverlaysMoveable = false;
        }
        public void UnlockOverlays()
        {
            OverlaysMoveable = true;
        }
        private void AddLeaderboardBar(string characterName, double value)
        {
            if (_metricBarsDict.TryGetValue((characterName, true), out var existing) && existing.Value == value)
                return;
            foreach (var key in _metricBarsDict.Keys.Where(key => key.Item2))
                _metricBarsDict.TryRemove(key, out _);
            var metricbar = new OverlayMetricInfo
            {
                Type = Type,
                Player = new Entity { Name = characterName },
                Value = value,
                IsLeaderboardValue = true,
                RelativeLength = 1,
                SizeScalar = SizeScalar,
                MedalIconPath = new Bitmap(AssetLoader.Open(new Uri("avares://Orbs/resources/crownIcon.png")))
            };
            _metricBarsDict.TryAdd((characterName, true), metricbar);
            OrderMetricBars();
        }
        private void AddLeaderboardStanding(OverlayMetricInfo metricToUpdate, ConcurrentDictionary<LeaderboardEntryType, (double, bool)> standings)
        {
            var leaderboardRanking = OrbsMetric is { } metric && standings.TryGetValue(metric, out var rank) ? rank : (double.NaN, false);
            metricToUpdate.LeaderboardRank = double.IsNaN(leaderboardRanking.Item1) ? "" : leaderboardRanking.Item1.ToString();
            metricToUpdate.RankIsPersonalRecord = leaderboardRanking.Item2;
        }
        private void DisplayFinalMetrics(Combat combat)
            => UpdateMetrics(combat, reset: true);

        private void UpdateMetrics(Combat combat) => UpdateMetrics(combat, reset: false);

        private void UpdateMetrics(Combat combat, bool reset)
        {
            lock (_refreshLock)
            {
                if (reset) ResetMetrics();
                _displayedCombat = combat;
                UpdateMetricBars(combat);
                RefreshParselyRatings(combat);
            }
        }
        private void UpdateMetricBars(Combat combat)
        {
            RefreshBarViews(combat);
            double sum = _metricBarsDict.Where(b => !b.Key.Item2).Sum(b => b.Value.Value);
            if (CreatedType == OverlayType.DPS || CreatedType == OverlayType.EHPS || CreatedType == OverlayType.Mitigation)
                sum = _metricBarsDict.Where(b => !b.Key.Item2).Sum(b => b.Value.Value + b.Value.SecondaryValue);
            if (CreatedType == OverlayType.DamageTaken)
                sum = _metricBarsDict.Where(b => !b.Key.Item2).Sum(b => b.Value.Value);

            MetricTotal = sum.ToString("N0");
        }

        private void RefreshParselyRatings(Combat combat)
        {
            if (!_leaderboardType.UsesParsely() || !HasLeaderboard) return;
            var encounter = ParselyEncounter.FromCombat(combat);
            var request = encounter == null ? null : ParselyRatingsClient.Shared.GetAsync(encounter);
            if (_ratingsRequest != request)
            {
                _ratingsRequest = request;
                if (request?.IsCompletedSuccessfully != true) ClearLeaderboardValues();
                if (request != null && !request.IsCompletedSuccessfully)
                {
                    _ = ApplyRatingsWhenReady(request);
                    return;
                }
            }
            if (request?.IsCompletedSuccessfully == true) ApplyParselyRatings(request.Result, combat);
        }

        private async Task ApplyRatingsWhenReady(Task<ParselyRatings?> request)
        {
            var ratings = await request.ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                lock (_refreshLock)
                {
                    if (_ratingsRequest == request && _displayedCombat != null)
                        ApplyParselyRatings(ratings, _displayedCombat);
                }
            });
        }

        private void ApplyParselyRatings(ParselyRatings? ratings, Combat combat)
        {
            string? Group(Entity? player)
            {
                if (_leaderboardType == LeaderboardType.ParselyAllDisciplines) return "all";
                if (player == null) return null;
                return combat.CharacterClases.GetValueOrDefault(player)?.Discipline ??
                    CombatLogStateBuilder.CurrentState.GetCharacterClassAtTime(player, combat.StartTime)?.Discipline;
            }

            foreach (var (key, bar) in _metricBarsDict)
            {
                if (key.Item2) continue;
                var thresholds = bar.Player.IsCharacter ? ratings?.For(Type, Group(bar.Player)) : null;
                bar.LeaderboardRank = thresholds?.Rank(bar.TrueValue)?.ToString() ?? "";
            }
            var topGroup = Group(combat.LocalPlayer);
            var top = ratings?.For(Type, topGroup);
            if (top == null) RemoveTopBar();
            else AddLeaderboardBar(topGroup == "all" ? "Parsely 100th" : $"Parsely 100th · {topGroup}", top.Top);
        }
        private void RefreshBarViews(Combat combatToDisplay)
        {
            OverlayMetricInfo metricToUpdate;
            
            foreach (var participant in combatToDisplay.CharacterParticipants.Values)
            {
                var swtorClass =
                    CombatLogStateBuilder.CurrentState.GetCharacterClassAtTime(participant, combatToDisplay.StartTime);
                if (_metricBarsDict.Where(b => !b.Key.Item2).Any(m => m.Key.Item1 == participant.Name))
                {
                    metricToUpdate = _metricBarsDict.FirstOrDefault(mb => mb.Key.Item1 == participant.Name && !mb.Key.Item2).Value;
                    if (metricToUpdate == null)
                        continue;
                }
                else
                {
                    metricToUpdate = new OverlayMetricInfo() { ClassIcon =  IconFactory.GetClassIcon(swtorClass.Discipline),Player = participant, Type = Type, AddSecondayToValue = AddSecondaryToValue, FlipSecondaryAndPrimaryBars = FlipSecondaryAndPrimaryBars, SizeScalar = SizeScalar };
                    _metricBarsDict.TryAdd((participant.Name, false), metricToUpdate);
                }
                var primaryType = Type;
                var secondaryType = SecondaryType;

                UpdateMetric(primaryType, metricToUpdate, combatToDisplay, participant);
                if (SecondaryType != OverlayType.None)
                {
                    UpdateSecondary(secondaryType, metricToUpdate, combatToDisplay, participant);
                }
            }
            OrderMetricBars();
        }
        private void OrderMetricBars()
        {
            var bars = _metricBarsDict.Values;
            if (bars.Count == 0)
            {
                if (MetricBars.Count > 0) MetricBars = new();
                return;
            }
            try
            {
                var maxValue = bars.Max(bar => bar.OrderingValue);
                foreach (var bar in bars)
                    bar.RelativeLength = maxValue > 0 ? bar.OrderingValue / maxValue : 0;

                MetricBars = new ObservableCollection<OverlayMetricInfo>(bars
                    .OrderByDescending(bar => _leaderboardType.UsesParsely() && bar.IsLeaderboardValue)
                    .ThenByDescending(bar => bar.TrueValue));
            }
            catch (Exception ex)
            {
                Logging.LogError("Failed to order overlay metrics: " + ex.Message);
            }

        }
        private void AddLeaderboardStandings(Dictionary<Entity, ConcurrentDictionary<LeaderboardEntryType, (double, bool)>> leaderboardInfo)
        {
            foreach (var metricBar in _metricBarsDict)
            {
                metricBar.Value.LeaderboardRank = "";
                metricBar.Value.RankIsPersonalRecord = false;
                var participant = metricBar.Value.Player;
                if (leaderboardInfo.Count == 0)
                    continue;
                if (HasLeaderboard && leaderboardInfo.ContainsKey(participant) && leaderboardInfo[participant] != null)
                {
                    AddLeaderboardStanding(metricBar.Value, leaderboardInfo[participant]);
                }
            }
        }
        private void ResetMetrics()
        {
            _metricBarsDict = new ConcurrentDictionary<(string, bool), OverlayMetricInfo>();
        }
        private void UpdateSecondary(OverlayType type, OverlayMetricInfo metric, Combat combat, Entity participant)
        {
            double value = MetricGetter.GetValueForMetric(type, combat, participant);
            metric.SecondaryType = type;
            metric.SecondaryValue = value;
        }
        private void UpdateMetric(OverlayType type, OverlayMetricInfo metricToUpdate, Combat obj, Entity participant)
        {
            var originalType = type;
            if (type == OverlayType.DPS)
                type = OverlayType.FluffDPS;
            if(type == OverlayType.EHPS)
                type = OverlayType.EHPSNoShielding;
            var value = MetricGetter.GetValueForMetric(type, obj, participant);
            metricToUpdate.Value = value;
            metricToUpdate.Type = originalType;
        }
    }
}
