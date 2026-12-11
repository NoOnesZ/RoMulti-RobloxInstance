using System;

namespace RoMulti
{
    internal struct ThumbnailPlacement
    {
        public bool Visible;
        public NativeMethods.RECT Destination;
        public NativeMethods.RECT Source;
        public bool HasSourceCrop;

        public bool EqualsPlacement(ThumbnailPlacement other)
        {
            return Visible == other.Visible &&
                   HasSourceCrop == other.HasSourceCrop &&
                   RectEquals(Destination, other.Destination) &&
                   RectEquals(Source, other.Source);
        }

        private static bool RectEquals(NativeMethods.RECT a, NativeMethods.RECT b)
        {
            return a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;
        }
    }

    internal struct FrameInsets
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    internal static class WindowStageLayout
    {
        private const int MaxReasonableInsetPx = 28;
        private const int MinVisibleThumbnailPx = 6;
        private const int ManualMoveTolerancePx = 36;

        public static FrameInsets ComputeFrameInsets(NativeMethods.RECT windowRect, NativeMethods.RECT extendedBounds)
        {
            int left = ClampInset(extendedBounds.Left - windowRect.Left);
            int top = ClampInset(extendedBounds.Top - windowRect.Top);
            int right = ClampInset(windowRect.Right - extendedBounds.Right);
            int bottom = ClampInset(windowRect.Bottom - extendedBounds.Bottom);

            return new FrameInsets
            {
                Left = left,
                Top = top,
                Right = right,
                Bottom = bottom
            };
        }

        public static NativeMethods.RECT ComputeCompensatedDockRect(NativeMethods.RECT stageScreenRect, FrameInsets insets)
        {
            int targetW = Math.Max(1, stageScreenRect.Right - stageScreenRect.Left);
            int targetH = Math.Max(1, stageScreenRect.Bottom - stageScreenRect.Top);

            int left = stageScreenRect.Left - insets.Left;
            int top = stageScreenRect.Top - insets.Top;
            int width = targetW + insets.Left + insets.Right;
            int height = targetH + insets.Top + insets.Bottom;

            return new NativeMethods.RECT
            {
                Left = left,
                Top = top,
                Right = left + width,
                Bottom = top + height
            };
        }

        public static bool HasWindowMovedExternally(NativeMethods.RECT expectedDockRect, NativeMethods.RECT actualRect)
        {
            int dx = Math.Abs(actualRect.Left - expectedDockRect.Left);
            int dy = Math.Abs(actualRect.Top - expectedDockRect.Top);
            return dx > ManualMoveTolerancePx || dy > ManualMoveTolerancePx;
        }

        public static bool IsClippedByMinimumSize(NativeMethods.RECT requestedDockRect, NativeMethods.RECT actualRect)
        {
            int reqW = requestedDockRect.Right - requestedDockRect.Left;
            int reqH = requestedDockRect.Bottom - requestedDockRect.Top;
            int actW = actualRect.Right - actualRect.Left;
            int actH = actualRect.Bottom - actualRect.Top;
            return actW > reqW + 12 || actH > reqH + 12;
        }

        public static ThumbnailPlacement ComputeClippedThumbnail(
            NativeMethods.RECT slotClientRect,
            NativeMethods.RECT viewportClientRect,
            NativeMethods.SIZE sourceSize,
            bool cover)
        {
            var hidden = new ThumbnailPlacement { Visible = false };
            int slotW = slotClientRect.Right - slotClientRect.Left;
            int slotH = slotClientRect.Bottom - slotClientRect.Top;
            if (slotW < MinVisibleThumbnailPx || slotH < MinVisibleThumbnailPx ||
                sourceSize.Width <= 0 || sourceSize.Height <= 0)
            {
                return hidden;
            }

            // Compute unclipped fitted destination rectangle inside slot
            double scaleX = (double)slotW / sourceSize.Width;
            double scaleY = (double)slotH / sourceSize.Height;
            double scale = cover ? Math.Max(scaleX, scaleY) : Math.Min(scaleX, scaleY);
            if (scale <= 0) return hidden;

            int fitW = Math.Max(1, (int)Math.Round(sourceSize.Width * scale));
            int fitH = Math.Max(1, (int)Math.Round(sourceSize.Height * scale));
            int fitLeft = slotClientRect.Left + (slotW - fitW) / 2;
            int fitTop = slotClientRect.Top + (slotH - fitH) / 2;
            int fitRight = fitLeft + fitW;
            int fitBottom = fitTop + fitH;

            // Clip target rect against both slot bounds (for cover mode) and viewport bounds (for ScrollViewer)
            int clipLeft = Math.Max(viewportClientRect.Left, slotClientRect.Left);
            int clipTop = Math.Max(viewportClientRect.Top, slotClientRect.Top);
            int clipRight = Math.Min(viewportClientRect.Right, slotClientRect.Right);
            int clipBottom = Math.Min(viewportClientRect.Bottom, slotClientRect.Bottom);

            int visLeft = Math.Max(fitLeft, clipLeft);
            int visTop = Math.Max(fitTop, clipTop);
            int visRight = Math.Min(fitRight, clipRight);
            int visBottom = Math.Min(fitBottom, clipBottom);

            if (visRight - visLeft < MinVisibleThumbnailPx || visBottom - visTop < MinVisibleThumbnailPx)
                return hidden;

            bool clipped = visLeft != fitLeft || visTop != fitTop || visRight != fitRight || visBottom != fitBottom;
            var placement = new ThumbnailPlacement
            {
                Visible = true,
                Destination = new NativeMethods.RECT
                {
                    Left = visLeft,
                    Top = visTop,
                    Right = visRight,
                    Bottom = visBottom
                },
                HasSourceCrop = clipped
            };

            if (clipped)
            {
                double fracLeft = (double)(visLeft - fitLeft) / fitW;
                double fracTop = (double)(visTop - fitTop) / fitH;
                double fracRight = (double)(visRight - fitLeft) / fitW;
                double fracBottom = (double)(visBottom - fitTop) / fitH;

                int srcLeft = ClampRange((int)Math.Floor(fracLeft * sourceSize.Width), 0, sourceSize.Width - 1);
                int srcTop = ClampRange((int)Math.Floor(fracTop * sourceSize.Height), 0, sourceSize.Height - 1);
                int srcRight = ClampRange((int)Math.Ceiling(fracRight * sourceSize.Width), srcLeft + 1, sourceSize.Width);
                int srcBottom = ClampRange((int)Math.Ceiling(fracBottom * sourceSize.Height), srcTop + 1, sourceSize.Height);

                placement.Source = new NativeMethods.RECT
                {
                    Left = srcLeft,
                    Top = srcTop,
                    Right = srcRight,
                    Bottom = srcBottom
                };
            }

            return placement;
        }

        public static NativeMethods.RECT ComputeNormalMainRect(
            NativeMethods.RECT workArea,
            bool hasSavedBounds,
            NativeMethods.RECT savedBounds)
        {
            int waW = Math.Max(1, workArea.Right - workArea.Left);
            int waH = Math.Max(1, workArea.Bottom - workArea.Top);

            if (hasSavedBounds)
            {
                int sw = savedBounds.Right - savedBounds.Left;
                int sh = savedBounds.Bottom - savedBounds.Top;
                // Only reuse saved bounds if they look like a real normal window (not a tiny AFK compact window).
                if (sw >= 640 && sh >= 420)
                {
                    int clampedW = Math.Min(sw, waW);
                    int clampedH = Math.Min(sh, waH);
                    int left = Math.Max(workArea.Left, Math.Min(savedBounds.Left, workArea.Right - clampedW));
                    int top = Math.Max(workArea.Top, Math.Min(savedBounds.Top, workArea.Bottom - clampedH));
                    return new NativeMethods.RECT
                    {
                        Left = left,
                        Top = top,
                        Right = left + clampedW,
                        Bottom = top + clampedH
                    };
                }
            }

            // Clean default normal window size (1280x720 or 85% of smaller laptop screen), centered.
            int defW = Math.Min(1280, (int)Math.Round(waW * 0.85));
            int defH = Math.Min(720, (int)Math.Round(waH * 0.85));
            defW = Math.Min(waW, Math.Max(640, defW));
            defH = Math.Min(waH, Math.Max(420, defH));

            int cx = workArea.Left + (waW - defW) / 2;
            int cy = workArea.Top + (waH - defH) / 2;
            return new NativeMethods.RECT
            {
                Left = cx,
                Top = cy,
                Right = cx + defW,
                Bottom = cy + defH
            };
        }

        public static NativeMethods.RECT Compute720pMainRect(NativeMethods.RECT workArea)
        {
            int waW = Math.Max(1, workArea.Right - workArea.Left);
            int waH = Math.Max(1, workArea.Bottom - workArea.Top);
            int w = Math.Min(1280, waW);
            int h = Math.Min(720, waH);
            int left = workArea.Left + (waW - w) / 2;
            int top = workArea.Top + (waH - h) / 2;
            return new NativeMethods.RECT
            {
                Left = left,
                Top = top,
                Right = left + w,
                Bottom = top + h
            };
        }

        public static void ComputeMainAndAfkStripRects(
            NativeMethods.RECT workArea,
            int mainCount,
            int afkCount,
            out NativeMethods.RECT[] mainRects,
            out NativeMethods.RECT[] afkRects)
        {
            int waW = Math.Max(1, workArea.Right - workArea.Left);
            int waH = Math.Max(1, workArea.Bottom - workArea.Top);
            mainRects = new NativeMethods.RECT[Math.Max(0, mainCount)];
            afkRects = new NativeMethods.RECT[Math.Max(0, afkCount)];

            if (mainCount <= 0 && afkCount <= 0) return;

            if (afkCount <= 0)
            {
                int slotW = waW / mainCount;
                for (int i = 0; i < mainCount; i++)
                {
                    int x = workArea.Left + i * slotW;
                    int r = (i == mainCount - 1) ? workArea.Right : (x + slotW);
                    mainRects[i] = new NativeMethods.RECT { Left = x, Top = workArea.Top, Right = r, Bottom = workArea.Bottom };
                }
                return;
            }

            if (mainCount <= 0)
            {
                afkRects = ComputeGridRects(workArea, afkCount);
                return;
            }

            // Main occupies clean 74% on the left; AFK accounts stack neatly in the 26% right strip.
            int mainAreaW = Math.Max(640, (int)Math.Round(waW * 0.74));
            if (waW - mainAreaW < 260) mainAreaW = Math.Max(1, waW - Math.Min(260, waW / 3));

            int mainW = mainAreaW / mainCount;
            for (int i = 0; i < mainCount; i++)
            {
                int x = workArea.Left + i * mainW;
                int r = (i == mainCount - 1) ? (workArea.Left + mainAreaW) : (x + mainW);
                mainRects[i] = new NativeMethods.RECT { Left = x, Top = workArea.Top, Right = r, Bottom = workArea.Bottom };
            }

            int stripLeft = workArea.Left + mainAreaW;
            int stripH = waH / afkCount;
            for (int i = 0; i < afkCount; i++)
            {
                int y = workArea.Top + i * stripH;
                int b = (i == afkCount - 1) ? workArea.Bottom : (y + stripH);
                afkRects[i] = new NativeMethods.RECT { Left = stripLeft, Top = y, Right = workArea.Right, Bottom = b };
            }
        }

        public static NativeMethods.RECT[] ComputeGridRects(NativeMethods.RECT workArea, int count)
        {
            if (count <= 0) return new NativeMethods.RECT[0];
            int cols = (int)Math.Ceiling(Math.Sqrt(count));
            int rows = (int)Math.Ceiling((double)count / cols);
            int waW = Math.Max(1, workArea.Right - workArea.Left);
            int waH = Math.Max(1, workArea.Bottom - workArea.Top);
            int cellW = waW / Math.Max(1, cols);
            int cellH = waH / Math.Max(1, rows);

            var rects = new NativeMethods.RECT[count];
            for (int i = 0; i < count; i++)
            {
                int col = i % cols;
                int row = i / cols;
                int x = workArea.Left + col * cellW;
                int y = workArea.Top + row * cellH;
                int r = (col == cols - 1) ? workArea.Right : (x + cellW);
                int b = (row == rows - 1) ? workArea.Bottom : (y + cellH);
                rects[i] = new NativeMethods.RECT { Left = x, Top = y, Right = r, Bottom = b };
            }
            return rects;
        }

        private static int ClampInset(int value)
        {
            if (value < 0) return 0;
            if (value > MaxReasonableInsetPx) return MaxReasonableInsetPx;
            return value;
        }

        private static int ClampRange(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
