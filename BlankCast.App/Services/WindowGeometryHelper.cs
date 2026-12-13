using System;
using Windows.Graphics;

namespace BlankCast.App.Services;

public enum SidebarDockSide
{
    OutsideRight,
    OutsideLeft,
    InsideRight
}

public static class WindowGeometryHelper
{
    public static RectInt32 ComputeFittedWindowBounds(
        RectInt32 currentBounds,
        RectInt32 workArea,
        int streamWidth,
        int streamHeight,
        int titleBarHeightPx,
        bool isMiniMode,
        int bezelPx = 0)
    {
        int safeStreamW = Math.Max(1, streamWidth);
        int safeStreamH = Math.Max(1, streamHeight);
        int safeTitleH = Math.Max(0, titleBarHeightPx);
        int safeBezel = Math.Max(0, bezelPx);
        int extraW = safeBezel * 2;
        int extraH = safeTitleH + safeBezel;
        double aspect = (double)safeStreamW / safeStreamH;

        int maxWinW = Math.Max(320, (int)Math.Round(workArea.Width * 0.90));
        int maxWinH = Math.Max(320, (int)Math.Round(workArea.Height * 0.90));
        int maxContentW = Math.Max(240, maxWinW - extraW);
        int maxContentH = Math.Max(200, maxWinH - extraH);

        int contentW;
        int contentH;

        if (isMiniMode)
        {
            int targetMiniW = (aspect < 1.0) ? 340 : 540;
            contentW = Math.Clamp(targetMiniW, 240, maxContentW);
            contentH = (int)Math.Round(contentW / aspect);
            if (contentH > maxContentH)
            {
                contentH = maxContentH;
                contentW = (int)Math.Round(contentH * aspect);
            }
        }
        else
        {
            int curContentH = Math.Max(420, currentBounds.Height - extraH);
            contentH = Math.Clamp(curContentH, 420, maxContentH);
            contentW = (int)Math.Round(contentH * aspect);
            if (contentW > maxContentW)
            {
                contentW = maxContentW;
                contentH = Math.Max(240, (int)Math.Round(contentW / aspect));
            }
            if (contentW < 340)
            {
                contentW = 340;
                contentH = Math.Clamp((int)Math.Round(contentW / aspect), 240, maxContentH);
            }
        }

        int finalW = Math.Clamp(contentW + extraW, 240, workArea.Width);
        int finalH = Math.Clamp(contentH + extraH, 240, workArea.Height);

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

    public static (RectInt32 Bounds, SidebarDockSide Side) ComputeSidebarBounds(
        RectInt32 ownerRect,
        RectInt32 workArea,
        int sidebarWidthPx,
        int gapPx,
        int topOffsetPx,
        bool isFullscreen)
    {
        int w = Math.Min(Math.Max(200, sidebarWidthPx), Math.Max(200, workArea.Width));
        int gap = Math.Max(0, gapPx);
        int ownerRight = ownerRect.X + ownerRect.Width;

        if (isFullscreen || ownerRect.Width >= workArea.Width - 20)
        {
            int h = Math.Clamp(ownerRect.Height - topOffsetPx, 220, workArea.Height);
            int x = Math.Clamp(ownerRight - w, workArea.X, Math.Max(workArea.X, workArea.X + workArea.Width - w));
            int y = Math.Clamp(ownerRect.Y + topOffsetPx, workArea.Y, Math.Max(workArea.Y, workArea.Y + workArea.Height - h));
            return (new RectInt32(x, y, w, h), SidebarDockSide.InsideRight);
        }

        if (ownerRight + gap + w <= workArea.X + workArea.Width)
        {
            int h = Math.Clamp(ownerRect.Height, 320, workArea.Height);
            int y = Math.Clamp(ownerRect.Y, workArea.Y, Math.Max(workArea.Y, workArea.Y + workArea.Height - h));
            return (new RectInt32(ownerRight + gap, y, w, h), SidebarDockSide.OutsideRight);
        }

        if (ownerRect.X - gap - w >= workArea.X)
        {
            int h = Math.Clamp(ownerRect.Height, 320, workArea.Height);
            int y = Math.Clamp(ownerRect.Y, workArea.Y, Math.Max(workArea.Y, workArea.Y + workArea.Height - h));
            return (new RectInt32(ownerRect.X - gap - w, y, w, h), SidebarDockSide.OutsideLeft);
        }

        int fallbackH = Math.Clamp(ownerRect.Height - topOffsetPx, 220, workArea.Height);
        int fallbackX = Math.Clamp(ownerRight - w, workArea.X, Math.Max(workArea.X, workArea.X + workArea.Width - w));
        int fallbackY = Math.Clamp(ownerRect.Y + topOffsetPx, workArea.Y, Math.Max(workArea.Y, workArea.Y + workArea.Height - fallbackH));
        return (new RectInt32(fallbackX, fallbackY, w, fallbackH), SidebarDockSide.InsideRight);
    }
}
