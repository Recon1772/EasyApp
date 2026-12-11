using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EasyStart.IconStudio.Models;

namespace EasyStart.IconStudio.Rendering;

public static class IconRenderer
{
    private const double CanvasSize = 256.0;

    public static Color ParseHex(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            var obj = ColorConverter.ConvertFromString(hex.Trim());
            if (obj is Color c) return c;
        }
        catch { }
        return fallback;
    }

    public static RenderTargetBitmap RenderToBitmap(
        IconDefinition icon,
        IconLookOptions look,
        int pixelSize = 256,
        ImageSource? customImage = null,
        bool tintCustomImage = false)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            double scale = pixelSize / CanvasSize;
            dc.PushTransform(new ScaleTransform(scale, scale));
            DrawIcon(dc, icon, look, customImage, tintCustomImage);
            dc.Pop();
        }

        var rtb = new RenderTargetBitmap(pixelSize, pixelSize, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    public static byte[] RenderToBgraPixels(IconDefinition icon, IconLookOptions look, int pixelSize, ImageSource? customImage = null, bool tintCustomImage = false)
    {
        var bmp = RenderToBitmap(icon, look, pixelSize, customImage, tintCustomImage);
        int stride = pixelSize * 4;
        var pixels = new byte[stride * pixelSize];
        bmp.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    public static void DrawIcon(
        DrawingContext dc,
        IconDefinition icon,
        IconLookOptions look,
        ImageSource? customImage = null,
        bool tintCustomImage = false)
    {
        var bg = ParseHex(look.BackgroundHex, Color.FromRgb(17, 18, 21));
        var fg = ParseHex(look.ForegroundHex, Color.FromRgb(244, 244, 246));
        var accent = ParseHex(look.AccentHex, Color.FromRgb(215, 25, 33));
        var border = ParseHex(look.BorderHex, Color.FromRgb(43, 44, 51));

        var fgBrush = Freeze(new SolidColorBrush(fg));
        var accentBrush = Freeze(new SolidColorBrush(accent));
        var secondaryBrush = Freeze(new SolidColorBrush(look.DuotoneAccent
            ? accent
            : Color.FromArgb(145, fg.R, fg.G, fg.B)));
        var mutedFgBrush = Freeze(new SolidColorBrush(Color.FromArgb(95, fg.R, fg.G, fg.B)));

        var containerGeo = BuildContainerGeometry(look);

        // 1. Soft drop shadow (if not frameless)
        if (look.DropShadow && look.Shape != ContainerShape.Frameless && containerGeo != null)
        {
            for (int i = 3; i >= 1; i--)
            {
                dc.PushTransform(new TranslateTransform(0, i * 2.2));
                var shadowColor = Color.FromArgb((byte)(18 * (4 - i)), 0, 0, 0);
                dc.DrawGeometry(Freeze(new SolidColorBrush(shadowColor)), null, containerGeo);
                dc.Pop();
            }
        }

        // 2. Container surface
        if (look.Shape != ContainerShape.Frameless && containerGeo != null)
        {
            dc.PushClip(containerGeo);

            if (look.Finish == SurfaceFinish.OutlineOnly)
            {
                var tintBg = Color.FromArgb(24, bg.R, bg.G, bg.B);
                dc.DrawGeometry(Freeze(new SolidColorBrush(tintBg)), null, containerGeo);
            }
            else if (look.Finish == SurfaceFinish.SubtleGradient)
            {
                var lightBg = Blend(bg, Colors.White, 0.10);
                var darkBg = Blend(bg, Colors.Black, 0.14);
                var grad = Freeze(new LinearGradientBrush(lightBg, darkBg, new Point(0, 0), new Point(1, 1)));
                dc.DrawGeometry(grad, null, containerGeo);
            }
            else
            {
                dc.DrawGeometry(Freeze(new SolidColorBrush(bg)), null, containerGeo);
            }

            // Optional Folder Tab Header stripe
            if (look.FolderTabHeader && look.Shape != ContainerShape.FolderSilhouette)
            {
                var tabFill = Freeze(new SolidColorBrush(Blend(bg, fg, 0.08)));
                dc.DrawRectangle(tabFill, null, new Rect(18, 18, 220, 32));
                var tabRule = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(55, fg.R, fg.G, fg.B))), 1.5));
                dc.DrawLine(tabRule, new Point(18, 50), new Point(238, 50));
            }

            // Dot-matrix background finish
            if (look.DotMatrixIntensity > 0.01 &&
                (look.Finish == SurfaceFinish.DotMatrixGrid || look.PackStyle == IconPackStyle.NothingOS))
            {
                double alphaFactor = look.Finish == SurfaceFinish.DotMatrixGrid
                    ? look.DotMatrixIntensity
                    : look.DotMatrixIntensity * 0.45;
                byte dotAlpha = (byte)Math.Clamp(alphaFactor * 68, 0, 90);
                var dotColor = Color.FromArgb(dotAlpha, fg.R, fg.G, fg.B);
                var dotBrush = Freeze(new SolidColorBrush(dotColor));

                const double step = 16.0;
                for (double x = 24; x <= 232; x += step)
                {
                    for (double y = 24; y <= 232; y += step)
                    {
                        dc.DrawEllipse(dotBrush, null, new Point(x, y), 1.35, 1.35);
                    }
                }
            }

            // Glass inner top rim
            if (look.Finish == SurfaceFinish.GlassBorder)
            {
                var sheen = Freeze(new LinearGradientBrush(
                    Color.FromArgb(44, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255),
                    new Point(0.5, 0), new Point(0.5, 0.45)));
                dc.DrawGeometry(sheen, null, containerGeo);
            }

            dc.Pop();

            // Border stroke
            double effectiveBorder = look.Finish == SurfaceFinish.OutlineOnly
                ? Math.Max(4.5, look.BorderThickness + 2.0)
                : look.BorderThickness;
            if (effectiveBorder > 0.1)
            {
                var borderColor = look.Finish == SurfaceFinish.OutlineOnly ? fg : border;
                var borderPen = Freeze(new Pen(Freeze(new SolidColorBrush(borderColor)), effectiveBorder));
                dc.DrawGeometry(null, borderPen, containerGeo);
            }
        }

        // 3. Glyph / Custom image transform
        double yOffset = (look.Shape == ContainerShape.FolderSilhouette || look.FolderTabHeader) ? 10.0 : 0.0;
        double glyphUnitScale = (look.Shape == ContainerShape.Frameless
            ? Math.Clamp(look.GlyphScale * 1.25, 0.55, 1.05)
            : look.GlyphScale) * 2.12;

        if (customImage != null)
        {
            double boxSize = 112.0 * (glyphUnitScale / 1.3);
            var rect = new Rect(128 - boxSize / 2, 128 + yOffset - boxSize / 2, boxSize, boxSize);
            if (tintCustomImage)
            {
                dc.PushOpacityMask(new ImageBrush(customImage) { Stretch = Stretch.Uniform });
                dc.DrawRectangle(fgBrush, null, rect);
                dc.Pop();
            }
            else
            {
                dc.DrawImage(customImage, rect);
            }
        }
        else
        {
            dc.PushTransform(new TranslateTransform(128, 128 + yOffset));
            dc.PushTransform(new ScaleTransform(glyphUnitScale, glyphUnitScale));

            double baseStroke = (look.PackStyle == IconPackStyle.NothingOS ? 4.4 : 4.0) * look.StrokeWeight;
            var pen = CreatePen(fgBrush, baseStroke);
            var accentPen = CreatePen(secondaryBrush, baseStroke);
            var thinPen = CreatePen(fgBrush, baseStroke * 0.72);

            DrawGlyph(dc, icon.Id, look.PackStyle, pen, accentPen, thinPen, fgBrush, secondaryBrush, mutedFgBrush);

            dc.Pop();
            dc.Pop();
        }

        // 4. Signature Accent Dot
        if (look.AccentDot != AccentDotPosition.None)
        {
            Point dotPt = GetAccentDotPoint(look);
            double dotR = look.Shape == ContainerShape.Frameless ? 9.5 : 8.5;
            dc.DrawEllipse(accentBrush, null, dotPt, dotR, dotR);
        }
    }

    private static Point GetAccentDotPoint(IconLookOptions look)
    {
        if (look.Shape == ContainerShape.Circle)
        {
            return look.AccentDot switch
            {
                AccentDotPosition.TopRight => new Point(193, 63),
                AccentDotPosition.BottomRight => new Point(193, 193),
                AccentDotPosition.TopLeft => new Point(63, 63),
                _ => new Point(193, 63)
            };
        }

        if (look.Shape == ContainerShape.FolderSilhouette)
        {
            return look.AccentDot switch
            {
                AccentDotPosition.TopRight => new Point(208, 86),
                AccentDotPosition.BottomRight => new Point(208, 200),
                AccentDotPosition.TopLeft => new Point(54, 58),
                _ => new Point(208, 86)
            };
        }

        return look.AccentDot switch
        {
            AccentDotPosition.TopRight => new Point(206, 50),
            AccentDotPosition.BottomRight => new Point(206, 206),
            AccentDotPosition.TopLeft => new Point(50, 50),
            _ => new Point(206, 50)
        };
    }

    private static Geometry? BuildContainerGeometry(IconLookOptions look)
    {
        switch (look.Shape)
        {
            case ContainerShape.Frameless:
                return null;

            case ContainerShape.Circle:
                return Freeze(new EllipseGeometry(new Point(128, 128), 108, 108));

            case ContainerShape.RoundedSquare:
            {
                double r = Math.Clamp(look.CornerRadiusPercent / 100.0 * 216.0, 0, 108);
                return Freeze(new RectangleGeometry(new Rect(20, 20, 216, 216), r, r));
            }

            case ContainerShape.Squircle:
            {
                // Continuous superellipse-like squircle in [20..236]
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(128, 20), true, true);
                    ctx.BezierTo(new Point(208, 20), new Point(236, 48), new Point(236, 128), true, true);
                    ctx.BezierTo(new Point(236, 208), new Point(208, 236), new Point(128, 236), true, true);
                    ctx.BezierTo(new Point(48, 236), new Point(20, 208), new Point(20, 128), true, true);
                    ctx.BezierTo(new Point(20, 48), new Point(48, 20), new Point(128, 20), true, true);
                }
                return Freeze(g);
            }

            case ContainerShape.FolderSilhouette:
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(20, 56), true, true);
                    ctx.QuadraticBezierTo(new Point(20, 36), new Point(42, 36), true, true);
                    ctx.LineTo(new Point(94, 36), true, true);
                    ctx.QuadraticBezierTo(new Point(108, 36), new Point(116, 48), true, true);
                    ctx.LineTo(new Point(124, 58), true, true);
                    ctx.QuadraticBezierTo(new Point(129, 64), new Point(138, 64), true, true);
                    ctx.LineTo(new Point(214, 64), true, true);
                    ctx.QuadraticBezierTo(new Point(236, 64), new Point(236, 86), true, true);
                    ctx.LineTo(new Point(236, 198), true, true);
                    ctx.QuadraticBezierTo(new Point(236, 222), new Point(212, 222), true, true);
                    ctx.LineTo(new Point(44, 222), true, true);
                    ctx.QuadraticBezierTo(new Point(20, 222), new Point(20, 198), true, true);
                }
                return Freeze(g);
            }

            default:
                return Freeze(new RectangleGeometry(new Rect(20, 20, 216, 216), 54, 54));
        }
    }

    private static void DrawGlyph(
        DrawingContext dc,
        string id,
        IconPackStyle style,
        Pen pen,
        Pen accentPen,
        Pen thinPen,
        Brush fg,
        Brush accent,
        Brush muted)
    {
        bool isNothing = style == IconPackStyle.NothingOS;

        switch (id)
        {
            // ================= FOLDERS =================
            case "folder_default":
                DrawFolderFrame(dc, pen, isNothing);
                if (isNothing)
                    DrawDotMatrixBlock(dc, -24, 6, 4, 2, 7.5, 2.2, accent);
                else
                    dc.DrawLine(accentPen, new Point(-24, 14), new Point(10, 14));
                break;

            case "folder_documents":
                DrawFolderFrame(dc, pen, isNothing);
                dc.DrawLine(thinPen, new Point(-22, -2), new Point(18, -2));
                dc.DrawLine(thinPen, new Point(-22, 10), new Point(18, 10));
                dc.DrawLine(accentPen, new Point(-22, 22), new Point(4, 22));
                if (isNothing) DrawDotRow(dc, 10, 22, 3, 5.5, 1.9, accent);
                break;

            case "folder_downloads":
                DrawFolderFrame(dc, pen, isNothing);
                dc.DrawLine(accentPen, new Point(0, -8), new Point(0, 20));
                DrawPolyline(dc, accentPen, (-12, 10), (0, 22), (12, 10));
                if (isNothing) DrawDotRow(dc, -14, -14, 5, 7, 1.7, fg);
                break;

            case "folder_pictures":
                DrawFolderFrame(dc, pen, isNothing);
                DrawPolyline(dc, pen, (-24, 22), (-8, 6), (4, 17), (14, 9), (24, 22));
                if (isNothing)
                    DrawDotCluster(dc, 14, -4, 3.8, accent);
                else
                    dc.DrawEllipse(accent, null, new Point(14, -3), 4.5, 4.5);
                break;

            case "folder_music":
                DrawFolderFrame(dc, pen, isNothing);
                if (isNothing)
                {
                    DrawEqBars(dc, -16, 22, 5, 8, new[] { 12.0, 24.0, 18.0, 28.0, 14.0 }, accentPen, fg);
                }
                else
                {
                    dc.DrawEllipse(null, pen, new Point(-9, 17), 6.5, 5.5);
                    dc.DrawEllipse(null, pen, new Point(13, 14), 6.5, 5.5);
                    DrawPolyline(dc, pen, (-2.5, 17), (-2.5, -6), (19.5, -9), (19.5, 14));
                }
                break;

            case "folder_videos":
                DrawFolderFrame(dc, pen, isNothing);
                DrawPolygon(dc, accentPen, isNothing ? muted : null, (-8, -4), (-8, 22), (15, 9));
                if (isNothing) DrawDotRow(dc, -24, 26, 4, 6, 1.6, fg);
                break;

            case "folder_code":
                DrawFolderFrame(dc, pen, isNothing);
                DrawPolyline(dc, pen, (-12, 0), (-22, 10), (-12, 20));
                DrawPolyline(dc, pen, (12, 0), (22, 10), (12, 20));
                dc.DrawLine(accentPen, new Point(4, -2), new Point(-4, 22));
                break;

            case "folder_games":
                DrawFolderFrame(dc, pen, isNothing);
                dc.DrawLine(pen, new Point(-18, 9), new Point(-6, 9));
                dc.DrawLine(pen, new Point(-12, 3), new Point(-12, 15));
                dc.DrawEllipse(accent, null, new Point(11, 5), 2.8, 2.8);
                dc.DrawEllipse(fg, null, new Point(18, 12), 2.8, 2.8);
                break;

            case "folder_archive":
                DrawFolderFrame(dc, pen, isNothing);
                dc.DrawLine(pen, new Point(0, -14), new Point(0, 26));
                for (double y = -8; y <= 20; y += 7)
                {
                    dc.DrawLine(accentPen, new Point(y % 14 == 0 ? -7 : 0, y), new Point(y % 14 == 0 ? 0 : 7, y));
                }
                break;

            case "folder_cloud":
                DrawFolderFrame(dc, pen, isNothing);
                DrawCloud(dc, 0, 11, 0.55, accentPen, isNothing);
                break;

            case "folder_locked":
                DrawFolderFrame(dc, pen, isNothing);
                dc.DrawRoundedRectangle(null, pen, new Rect(-13, 4, 26, 19), 4, 4);
                DrawArc(dc, pen, new Point(0, 4), 8, 8, 180, 360);
                dc.DrawEllipse(accent, null, new Point(0, 13.5), 3.0, 3.0);
                break;

            case "folder_desktop":
                DrawFolderFrame(dc, pen, isNothing);
                dc.DrawRoundedRectangle(null, pen, new Rect(-18, -3, 36, 22), 3, 3);
                dc.DrawLine(accentPen, new Point(-9, 25), new Point(9, 25));
                break;

            case "folder_favorites":
                DrawFolderFrame(dc, pen, isNothing);
                DrawStar(dc, 0, 10, 15, 6.5, accentPen, isNothing);
                break;

            case "folder_work":
                DrawFolderFrame(dc, pen, isNothing);
                dc.DrawRoundedRectangle(null, pen, new Rect(-18, 1, 36, 22), 3, 3);
                DrawPolyline(dc, accentPen, (-7, 1), (-7, -5), (7, -5), (7, 1));
                dc.DrawLine(thinPen, new Point(-18, 11), new Point(18, 11));
                break;

            // ================= FILE TYPES =================
            case "file_generic":
                DrawPageFrame(dc, pen, isNothing);
                if (isNothing) DrawDotMatrixBlock(dc, -16, 8, 4, 2, 8, 2.1, accent);
                break;

            case "file_text":
                DrawPageFrame(dc, pen, isNothing);
                dc.DrawLine(pen, new Point(-18, -6), new Point(16, -6));
                dc.DrawLine(pen, new Point(-18, 6), new Point(18, 6));
                dc.DrawLine(accentPen, new Point(-18, 18), new Point(6, 18));
                if (isNothing) DrawDotRow(dc, 12, 18, 2, 6, 2.0, accent);
                break;

            case "file_code":
                DrawPageFrame(dc, pen, isNothing);
                DrawPolyline(dc, pen, (-10, 2), (-20, 12), (-10, 22));
                DrawPolyline(dc, pen, (10, 2), (20, 12), (10, 22));
                dc.DrawLine(accentPen, new Point(4, 0), new Point(-4, 24));
                break;

            case "file_json":
                DrawPageFrame(dc, pen, isNothing);
                DrawCurlyBrace(dc, -12, 12, true, pen);
                DrawCurlyBrace(dc, 12, 12, false, pen);
                dc.DrawEllipse(accent, null, new Point(-4, 12), 2.5, 2.5);
                dc.DrawEllipse(accent, null, new Point(4, 12), 2.5, 2.5);
                break;

            case "file_image":
                DrawPageFrame(dc, pen, isNothing);
                DrawPolyline(dc, pen, (-22, 24), (-7, 8), (4, 19), (13, 10), (22, 24));
                dc.DrawEllipse(accent, null, new Point(13, -2), 4.2, 4.2);
                break;

            case "file_audio":
                DrawPageFrame(dc, pen, isNothing);
                DrawEqBars(dc, -16, 24, 5, 8, new[] { 10.0, 22.0, 16.0, 26.0, 12.0 }, accentPen, fg);
                break;

            case "file_video":
                DrawPageFrame(dc, pen, isNothing);
                DrawPolygon(dc, accentPen, isNothing ? muted : null, (-8, 0), (-8, 24), (14, 12));
                break;

            case "file_pdf":
                DrawPageFrame(dc, pen, isNothing);
                dc.DrawRoundedRectangle(null, accentPen, new Rect(-18, 2, 36, 20), 4, 4);
                dc.DrawLine(pen, new Point(-18, -10), new Point(8, -10));
                if (isNothing) DrawDotRow(dc, -10, 12, 4, 6.5, 1.9, accent);
                else dc.DrawLine(thinPen, new Point(-10, 12), new Point(10, 12));
                break;

            case "file_archive":
                DrawPageFrame(dc, pen, isNothing);
                dc.DrawLine(pen, new Point(-4, -18), new Point(-4, 28));
                for (double y = -12; y <= 22; y += 8)
                    dc.DrawLine(accentPen, new Point(-10, y), new Point(2, y));
                dc.DrawRoundedRectangle(null, accentPen, new Rect(-10, 14, 12, 12), 2, 2);
                break;

            case "file_exe":
                DrawPageFrame(dc, pen, isNothing);
                dc.DrawRoundedRectangle(null, pen, new Rect(-20, -4, 40, 28), 4, 4);
                dc.DrawLine(thinPen, new Point(-20, 4), new Point(20, 4));
                DrawDotRow(dc, -12, 0, 3, 6, 1.7, accent);
                DrawPolyline(dc, accentPen, (-8, 11), (-2, 15), (-8, 19));
                dc.DrawLine(pen, new Point(3, 19), new Point(11, 19));
                break;

            case "file_sheet":
                DrawPageFrame(dc, pen, isNothing);
                dc.DrawRoundedRectangle(null, pen, new Rect(-20, -4, 40, 28), 3, 3);
                dc.DrawLine(thinPen, new Point(-20, 6), new Point(20, 6));
                dc.DrawLine(thinPen, new Point(-20, 15), new Point(20, 15));
                dc.DrawLine(accentPen, new Point(-4, -4), new Point(-4, 24));
                break;

            case "file_font":
                DrawPageFrame(dc, pen, isNothing);
                DrawPolyline(dc, pen, (-16, 22), (0, -8), (16, 22));
                dc.DrawLine(accentPen, new Point(-10, 12), new Point(10, 12));
                if (isNothing) DrawDotRow(dc, -12, 28, 5, 6, 1.5, fg);
                break;

            // ================= DESKTOP SYSTEM =================
            case "desktop_thispc":
                dc.DrawRoundedRectangle(null, pen, new Rect(-42, -32, 84, 52), isNothing ? 5 : 8, isNothing ? 5 : 8);
                dc.DrawLine(pen, new Point(0, 20), new Point(0, 34));
                dc.DrawLine(accentPen, new Point(-22, 34), new Point(22, 34));
                if (isNothing)
                {
                    DrawDotMatrixBlock(dc, -26, -18, 6, 3, 10, 2.2, muted);
                    dc.DrawEllipse(accent, null, new Point(28, 10), 3.2, 3.2);
                }
                else
                {
                    dc.DrawLine(thinPen, new Point(-30, 8), new Point(30, 8));
                }
                break;

            case "desktop_recycle_empty":
                DrawRecycleBin(dc, pen, accentPen, fg, accent, isNothing, isFull: false);
                break;

            case "desktop_recycle_full":
                DrawRecycleBin(dc, pen, accentPen, fg, accent, isNothing, isFull: true);
                break;

            case "desktop_user":
                dc.DrawEllipse(null, pen, new Point(0, -14), 16, 16);
                DrawArc(dc, pen, new Point(0, 34), 32, 24, 180, 360);
                if (isNothing) DrawDotRow(dc, -12, 34, 5, 6, 2.0, accent);
                break;

            case "desktop_network":
                dc.DrawEllipse(null, pen, new Point(0, 0), 36, 36);
                dc.DrawEllipse(null, thinPen, new Point(0, 0), 17, 36);
                dc.DrawLine(thinPen, new Point(-36, 0), new Point(36, 0));
                dc.DrawLine(thinPen, new Point(-30, -17), new Point(30, -17));
                dc.DrawLine(thinPen, new Point(-30, 17), new Point(30, 17));
                dc.DrawEllipse(accent, null, new Point(25, -25), 5.0, 5.0);
                break;

            case "desktop_control":
                for (int i = -1; i <= 1; i++)
                {
                    double y = i * 22;
                    dc.DrawLine(pen, new Point(-36, y), new Point(36, y));
                    double knobX = i == 0 ? 14 : (i < 0 ? -16 : -6);
                    dc.DrawEllipse(i == 0 ? accent : fg, null, new Point(knobX, y), 7, 7);
                }
                break;

            case "desktop_drive":
                dc.DrawRoundedRectangle(null, pen, new Rect(-40, -16, 80, 34), isNothing ? 5 : 8, isNothing ? 5 : 8);
                dc.DrawLine(thinPen, new Point(-40, 6), new Point(40, 6));
                dc.DrawEllipse(accent, null, new Point(28, 12), 3.4, 3.4);
                if (isNothing) DrawDotRow(dc, -28, -5, 6, 7, 1.8, muted);
                else dc.DrawLine(thinPen, new Point(-28, 12), new Point(6, 12));
                break;

            // ================= APPS =================
            case "app_browser":
                dc.DrawEllipse(null, pen, new Point(0, 0), 36, 36);
                if (isNothing)
                {
                    DrawDottedCircle(dc, 0, 0, 22, 12, 2.1, muted);
                    DrawPolygon(dc, accentPen, accent, (-6, -6), (18, -18), (6, 6), (-18, 18));
                }
                else
                {
                    dc.DrawEllipse(null, accentPen, new Point(0, 0), 16, 36);
                    dc.DrawLine(thinPen, new Point(-36, 0), new Point(36, 0));
                }
                break;

            case "app_terminal":
                dc.DrawRoundedRectangle(null, pen, new Rect(-40, -32, 80, 64), isNothing ? 5 : 9, isNothing ? 5 : 9);
                DrawPolyline(dc, pen, (-24, -12), (-10, 0), (-24, 12));
                dc.DrawLine(accentPen, new Point(-2, 12), new Point(22, 12));
                if (isNothing) DrawDotRow(dc, -24, -22, 3, 7, 1.8, accent);
                break;

            case "app_editor":
                DrawPolyline(dc, pen, (-16, -22), (-38, 0), (-16, 22));
                DrawPolyline(dc, pen, (16, -22), (38, 0), (16, 22));
                dc.DrawLine(accentPen, new Point(8, -26), new Point(-8, 26));
                if (isNothing) DrawDotRow(dc, -12, 34, 5, 6, 1.8, muted);
                break;

            case "app_explorer":
                dc.DrawRoundedRectangle(null, pen, new Rect(-40, -28, 80, 58), 8, 8);
                dc.DrawLine(pen, new Point(-40, -10), new Point(40, -10));
                dc.DrawRoundedRectangle(null, accentPen, new Rect(-16, 2, 32, 14), 4, 4);
                break;

            case "app_music":
                if (isNothing)
                {
                    dc.DrawEllipse(null, pen, new Point(0, 0), 36, 36);
                    DrawDottedCircle(dc, 0, 0, 22, 14, 1.8, muted);
                    dc.DrawEllipse(accent, null, new Point(0, 0), 8, 8);
                }
                else
                {
                    dc.DrawEllipse(null, pen, new Point(-14, 20), 10, 8.5);
                    dc.DrawEllipse(null, pen, new Point(18, 15), 10, 8.5);
                    DrawPolyline(dc, pen, (-4, 20), (-4, -20), (28, -26), (28, 15));
                    dc.DrawLine(accentPen, new Point(-4, -10), new Point(28, -16));
                }
                break;

            case "app_video":
                dc.DrawRoundedRectangle(null, pen, new Rect(-40, -30, 80, 60), 9, 9);
                DrawPolygon(dc, accentPen, isNothing ? accent : null, (-10, -14), (-10, 14), (18, 0));
                break;

            case "app_mail":
                dc.DrawRoundedRectangle(null, pen, new Rect(-40, -28, 80, 56), 7, 7);
                DrawPolyline(dc, accentPen, (-37, -23), (0, 6), (37, -23));
                if (isNothing) DrawDotRow(dc, -14, 16, 5, 7, 1.8, muted);
                break;

            case "app_calendar":
                dc.DrawRoundedRectangle(null, pen, new Rect(-36, -30, 72, 66), 8, 8);
                dc.DrawLine(pen, new Point(-36, -12), new Point(36, -12));
                dc.DrawLine(pen, new Point(-16, -38), new Point(-16, -24));
                dc.DrawLine(pen, new Point(16, -38), new Point(16, -24));
                DrawDotMatrixBlock(dc, -18, 2, 4, 3, 12, 2.6, fg);
                dc.DrawEllipse(accent, null, new Point(6, 14), 3.4, 3.4);
                break;

            case "app_chat":
                var chat = new StreamGeometry();
                using (var ctx = chat.Open())
                {
                    ctx.BeginFigure(new Point(-26, -28), false, false);
                    ctx.LineTo(new Point(26, -28), true, true);
                    ctx.QuadraticBezierTo(new Point(38, -28), new Point(38, -16), true, true);
                    ctx.LineTo(new Point(38, 10), true, true);
                    ctx.QuadraticBezierTo(new Point(38, 22), new Point(26, 22), true, true);
                    ctx.LineTo(new Point(-6, 22), true, true);
                    ctx.LineTo(new Point(-24, 34), true, true);
                    ctx.LineTo(new Point(-22, 22), true, true);
                    ctx.LineTo(new Point(-26, 22), true, true);
                    ctx.QuadraticBezierTo(new Point(-38, 22), new Point(-38, 10), true, true);
                    ctx.LineTo(new Point(-38, -16), true, true);
                    ctx.QuadraticBezierTo(new Point(-38, -28), new Point(-26, -28), true, true);
                }
                dc.DrawGeometry(null, pen, Freeze(chat));
                DrawDotRow(dc, -14, -3, 3, 14, 3.6, accent);
                break;

            case "app_camera":
                DrawPolyline(dc, pen, (-40, 26), (-40, -14), (-20, -14), (-12, -26), (12, -26), (20, -14), (40, -14), (40, 26), (-40, 26));
                dc.DrawEllipse(null, pen, new Point(0, 6), 17, 17);
                dc.DrawEllipse(accent, null, new Point(24, -4), 3.4, 3.4);
                break;

            case "app_notes":
                dc.DrawRoundedRectangle(null, pen, new Rect(-32, -36, 64, 72), 7, 7);
                dc.DrawLine(pen, new Point(-18, -14), new Point(18, -14));
                dc.DrawLine(pen, new Point(-18, 0), new Point(18, 0));
                dc.DrawLine(accentPen, new Point(-18, 14), new Point(4, 14));
                if (isNothing) DrawDotRow(dc, -18, 25, 4, 8, 1.8, fg);
                break;

            case "app_settings":
                dc.DrawEllipse(null, pen, new Point(0, 0), 15, 15);
                if (isNothing)
                {
                    DrawDottedCircle(dc, 0, 0, 32, 8, 4.2, fg);
                    dc.DrawEllipse(accent, null, new Point(0, 0), 5, 5);
                }
                else
                {
                    for (int i = 0; i < 8; i++)
                    {
                        double ang = i * Math.PI / 4.0;
                        dc.DrawLine(pen,
                            new Point(Math.Cos(ang) * 23, Math.Sin(ang) * 23),
                            new Point(Math.Cos(ang) * 35, Math.Sin(ang) * 35));
                    }
                    dc.DrawEllipse(null, accentPen, new Point(0, 0), 25, 25);
                }
                break;

            case "app_calculator":
                dc.DrawRoundedRectangle(null, pen, new Rect(-30, -38, 60, 76), 8, 8);
                dc.DrawRoundedRectangle(null, thinPen, new Rect(-18, -26, 36, 16), 3, 3);
                DrawDotMatrixBlock(dc, -15, 4, 3, 3, 15, 3.2, fg);
                dc.DrawEllipse(accent, null, new Point(15, 34), 3.6, 3.6);
                break;

            case "app_launcher":
                dc.DrawRoundedRectangle(null, pen, new Rect(-42, -24, 84, 48), 22, 22);
                dc.DrawLine(pen, new Point(-26, 0), new Point(-12, 0));
                dc.DrawLine(pen, new Point(-19, -7), new Point(-19, 7));
                dc.DrawEllipse(accent, null, new Point(16, -7), 3.4, 3.4);
                dc.DrawEllipse(fg, null, new Point(26, 3), 3.4, 3.4);
                dc.DrawEllipse(fg, null, new Point(16, 9), 3.4, 3.4);
                break;

            case "app_store":
                dc.DrawRoundedRectangle(null, pen, new Rect(-32, -16, 64, 52), 7, 7);
                DrawArc(dc, pen, new Point(0, -16), 16, 18, 180, 360);
                if (isNothing)
                    DrawDotMatrixBlock(dc, -12, 2, 3, 3, 12, 2.7, accent);
                else
                    DrawDotRow(dc, -10, 10, 3, 10, 3.0, accent);
                break;

            case "app_ai":
                if (isNothing)
                {
                    // Nothing dot-matrix spark
                    for (int r = -3; r <= 3; r++)
                    {
                        for (int c = -3; c <= 3; c++)
                        {
                            int manhattan = Math.Abs(r) + Math.Abs(c);
                            if (manhattan <= 3)
                            {
                                double radius = manhattan == 0 ? 4.2 : (manhattan == 1 ? 3.2 : 2.1);
                                var b = manhattan <= 1 ? accent : fg;
                                dc.DrawEllipse(b, null, new Point(c * 10.5, r * 10.5), radius, radius);
                            }
                        }
                    }
                }
                else
                {
                    DrawSpark(dc, 0, 0, 36, 10, pen);
                    dc.DrawEllipse(accent, null, new Point(26, -24), 4.5, 4.5);
                }
                break;

            default:
                dc.DrawRoundedRectangle(null, pen, new Rect(-30, -30, 60, 60), 10, 10);
                dc.DrawEllipse(accent, null, new Point(0, 0), 6, 6);
                break;
        }
    }

    // ================= GEOMETRY & DOT-MATRIX HELPERS =================

    private static void DrawFolderFrame(DrawingContext dc, Pen pen, bool isNothing)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            double r = isNothing ? 4 : 7;
            ctx.BeginFigure(new Point(-42, -24 + r), false, true);
            ctx.QuadraticBezierTo(new Point(-42, -28), new Point(-38, -28), true, true);
            ctx.LineTo(new Point(-12, -28), true, true);
            ctx.LineTo(new Point(-3, -18), true, true);
            ctx.LineTo(new Point(36, -18), true, true);
            ctx.QuadraticBezierTo(new Point(42, -18), new Point(42, -12), true, true);
            ctx.LineTo(new Point(42, 26), true, true);
            ctx.QuadraticBezierTo(new Point(42, 32), new Point(36, 32), true, true);
            ctx.LineTo(new Point(-36, 32), true, true);
            ctx.QuadraticBezierTo(new Point(-42, 32), new Point(-42, 26), true, true);
        }
        dc.DrawGeometry(null, pen, Freeze(g));
    }

    private static void DrawPageFrame(DrawingContext dc, Pen pen, bool isNothing)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(-26, -38), false, true);
            ctx.LineTo(new Point(12, -38), true, true);
            ctx.LineTo(new Point(30, -20), true, true);
            ctx.LineTo(new Point(30, 34), true, true);
            ctx.QuadraticBezierTo(new Point(30, 38), new Point(25, 38), true, true);
            ctx.LineTo(new Point(-25, 38), true, true);
            ctx.QuadraticBezierTo(new Point(-30, 38), new Point(-30, 34), true, true);
            ctx.LineTo(new Point(-30, -34), true, true);
            ctx.QuadraticBezierTo(new Point(-30, -38), new Point(-26, -38), true, true);
        }
        dc.DrawGeometry(null, pen, Freeze(g));
        DrawPolyline(dc, pen, (12, -38), (12, -20), (30, -20));
    }

    private static void DrawRecycleBin(DrawingContext dc, Pen pen, Pen accentPen, Brush fg, Brush accent, bool isNothing, bool isFull)
    {
        dc.DrawLine(pen, new Point(-34, -22), new Point(34, -22));
        DrawPolyline(dc, pen, (-12, -22), (-12, -32), (12, -32), (12, -22));
        DrawPolyline(dc, pen, (-26, -22), (-21, 34), (21, 34), (26, -22));

        if (isFull)
        {
            if (isNothing)
            {
                DrawDotMatrixBlock(dc, -12, -4, 4, 4, 8, 2.3, accent);
            }
            else
            {
                dc.DrawEllipse(accent, null, new Point(-8, -4), 6, 6);
                dc.DrawEllipse(fg, null, new Point(8, 2), 6, 6);
                dc.DrawEllipse(accent, null, new Point(0, 14), 6, 6);
            }
        }
        else
        {
            dc.DrawLine(accentPen, new Point(-8, -6), new Point(-6, 20));
            dc.DrawLine(accentPen, new Point(8, -6), new Point(6, 20));
        }
    }

    private static void DrawCloud(DrawingContext dc, double cx, double cy, double s, Pen pen, bool isNothing)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(cx - 26 * s, cy + 16 * s), false, true);
            ctx.ArcTo(new Point(cx - 20 * s, cy - 12 * s), new Size(16 * s, 16 * s), 0, false, SweepDirection.Clockwise, true, true);
            ctx.ArcTo(new Point(cx + 18 * s, cy - 10 * s), new Size(20 * s, 20 * s), 0, false, SweepDirection.Clockwise, true, true);
            ctx.ArcTo(new Point(cx + 26 * s, cy + 16 * s), new Size(14 * s, 14 * s), 0, false, SweepDirection.Clockwise, true, true);
        }
        dc.DrawGeometry(null, pen, Freeze(g));
    }

    private static void DrawStar(DrawingContext dc, double cx, double cy, double outerR, double innerR, Pen pen, bool isNothing)
    {
        var pts = new (double, double)[10];
        for (int i = 0; i < 10; i++)
        {
            double r = i % 2 == 0 ? outerR : innerR;
            double a = -Math.PI / 2 + i * Math.PI / 5;
            pts[i] = (cx + Math.Cos(a) * r, cy + Math.Sin(a) * r);
        }
        DrawPolygon(dc, pen, null, pts);
    }

    private static void DrawSpark(DrawingContext dc, double cx, double cy, double outerR, double innerR, Pen pen)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(cx, cy - outerR), false, true);
            ctx.QuadraticBezierTo(new Point(cx + innerR, cy - innerR), new Point(cx + outerR, cy), true, true);
            ctx.QuadraticBezierTo(new Point(cx + innerR, cy + innerR), new Point(cx, cy + outerR), true, true);
            ctx.QuadraticBezierTo(new Point(cx - innerR, cy + innerR), new Point(cx - outerR, cy), true, true);
            ctx.QuadraticBezierTo(new Point(cx - innerR, cy - innerR), new Point(cx, cy - outerR), true, true);
        }
        dc.DrawGeometry(null, pen, Freeze(g));
    }

    private static void DrawCurlyBrace(DrawingContext dc, double x, double cy, bool left, Pen pen)
    {
        double dir = left ? -1 : 1;
        DrawPolyline(dc, pen,
            (x - dir * 5, cy - 16),
            (x, cy - 12),
            (x, cy - 3),
            (x + dir * 4, cy),
            (x, cy + 3),
            (x, cy + 12),
            (x - dir * 5, cy + 16));
    }

    private static void DrawEqBars(DrawingContext dc, double startX, double baseY, int count, double step, double[] heights, Pen accentPen, Brush fg)
    {
        var fgPen = CreatePen(fg, accentPen.Thickness);
        for (int i = 0; i < count; i++)
        {
            double x = startX + i * step;
            var p = i % 2 == 1 ? accentPen : fgPen;
            dc.DrawLine(p, new Point(x, baseY), new Point(x, baseY - heights[i]));
        }
    }

    private static void DrawDotRow(DrawingContext dc, double startX, double y, int count, double step, double r, Brush brush)
    {
        for (int i = 0; i < count; i++)
            dc.DrawEllipse(brush, null, new Point(startX + i * step, y), r, r);
    }

    private static void DrawDotCluster(DrawingContext dc, double cx, double cy, double spread, Brush brush)
    {
        dc.DrawEllipse(brush, null, new Point(cx, cy), 2.3, 2.3);
        dc.DrawEllipse(brush, null, new Point(cx - spread, cy), 1.6, 1.6);
        dc.DrawEllipse(brush, null, new Point(cx + spread, cy), 1.6, 1.6);
        dc.DrawEllipse(brush, null, new Point(cx, cy - spread), 1.6, 1.6);
        dc.DrawEllipse(brush, null, new Point(cx, cy + spread), 1.6, 1.6);
    }

    private static void DrawDotMatrixBlock(DrawingContext dc, double startX, double startY, int cols, int rows, double step, double r, Brush brush)
    {
        for (int row = 0; row < rows; row++)
            for (int col = 0; col < cols; col++)
                dc.DrawEllipse(brush, null, new Point(startX + col * step, startY + row * step), r, r);
    }

    private static void DrawDottedCircle(DrawingContext dc, double cx, double cy, double radius, int count, double dotR, Brush brush)
    {
        for (int i = 0; i < count; i++)
        {
            double a = i * 2 * Math.PI / count;
            dc.DrawEllipse(brush, null, new Point(cx + Math.Cos(a) * radius, cy + Math.Sin(a) * radius), dotR, dotR);
        }
    }

    private static void DrawArc(DrawingContext dc, Pen pen, Point center, double rx, double ry, double startDeg, double endDeg)
    {
        double a1 = startDeg * Math.PI / 180.0;
        double a2 = endDeg * Math.PI / 180.0;
        var p1 = new Point(center.X + Math.Cos(a1) * rx, center.Y + Math.Sin(a1) * ry);
        var p2 = new Point(center.X + Math.Cos(a2) * rx, center.Y + Math.Sin(a2) * ry);
        bool largeArc = Math.Abs(endDeg - startDeg) > 180;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p1, false, false);
            ctx.ArcTo(p2, new Size(rx, ry), 0, largeArc, SweepDirection.Clockwise, true, false);
        }
        dc.DrawGeometry(null, pen, Freeze(g));
    }

    private static void DrawPolyline(DrawingContext dc, Pen pen, params (double x, double y)[] pts)
    {
        if (pts.Length < 2) return;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(pts[0].x, pts[0].y), false, false);
            for (int i = 1; i < pts.Length; i++)
                ctx.LineTo(new Point(pts[i].x, pts[i].y), true, true);
        }
        dc.DrawGeometry(null, pen, Freeze(g));
    }

    private static void DrawPolygon(DrawingContext dc, Pen pen, Brush? fill, params (double x, double y)[] pts)
    {
        if (pts.Length < 3) return;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(pts[0].x, pts[0].y), fill != null, true);
            for (int i = 1; i < pts.Length; i++)
                ctx.LineTo(new Point(pts[i].x, pts[i].y), true, true);
        }
        dc.DrawGeometry(fill, pen, Freeze(g));
    }

    private static Pen CreatePen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        if (freezable.CanFreeze) freezable.Freeze();
        return freezable;
    }

    private static Color Blend(Color a, Color b, double t)
    {
        byte r = (byte)(a.R + (b.R - a.R) * t);
        byte g = (byte)(a.G + (b.G - a.G) * t);
        byte bl = (byte)(a.B + (b.B - a.B) * t);
        return Color.FromArgb(a.A, r, g, bl);
    }
}
