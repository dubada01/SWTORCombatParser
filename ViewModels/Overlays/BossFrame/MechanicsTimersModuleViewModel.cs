using SWTORCombatParser.DataStructures;
using SWTORCombatParser.Model.Timers;
using SWTORCombatParser.ViewModels.Timers;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using ReactiveUI;

namespace SWTORCombatParser.ViewModels.Overlays.BossFrame
{
    public class MechanicsTimersModuleViewModel : ReactiveObject
    {
        private EntityInfo _bossInfo;
        private bool isActive = true;
        private object timerLock = new object();
        private double _currentScale;
        public ObservableCollection<TimerInstanceViewModel> UpcomingMechanics { get; } = new();
        public ObservableCollection<TimerInstanceViewModel> Shields { get; } = new();

        public MechanicsTimersModuleViewModel(EntityInfo bossInfo, double scale)
        {
            _currentScale = scale;
            _bossInfo = bossInfo;
            TimerController.TimerTriggered += OnNewTimer;
            TimerController.TimerExpired += RemoveTimer;
        }

        public void SetScale(double scale)
        {
            _currentScale = scale;
            Dispatcher.UIThread.Invoke(() =>
            {
                foreach (var timer in Shields)
                {
                    timer.Scale = scale;
                }
            });
        }
        private void OnNewTimer(TimerInstanceViewModel obj, Action<TimerInstanceViewModel> callback)
        {
            if (!isActive)
                return;

            if (obj.SourceTimer.IsMechanic && (obj.SourceTimer.TriggerType == TimerKeyType.EntityHP || obj.SourceTimer.TriggerType == TimerKeyType.AbsorbShield) && !obj.SourceTimer.IsSubTimer && _bossInfo.Entity.Id == obj.TargetId)
            {
                Dispatcher.UIThread.Invoke(() =>
                {
                    if (obj.SourceTimer.TriggerType == TimerKeyType.AbsorbShield)
                    {
                        obj.Scale = _currentScale;
                        Shields.Add(obj);
                        return;
                    }
                    var index = UpcomingMechanics.TakeWhile(t => t.SourceTimer.HPPercentage >= obj.SourceTimer.HPPercentage).Count();
                    UpcomingMechanics.Insert(index, obj);
                });
            }
            callback(obj);

        }

        private void RemoveTimer(TimerInstanceViewModel obj, Action<TimerInstanceViewModel> callback)
        {

            Dispatcher.UIThread.Invoke(() =>
            {
                UpcomingMechanics.Remove(obj);
                Shields.Remove(obj);
            });
            callback(obj);

        }
    }
}
