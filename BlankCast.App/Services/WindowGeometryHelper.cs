using System;
using Windows.Graphics;

namespace BlankCast.App.Services;

public static class WindowGeometryHelper
{
    public static RectInt32 ComputeFittedWindowBounds(
        RectInt32 currentBounds,
        RectInt32 workArea,
        int streamWidth,
        int streamHeight,
        int titleBarHeightPx,
        bool isMiniMode)
    {
        int safeStreamW = Math.Max(1, streamWidth);
        int safeStreamH = Math.Max(1, streamHeight);
        int safeTitleH = Math.Max(0, titleBarHeightPx);
        double aspect = (double)safeStreamW / safeStreamH;

        int maxWinW = Math.Max(320, (int)Math.Round(workArea.Width * 0.90));
        int maxWinH = Math.Max(320, (int)Math.Round(workArea.Height * 0.90));
        int maxContentH = Math.Max(200, maxWinH - safeTitleH);

        int contentW;
        int contentH;

        if (isMiniMode)
        {
            int targetMiniW = (aspect < 1.0) ? 340 : 540;
            contentW = Math.Clamp(targetMiniW, 240, maxWinW);
            contentH = (int)Math.Round(contentW / aspect);
            if (contentH > maxContentH)
            {
                contentH = maxContentH;
                contentW = (int)Math.Round(contentH * aspect);
            }
        }
        else
        {
            int curContentH = Math.Max(420, currentBounds.Height - safeTitleH);
            contentH = Math.Clamp(curContentH, 420, maxContentH);
            contentW = (int)Math.Round(contentH * aspect);
            if (contentW > maxWinW)
            {
                contentW = maxWinW;
                contentH = Math.Max(240, (int)Math.Round(contentW / aspect));
            }
            if (contentW < 340)
            {
                contentW = 340;
                contentH = Math.Clamp((int)Math.Round(contentW / aspect), 240, maxContentH);
            }
        }

        int finalW = Math.Clamp(contentW, 240, workArea.Width);
        int finalH = Math.Clamp(contentH + safeTitleH, 240, workArea.Height);

        int centerX = currentBounds.X + (currentBounds.Width / 2);
        int centerY = currentBounds.Y + (currentBounds.Height / 2);

        int x = centerX - (finalW / 2);
        int y = centerY - (finalH / 2);

        x = Math.Clamp(x, workArea.X, Math.Max(workArea.X, workArea.X + workArea.Width - finalW));
        y = Math.Clamp(y, workArea.Y, Math.Max(workArea.Y, workArea.Y + workArea.Height - finalH));

        return new RectInt32(x, y, finalW, finalH);
    }

    public static RectInt32 ValidateRestoredBounds(
        int? x,
        int? y,
        int? width,
        int? height,
        RectInt32 workArea,
        int defaultWidth,
        int defaultHeight)
    {
        if (x is null || y is null || width is null || height is null ||
            width.Value < 240 || height.Value < 220)
        {
            int w = Math.Min(defaultWidth, Math.Max(240, workArea.Width));
            int h = Math.Min(defaultHeight, Math.Max(220, workArea.Height));
            int cx = workArea.X + Math.Max(0, (workArea.Width - w) / 2);
            int cy = workArea.Y + Math.Max(0, (workArea.Height - h) / 2);
            return new RectInt32(cx, cy, w, h);
        }

        int clampedW = Math.Clamp(width.Value, 240, Math.Max(240, workArea.Width));
        int clampedH = Math.Clamp(height.Value, 220, Math.Max(220, workArea.Height));

        int minVisible = 120;
        int minX = workArea.X - clampedW + minVisible;
        int maxX = workArea.X + workArea.Width - minVisible;
        int minY = workArea.Y;
        int maxY = workArea.Y + workArea.Height - minVisible;

        int rx = Math.Clamp(x.Value, minX, Math.Max(minX, maxX));
        int ry = Math.Clamp(y.Value, minY, Math.Max(minY, maxY));

        return new RectInt32(rx, ry, clampedW, clampedH);
    }
}
