using SkiaSharp;
using CheckScanningSwath.Models;

namespace CheckScanningSwath.Services
{
    public class SwathRenderer
    {
        // Colors
        private static readonly SKColor BgColor = new(17, 19, 24);   // matches XAML BgCanvas #111318
        private static readonly SKColor WaferFill = new(21, 24, 32);   // BgSurface #151820
        private static readonly SKColor SwathNormalColor = new(52, 152, 219, 77);
        private static readonly SKColor SwathReverseColor = new(243, 156, 18, 77);
        private static readonly SKColor SwathNormalStroke = new(52, 152, 219, 180);
        private static readonly SKColor SwathReverseStroke = new(243, 156, 18, 180);
        private static readonly SKColor EdgeExclusionColor = new(239, 68, 68, 89);
        private static readonly SKColor OutlineColor = new(60, 70, 90, 140);
        private static readonly SKColor ScaleColor = new(100, 110, 130, 100);
        private static readonly SKColor CrossColor = new(80, 90, 110, 80);

        // State
        public double Zoom { get; set; } = 0.001;
        public double PanX { get; set; }
        public double PanY { get; set; }
        public ParsedRecipe? CurrentRecipe { get; private set; }
        public bool NeedsFitToWindow { get; set; }

        private const double ZoomMin = 0.0001;
        private const double ZoomMax = 8.0;
        private const double ZoomFactor = 1.12;

        public void FitToWindow(int canvasW, int canvasH, double waferRadius)
        {
            Zoom = Math.Min(canvasW, canvasH) / (2.0 * waferRadius * 1.1);
            PanX = 0;
            PanY = 0;
        }

        public void ZoomAt(double screenX, double screenY, int canvasW, int canvasH, bool zoomIn)
        {
            double cx = canvasW / 2.0, cy = canvasH / 2.0;
            double wx = (screenX - cx) / Zoom - PanX;
            double wy = -(screenY - cy) / Zoom - PanY;
            double oldZoom = Zoom;
            Zoom = zoomIn ? Zoom * ZoomFactor : Zoom / ZoomFactor;
            Zoom = Math.Clamp(Zoom, ZoomMin, ZoomMax);
            PanX = (screenX - cx) / Zoom - wx;
            PanY = -(screenY - cy) / Zoom - wy;
        }

        public (double wx, double wy) ScreenToWafer(double sx, double sy, int cw, int ch)
        {
            double cx = cw / 2.0, cy = ch / 2.0;
            return ((sx - cx) / Zoom - PanX, -(sy - cy) / Zoom - PanY);
        }

        private (float sx, float sy) WaferToScreen(double wx, double wy, float cx, float cy)
        {
            return ((float)(cx + (wx + PanX) * Zoom), (float)(cy - (wy + PanY) * Zoom));
        }

        public static ParsedRecipe ParseRecipe(string json)
        {
            var parsed = new ParsedRecipe();
            RecipeRoot root;
            try { root = System.Text.Json.JsonSerializer.Deserialize<RecipeRoot>(json) ?? new(); }
            catch { return parsed; }

            var info = root.Info;
            if (info == null)
            {
                try
                {
                    info = System.Text.Json.JsonSerializer.Deserialize<RecipeInfo>(json);
                }
                catch { return parsed; }
            }
            if (info == null) return parsed;

            parsed.RawJson = json;
            parsed.DiePitch = info.WaferLayout?.DiePitch ?? new();
            parsed.EdgeExclusion = info.WaferLayout?.EdgeExclusion ?? 0;
            parsed.SwathWidth = info.ScanInfo?.SwathWidth ?? 5000;
            parsed.OverlapPx = info.ScanInfo?.DefaultOverlap ?? 50;
            parsed.ScanPixelSize = info.ScanInfo?.ScanPixelSize ?? parsed.SwathWidth / 100.0;
            parsed.OverlapUm = parsed.OverlapPx * parsed.ScanPixelSize;

            var swaths = info.SwathInfo ?? new();
            foreach (var s in swaths)
            {
                var area = s.ScanArea;
                if (area?.TopLeftWaferCoord == null || area.BottomRightWaferCoord == null) continue;
                parsed.Swaths.Add(new SwathData
                {
                    Direction = s.SwathDirection,
                    TlX = area.TopLeftWaferCoord.X,
                    TlY = area.TopLeftWaferCoord.Y,
                    BrX = area.BottomRightWaferCoord.X,
                    BrY = area.BottomRightWaferCoord.Y
                });
            }

            parsed.WaferSize = DetectWaferSize(parsed.Swaths);
            parsed.WaferRadius = parsed.WaferSize * 1000.0 / 2.0;
            return parsed;
        }

