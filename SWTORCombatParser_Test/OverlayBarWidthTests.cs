using System.Runtime.CompilerServices;
using NUnit.Framework;
using SWTORCombatParser.Model.Overlays;
using SWTORCombatParser.ViewModels.Overlays;

namespace SWTORCombatParser_Test;

public class OverlayBarWidthTests
{
    private static OverlayMetricInfo Bar(double primary, double secondary)
    {
        // Geometry is independent of the bitmap resources loaded by the desktop app.
        var bar = (OverlayMetricInfo)RuntimeHelpers.GetUninitializedObject(typeof(OverlayMetricInfo));
        bar.Type = OverlayType.DPS;
        bar.SecondaryType = OverlayType.FocusDPS;
        bar.Value = primary;
        bar.SecondaryValue = secondary;
        return bar;
    }

    [TestCase(double.NaN, 0)]
    [TestCase(double.PositiveInfinity, 0)]
    [TestCase(-0.1, 0)]
    [TestCase(1.01, 1)]
    public void InvalidLengthCannotBreakTheNextRefresh(double length, double expected)
    {
        var bar = Bar(6, 2);
        bar.RelativeLength = length;
        Assert.That(bar.RelativeLength, Is.EqualTo(expected));
        Assert.That(bar.RemainderWidth.Value, Is.EqualTo(1 - expected));
        bar.RelativeLength = 0.5;
        AssertWidths(bar, 0.375, 0.125, 0.5);
    }

    [TestCase(-2, 6, 0, 0.5)]
    [TestCase(6, -2, 0.5, 0)]
    [TestCase(double.PositiveInfinity, 6, 0, 0.5)]
    [TestCase(0.1, 0.3, 0.125, 0.375)]
    [TestCase(double.MaxValue, double.MaxValue, 0.25, 0.25)]
    public void SegmentWidthsUseFiniteContributionsAndFitTheRow(
        double primary, double secondary, double primaryWidth, double secondaryWidth)
    {
        var bar = Bar(primary, secondary);
        Assert.That(double.IsFinite(bar.OrderingValue), Is.True);
        bar.RelativeLength = 0.5;
        AssertWidths(bar, primaryWidth, secondaryWidth, 0.5);
    }

    [Test]
    public void ReorderingAFlippedBarTwiceKeepsItsMetricTypesAndWidths()
    {
        var bar = Bar(30, 10);
        bar.FlipSecondaryAndPrimaryBars = true;
        for (int refresh = 0; refresh < 2; refresh++)
        {
            bar.RelativeLength = 1;
            AssertWidths(bar, 0.25, 0.75, 0);
            Assert.That(bar.Type, Is.EqualTo(OverlayType.DPS));
            Assert.That(bar.SecondaryType, Is.EqualTo(OverlayType.FocusDPS));
            Assert.That(bar.BarType, Is.EqualTo(OverlayType.FocusDPS));
            Assert.That(bar.SecondaryBarType, Is.EqualTo(OverlayType.DPS));
        }
    }

    [Test]
    public void InvalidMetricsDoNotSuppressOtherPlayersOrLeaveStaleWidths()
    {
        var bar = Bar(20, 8);
        bar.RelativeLength = 1;
        bar.Value = double.PositiveInfinity;
        bar.SecondaryValue = -5;
        var other = Bar(10, 0);
        var maximum = System.Math.Max(bar.OrderingValue, other.OrderingValue);
        bar.RelativeLength = bar.OrderingValue / maximum;
        other.RelativeLength = other.OrderingValue / maximum;
        AssertWidths(bar, 0, 0, 1);
        AssertWidths(other, 1, 0, 0);
    }

    private static void AssertWidths(OverlayMetricInfo bar, double primary, double secondary, double remainder)
    {
        Assert.That(bar.BarWidth.Value, Is.EqualTo(primary).Within(1e-12));
        Assert.That(bar.SecondaryBarWidth.Value, Is.EqualTo(secondary).Within(1e-12));
        Assert.That(bar.RemainderWidth.Value, Is.EqualTo(remainder).Within(1e-12));
    }
}
