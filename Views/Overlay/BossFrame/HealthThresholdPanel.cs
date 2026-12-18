using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using SWTORCombatParser.ViewModels.Timers;

namespace SWTORCombatParser.Views.Overlay.BossFrame;

public sealed class HealthThresholdPanel : Panel
{
    private const double TickHeight = 6;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0;
        foreach (var child in Children)
        {
            child.Measure(availableSize);
            width = Math.Max(width, child.DesiredSize.Width);
        }

        return new Size(width, LayoutLabels(double.IsFinite(availableSize.Width) ? availableSize.Width : width, false));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutLabels(finalSize.Width, true);
        return finalSize;
    }

    private static double Position(TimerInstanceViewModel timer, double width) =>
        width * Math.Clamp(timer.SourceTimer.HPPercentage / 100d, 0, 1);

    // Timers arrive in descending HP order. Pack from the right, moving overlapping
    // labels down a row without ever moving the tick away from its threshold.
    private double LayoutLabels(double width, bool arrange)
    {
        var leftEdges = new List<double>();
        double rowHeight = 0;
        foreach (var child in Children)
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);

        foreach (var child in Children)
        {
            if (child.DataContext is not TimerInstanceViewModel timer || child.DesiredSize.Height == 0)
                continue;

            var size = child.DesiredSize;
            var x = Math.Clamp(Position(timer, width) - size.Width / 2, 0, Math.Max(0, width - size.Width));
            int row = 0;
            while (row < leftEdges.Count && x + size.Width + 8 > leftEdges[row])
                row++;
            if (row == leftEdges.Count)
                leftEdges.Add(x);
            else
                leftEdges[row] = x;

            if (arrange)
            {
                child.Arrange(new Rect(x, TickHeight + row * rowHeight, size.Width, rowHeight));
                if (child is ContentPresenter { Child: ThresholdLabel label })
                    label.SetTick(Position(timer, width) - child.Bounds.X, -child.Bounds.Y);
            }
        }
        return leftEdges.Count == 0 ? 0 : TickHeight + leftEdges.Count * rowHeight;
    }
}

public sealed class ThresholdLabel : Decorator
{
    private static readonly Geometry Pointer = Geometry.Parse("M0,0 L-4,5 H4 Z");
    private Point _tick;

    public void SetTick(double x, double y)
    {
        _tick = new Point(x, y);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (DataContext is not TimerInstanceViewModel timer)
            return;

        using (context.PushTransform(Matrix.CreateTranslation(_tick.X, _tick.Y)))
        {
            context.FillRectangle(Brushes.WhiteSmoke, new Rect(-1, -5, 2, 5));
            context.DrawGeometry(timer.TimerForeground, null, Pointer);
        }
    }
}