        private static int DetectWaferSize(List<SwathData> swaths)
        {
            // Match Python/JS logic exactly:
            //   Default = 300mm (12-inch).
            //   Only use 200mm (8-inch) when coordinates clearly fit within
            //   100000 µm radius AND at least one span > 50000 µm (indicating
            //   it was designed for 8-inch, not just a small 12-inch pattern).
            if (swaths.Count == 0) return 300;
            double maxAbs = 0, maxSpan = 0;
            foreach (var s in swaths)
            {
                maxAbs = Math.Max(maxAbs, Math.Max(Math.Abs(s.TlX), Math.Abs(s.TlY)));
                maxAbs = Math.Max(maxAbs, Math.Max(Math.Abs(s.BrX), Math.Abs(s.BrY)));
                maxSpan = Math.Max(maxSpan, Math.Abs(s.BrX - s.TlX));
                maxSpan = Math.Max(maxSpan, Math.Abs(s.BrY - s.TlY));
            }
            if (maxAbs > 100000) return 300;
            if (maxSpan > 50000) return 200;
            return 300;
        }

        public SKBitmap Render(int width, int height)
        {
            var bmp = new SKBitmap(width, height);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(BgColor);
            if (CurrentRecipe == null) return bmp;

            var r = CurrentRecipe;
            float cx = width / 2f, cy = height / 2f;
            float rPx = (float)(r.WaferRadius * Zoom);

            // Wafer center in SCREEN space (accounts for PanX/PanY)
            var (wcx, wcy) = WaferToScreen(0, 0, cx, cy);

            // Layer 2: Wafer disc
            using (var waferPaint = new SKPaint { IsAntialias = true, Color = WaferFill, Style = SKPaintStyle.Fill })
                canvas.DrawCircle(wcx, wcy, rPx, waferPaint);

            // Layer 3: Die Grid (clipped to wafer at its screen position)
            // DrawDieGrid needs screen center for coordinate transforms AND wafer center for clipping.
            DrawDieGrid(canvas, r, cx, cy, wcx, wcy, rPx, width, height);

            // Layer 4: Swath rectangles + arrows
            DrawSwaths(canvas, r, cx, cy);

            // Layer 5: Edge exclusion dashed ring
            DrawEdgeExclusion(canvas, r, wcx, wcy);

            // Layer 6: Wafer outline
            using (var outlinePaint = new SKPaint { IsAntialias = true, Color = OutlineColor, Style = SKPaintStyle.Stroke, StrokeWidth = 2 })
                canvas.DrawCircle(wcx, wcy, rPx, outlinePaint);

            // Layer 7: Notch (bottom of wafer, in wafer space)
            DrawNotch(canvas, r, wcx, wcy, rPx);

            // Layer 8: Scale marks + crosshair (relative to wafer center)
            DrawScaleMarks(canvas, r, wcx, wcy, rPx, width, height);

            // Layer 9: Wafer info overlay (bottom-left)
            DrawWaferInfo(canvas, r, width, height);

            return bmp;
        }

        private void DrawDieGrid(SKCanvas canvas, ParsedRecipe r, float scx, float scy,
            float wcx, float wcy, float rPx, int w, int h)
        {
            double dpW = r.DiePitch.Width, dpH = r.DiePitch.Height;
            if (dpW <= 0 || dpH <= 0) return;

            // Clip to wafer circle
            using var clipPath = new SKPath();
            clipPath.AddCircle(wcx, wcy, rPx);
            canvas.Save();
            canvas.ClipPath(clipPath, SKClipOperation.Intersect, true);

            // Grid boundaries snapped to die pitch (matching JS)
            double gridStartX = -Math.Ceiling(r.WaferRadius / dpW) * dpW;
            double gridEndX = Math.Ceiling(r.WaferRadius / dpW) * dpW;
            double gridStartY = -Math.Ceiling(r.WaferRadius / dpH) * dpH;
            double gridEndY = Math.Ceiling(r.WaferRadius / dpH) * dpH;

            // Uniform subtle cell fill (no checkerboard)
            using var cellPaint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(52, 152, 219, 10), // rgba(52,152,219,0.04)
                Style = SKPaintStyle.Fill
            };
            for (double dx = gridStartX; dx < gridEndX; dx += dpW)
            {
                for (double dy = gridStartY; dy < gridEndY; dy += dpH)
                {
                    var (sx1, sy1) = WaferToScreen(dx, dy, scx, scy);
                    var (sx2, sy2) = WaferToScreen(dx + dpW, dy + dpH, scx, scy);
                    canvas.DrawRect(sx1, sy1, sx2 - sx1, sy2 - sy1, cellPaint);
                }
            }

