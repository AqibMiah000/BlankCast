using BlankCast.App.Services;
using Windows.Graphics;
using Xunit;

namespace BlankCast.Tests;

public sealed class WindowGeometryHelperTests
{
    private static readonly RectInt32 WorkArea = new(0, 0, 1920, 1040);

    [Fact]
    public void ComputeFittedWindowBounds_PortraitPhone_MatchesAspectRatioAndStaysOnScreen()
    {
        var current = new RectInt32(200, 100, 1060, 700);
        var fitted = WindowGeometryHelper.ComputeFittedWindowBounds(
            current,
            WorkArea,
            streamWidth: 1170,
            streamHeight: 2532,
            titleBarHeightPx: 32,
            isMiniMode: false);

        int contentH = fitted.Height - 32;
        double actualRatio = (double)fitted.Width / contentH;
        double expectedRatio = 1170.0 / 2532.0;

        Assert.InRange(actualRatio, expectedRatio - 0.02, expectedRatio + 0.02);
        Assert.True(fitted.X >= WorkArea.X);
        Assert.True(fitted.Y >= WorkArea.Y);
        Assert.True(fitted.X + fitted.Width <= WorkArea.X + WorkArea.Width);
        Assert.True(fitted.Y + fitted.Height <= WorkArea.Y + WorkArea.Height);
    }

    [Fact]
    public void ComputeFittedWindowBounds_LandscapePhoneMini_AdaptsWidthAndHeight()
    {
        var current = new RectInt32(1500, 200, 360, 740);
        var fitted = WindowGeometryHelper.ComputeFittedWindowBounds(
            current,
            WorkArea,
            streamWidth: 2532,
            streamHeight: 1170,
            titleBarHeightPx: 32,
            isMiniMode: true);

        int contentH = fitted.Height - 32;
        Assert.True(fitted.Width > contentH);
        Assert.True(fitted.X + fitted.Width <= WorkArea.Width);
    }

    [Fact]
    public void ValidateRestoredBounds_OffScreenCoordinates_ClampedInsideWorkArea()
    {
        var restored = WindowGeometryHelper.ValidateRestoredBounds(
            x: 9000,
            y: -500,
            width: 1060,
            height: 700,
            WorkArea,
            1060,
            700);

        Assert.True(restored.Y >= WorkArea.Y);
        Assert.True(restored.X <= WorkArea.Width - 120);
        Assert.Equal(1060, restored.Width);
        Assert.Equal(700, restored.Height);
    }
}