            // Grid lines
            using var gridPaint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(100, 116, 150, 102), // rgba(100,116,150,0.4)
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1
            };
            for (double dx = gridStartX; dx <= gridEndX; dx += dpW)
            {
                var (sx1, sy1) = WaferToScreen(dx, gridStartY, scx, scy);
                var (sx2, sy2) = WaferToScreen(dx, gridEndY, scx, scy);
                canvas.DrawLine(sx1, sy1, sx2, sy2, gridPaint);
            }
            for (double dy = gridStartY; dy <= gridEndY; dy += dpH)
            {
                var (sx1, sy1) = WaferToScreen(gridStartX, dy, scx, scy);
                var (sx2, sy2) = WaferToScreen(gridEndX, dy, scx, scy);
                canvas.DrawLine(sx1, sy1, sx2, sy2, gridPaint);
            }

            canvas.Restore();
        }

        private void DrawSwaths(SKCanvas canvas, ParsedRecipe r, float cx, float cy)
        {
            foreach (var sw in r.Swaths)
            {
                bool isNormal = sw.Direction == "Swath_Normal";
                var fillColor = isNormal ? SwathNormalColor : SwathReverseColor;
                var strokeColor = isNormal ? SwathNormalStroke : SwathReverseStroke;

                var (tlx, tly) = WaferToScreen(sw.TlX, sw.TlY, cx, cy);
                var (brx, bry) = WaferToScreen(sw.BrX, sw.BrY, cx, cy);
                float rectX = Math.Min(tlx, brx), rectY = Math.Min(tly, bry);
                float rectW = Math.Abs(brx - tlx), rectH = Math.Abs(bry - tly);

                using var fillP = new SKPaint { IsAntialias = true, Color = fillColor, Style = SKPaintStyle.Fill };
                canvas.DrawRect(rectX, rectY, rectW, rectH, fillP);
                using var strokeP = new SKPaint { IsAntialias = true, Color = strokeColor, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f };
                canvas.DrawRect(rectX, rectY, rectW, rectH, strokeP);

                // Direction arrows (equilateral triangles)
                if (rectH < 8 || rectW < 12) continue; // skip if too small
                float midX = rectX + rectW / 2f, midY = rectY + rectH / 2f;

                using var triPaint = new SKPaint { IsAntialias = true, Color = strokeColor, Style = SKPaintStyle.Fill };

                // Center triangle
                float centerSize = rectH * 0.48f;
                DrawArrow(canvas, triPaint, midX, midY, centerSize, isNormal);

                // Side triangles (left and right edges)
                float sideSize = rectH * 0.26f;
                float leftEdge = rectX + sideSize + 3f;
                float rightEdge = rectX + rectW - sideSize - 3f;
                DrawArrow(canvas, triPaint, leftEdge, midY, sideSize, isNormal);
                DrawArrow(canvas, triPaint, rightEdge, midY, sideSize, isNormal);
            }
        }

        /// <summary>Draws an equilateral triangle at (cx, cy). Size = height of triangle (base length).</summary>
        private static void DrawArrow(SKCanvas canvas, SKPaint paint,
            float cx, float cy, float size, bool pointRight)
        {
            float halfH = size / 2f;                           // vertical half-span
            float halfW = halfH * 0.866f;                       // horizontal half-span (halfH * √3/2)
            using var path = new SKPath();
            if (pointRight)
            {
                path.MoveTo(cx - halfW, cy - halfH);           // top-left
                path.LineTo(cx + halfW, cy);                   // tip (right)
                path.LineTo(cx - halfW, cy + halfH);           // bottom-left
            }
            else
            {
                path.MoveTo(cx + halfW, cy - halfH);           // top-right
                path.LineTo(cx - halfW, cy);                   // tip (left)
                path.LineTo(cx + halfW, cy + halfH);           // bottom-right
            }
            path.Close();
            canvas.DrawPath(path, paint);
        }

        private void DrawEdgeExclusion(SKCanvas canvas, ParsedRecipe r, float cx, float cy)
        {
            if (r.EdgeExclusion <= 0) return;
            float eePx = (float)((r.WaferRadius - r.EdgeExclusion) * Zoom);
            using var paint = new SKPaint
            {
                IsAntialias = true,
                Color = EdgeExclusionColor,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.5f,
                PathEffect = SKPathEffect.CreateDash(new[] { 6f, 8f }, 0)
            };
            canvas.DrawCircle(cx, cy, eePx, paint);
        }

        private void DrawNotch(SKCanvas canvas, ParsedRecipe r, float cx, float cy, float rPx)
        {
            // SEMI standard: depth 1mm (1000µm), angle 90° at bottom of wafer
            float notchDepthUm = 1000;
            float notchHalfWidthUm = 1000; // depth * tan(45°)
            float notchDepthPx = notchDepthUm * (float)Zoom;
            float notchHalfWidthPx = notchHalfWidthUm * (float)Zoom;

            if (notchDepthPx <= 0.5f || notchHalfWidthPx <= 0.5f) return;

            float notchEdgeY = cy + rPx;
            float notchTipY = notchEdgeY - notchDepthPx;
            float notchLeftX = cx - notchHalfWidthPx;
            float notchRightX = cx + notchHalfWidthPx;

            // "Cut out" notch by filling triangle with background color
            using var fillPaint = new SKPaint { IsAntialias = true, Color = BgColor, Style = SKPaintStyle.Fill };
            var path = new SKPath();
            path.MoveTo(notchLeftX, notchEdgeY);
            path.LineTo(notchRightX, notchEdgeY);
            path.LineTo(cx, notchTipY);
            path.Close();
            canvas.DrawPath(path, fillPaint);
            path.Dispose();

            // Draw notch outline (V-shaped line)
            using var outlinePaint = new SKPaint
            {
                IsAntialias = true,
                Color = OutlineColor,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2
            };
            var outlinePath = new SKPath();
            outlinePath.MoveTo(notchLeftX, notchEdgeY);
            outlinePath.LineTo(cx, notchTipY);
            outlinePath.LineTo(notchRightX, notchEdgeY);
            canvas.DrawPath(outlinePath, outlinePaint);
            outlinePath.Dispose();
        }

        private void DrawScaleMarks(SKCanvas canvas, ParsedRecipe r, float cx, float cy, float rPx, int w, int h)
        {
            // Crosshair
            float crossLen = Math.Min(w, h) * 0.03f;
            using var crossPaint = new SKPaint { IsAntialias = true, Color = CrossColor, Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f };
            canvas.DrawLine(cx - crossLen, cy, cx + crossLen, cy, crossPaint);
            canvas.DrawLine(cx, cy - crossLen, cx, cy + crossLen, crossPaint);
            canvas.DrawCircle(cx, cy, 3, new SKPaint { IsAntialias = true, Color = CrossColor, Style = SKPaintStyle.Fill });

            // ---- Tick styles ----
            using var tickPaint = new SKPaint { IsAntialias = true, Color = ScaleColor, Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
            using var hLabelPaint = new SKPaint { IsAntialias = true, Color = ScaleColor, TextSize = 10, TextAlign = SKTextAlign.Center };
            using var vLabelPaint = new SKPaint { IsAntialias = true, Color = ScaleColor, TextSize = 10, TextAlign = SKTextAlign.Left };

            float tickLen = 8;

            float zoom = (float)Zoom;
            int maxCount = (int)(r.WaferRadius / 50000);
            float stepUm = 50000f;              // 50mm per tick
            float stepPx = stepUm * zoom;

            // ============================================================
            // Horizontal ticks (above wafer) — label on top, tick below pointing down
            //   Layout (top→bottom): label → gap → tick start → tick end → wafer
            // ============================================================
            float hTickEndY = cy - rPx - 4;          // tick ends close to wafer edge
            float hTickBaseY = hTickEndY - tickLen;  // tick starts above
            float hLabelY = hTickBaseY - 4;          // label baseline above tick start

            for (float um = -maxCount * stepUm; um <= maxCount * stepUm + 0.5f; um += stepUm)
            {
                if (Math.Abs(um) < 0.5f) continue; // skip center

                float screenX = cx + um * zoom;
                if (screenX < 0 || screenX > w) continue;

                if (hLabelY - hLabelPaint.TextSize >= 0)
                    canvas.DrawText($"{um / 1000f:0}", screenX, hLabelY, hLabelPaint);

                if (hTickBaseY >= 0)
                    canvas.DrawLine(screenX, hTickBaseY, screenX, hTickEndY, tickPaint);
            }

            // ============================================================
            // Vertical ticks (right of wafer) — label on right, tick on left pointing left
            //   Layout (right→left): label ← gap ← tick start ← tick end ← wafer
            // ============================================================
            float vTickEndX = cx + rPx + 4;          // tick ends close to wafer edge
            float vTickBaseX = vTickEndX + tickLen;  // tick starts to the right
            float vLabelX = vTickBaseX + 4;          // label left-edge to the right of tick start

            for (float um = -maxCount * stepUm; um <= maxCount * stepUm + 0.5f; um += stepUm)
            {
                if (Math.Abs(um) < 0.5f) continue; // skip center

                float screenY = cy - um * zoom; // wafer Y+ is up → screen Y- is up
                if (screenY < 0 || screenY > h) continue;

                if (vTickBaseX <= w)
                    canvas.DrawLine(vTickBaseX, screenY, vTickEndX, screenY, tickPaint);

                if (vLabelX >= 0 && vLabelX <= w)
                {
                    float textY = screenY + vLabelPaint.TextSize / 2f - 2f;
                    canvas.DrawText($"{um / 1000f:0}", vLabelX, textY, vLabelPaint);
                }
            }
        }

        public void LoadRecipe(ParsedRecipe recipe) => CurrentRecipe = recipe;

        private void DrawWaferInfo(SKCanvas canvas, ParsedRecipe r, int w, int h)
        {
            // ── Layout constants ──
            const float padX = 40f, padY = 40f;          // equal margin from canvas edges
            const float rowH = 20f;                       // row height
            const float colGap = 14f;                     // gap between label column and value column
            const float innerPad = 16f;                   // padding inside the background box
            const float fontSize = 12f;
            const float cornerR = 6f;

            string[] labels = { "Wafer", "Swaths", "Swath Width", "Overlap", "Scan Pixel" };
            string[] values =
            {
                $"{r.WaferSize}mm",
                $"{r.Swaths.Count}",
                $"{r.SwathWidth:F0}\u00b5m",
                $"{r.OverlapPx}px ({r.OverlapUm:F1}\u00b5m)",
                $"{r.ScanPixelSize:F1}\u00b5m/px"
            };

            using var labelPaint = new SKPaint { IsAntialias = true, Color = new SKColor(150, 160, 180), TextSize = fontSize };
            using var valuePaint = new SKPaint { IsAntialias = true, Color = new SKColor(210, 220, 240), TextSize = fontSize };

            // Measure max label width for alignment
            float labelW = 0;
            foreach (var lb in labels)
            {
                float lw = labelPaint.MeasureText(lb);
                if (lw > labelW) labelW = lw;
            }

            // Measure max value width for box sizing
            float valueW = 0;
            foreach (var v in values)
            {
                float vw = valuePaint.MeasureText(v);
                if (vw > valueW) valueW = vw;
            }

            float boxW = innerPad * 2 + labelW + colGap + valueW;
            float boxH = innerPad * 2 + rowH * labels.Length;
            float boxX = padX;
            float boxY = h - padY - boxH;

            // ── Background ──
            using var bgPaint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(21, 24, 32, 210),
                Style = SKPaintStyle.Fill
            };
            canvas.DrawRoundRect(boxX, boxY, boxW, boxH, cornerR, cornerR, bgPaint);

            // ── Border ──
            using var borderPaint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(60, 70, 90, 120),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f
            };
            canvas.DrawRoundRect(boxX, boxY, boxW, boxH, cornerR, cornerR, borderPaint);

            // ── Text rows ──
            float textBaseY = boxY + innerPad + fontSize;  // baseline of first row
            for (int i = 0; i < labels.Length; i++)
            {
                float rowY = textBaseY + i * rowH;
                canvas.DrawText(labels[i],  boxX + innerPad,               rowY, labelPaint);
                canvas.DrawText(values[i], boxX + innerPad + labelW + colGap, rowY, valuePaint);
            }
        }
    }
}
