using Cutout3D.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Cutout3D.Services;

public class CutoutDetector
{
    /// <summary>
    /// Detects all floating cutouts (including dashed/dotted border outlines) from an image
    /// and returns smooth polygons in exact A4 millimeter coordinates.
    /// </summary>
    public (ImageLayoutInfo Layout, List<CutoutShape> Cutouts) Detect(byte[] imageBytes, DetectOptions options)
    {
        using var original = Image.Load<Rgba32>(imageBytes);
        int origW = original.Width;
        int origH = original.Height;

        var layout = ComputeLayout(origW, origH, options);

        // Downsample for fast, clean morphological processing while keeping ~0.15 mm/px resolution (max ~1600px)
        const int maxWorkDim = 1600;
        double workScale = 1.0;
        if (Math.Max(origW, origH) > maxWorkDim)
        {
            workScale = (double)maxWorkDim / Math.Max(origW, origH);
        }

        int w = Math.Max(1, (int)Math.Round(origW * workScale));
        int h = Math.Max(1, (int)Math.Round(origH * workScale));

        using var workImg = original.Clone(ctx =>
        {
            if (w != origW || h != origH)
                ctx.Resize(w, h, KnownResamplers.Bicubic);
        });

        double workMmPerPx = layout.ImageWidthMm / w;

        // 1. Check whether the image uses alpha transparency for its background.
        // If it does, ALL opaque pixels (including opaque white sticker padding!) belong to the cutout!
        int totalPixels = w * h;
        int transparentCount = 0;
        workImg.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    if (row[x].A < 128) transparentCount++;
                }
            }
        });

        bool hasAlphaBackground = transparentCount > totalPixels * 0.01;

        // Build foreground binary mask
        var mask = new bool[totalPixels];
        int whiteThresh = Math.Clamp(options.WhiteThreshold, 50, 254);

        workImg.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                int rowOffset = y * w;
                for (int x = 0; x < w; x++)
                {
                    Rgba32 p = row[x];
                    if (p.A < 128)
                    {
                        mask[rowOffset + x] = false;
                        continue;
                    }

                    if (hasAlphaBackground)
                    {
                        // Transparent PNG: keep ALL opaque pixels, including pure white padding!
                        mask[rowOffset + x] = true;
                        continue;
                    }

                    int minC = Math.Min(p.R, Math.Min(p.G, p.B));
                    int maxC = Math.Max(p.R, Math.Max(p.G, p.B));
                    int chroma = maxC - minC;
                    int lum = (p.R * 299 + p.G * 587 + p.B * 114) / 1000;

                    // Opaque background image: foreground is darker than threshold OR has noticeable color saturation
                    mask[rowOffset + x] = (lum < whiteThresh) || (chroma > 22 && minC < 245);
                }
            }
        });

        // 2. Determine morphological closing radius.
        // If AutoBridgeGap is enabled, measure the actual dash-to-dash spacing in the image so it works
        // equally well for a 14-cutout sheet (tiny dash gaps) AND a single zoomed-in cutout (wide dash gaps).
        double effectiveBridgeMm = options.AutoBridgeGap
            ? EstimateDashBridgeGapMm(mask, w, h, workMmPerPx, hasAlphaBackground ? 0.4 : options.BridgeGapMm)
            : options.BridgeGapMm;

        // BridgeGapMm is the maximum gap width to bridge, so circular dilation radius = effectiveBridgeMm / 2.
        double radiusPx = Math.Clamp((effectiveBridgeMm * 0.5) / workMmPerPx, 1.0, 90.0);
        int pad = (int)Math.Ceiling(radiusPx) + 3;
        int pw = w + 2 * pad;
        int ph = h + 2 * pad;

        var padded = new bool[pw * ph];
        for (int y = 0; y < h; y++)
        {
            Array.Copy(mask, y * w, padded, (y + pad) * pw + pad, w);
        }

        // 3. Exact Euclidean Dilation by radiusPx (bridges dashes of the dotted outline)
        var dilated = MorphDilate(padded, pw, ph, radiusPx);

        // 4. Flood-fill exterior background from border to fill all interior white halos & enclosed regions
        var filled = FillHoles(dilated, pw, ph);

        // 5. Exact Euclidean Erosion by radiusPx (restores exact dotted-line outer boundary)
        var closed = MorphErode(filled, pw, ph, radiusPx);

        // Unpad back to w x h
        var finalMask = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            Array.Copy(closed, (y + pad) * pw + pad, finalMask, y * w, w);
        }

        // 6. Connected components labeling
        var labels = new int[w * h];
        var compPixels = new List<(int Label, int Count, int StartX, int StartY)>();
        int nextLabel = 1;
        var queue = new Queue<int>();

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (!finalMask[idx] || labels[idx] != 0)
                    continue;

                int label = nextLabel++;
                int count = 0;
                labels[idx] = label;
                queue.Enqueue(idx);

                while (queue.Count > 0)
                {
                    int curr = queue.Dequeue();
                    count++;
                    int cx = curr % w;
                    int cy = curr / w;

                    // 4-connected neighbors
                    if (cx > 0) { int n = curr - 1; if (finalMask[n] && labels[n] == 0) { labels[n] = label; queue.Enqueue(n); } }
                    if (cx + 1 < w) { int n = curr + 1; if (finalMask[n] && labels[n] == 0) { labels[n] = label; queue.Enqueue(n); } }
                    if (cy > 0) { int n = curr - w; if (finalMask[n] && labels[n] == 0) { labels[n] = label; queue.Enqueue(n); } }
                    if (cy + 1 < h) { int n = curr + w; if (finalMask[n] && labels[n] == 0) { labels[n] = label; queue.Enqueue(n); } }
                }

                double areaMm2 = count * workMmPerPx * workMmPerPx;
                if (areaMm2 >= options.MinAreaMm2)
                {
                    compPixels.Add((label, count, x, y));
                }
            }
        }

        // 7. Trace outer boundary of each component, smooth, simplify, and convert to exact A4 mm coordinates
        var cutouts = new List<CutoutShape>();
        foreach (var comp in compPixels)
        {
            var rawContour = TraceOuterContour(labels, w, h, comp.Label, comp.StartX, comp.StartY);
            if (rawContour.Count < 6)
                continue;

            // Convert pixel coordinates to A4 page mm coordinates
            var polyMm = new List<Point2D>(rawContour.Count);
            foreach (var pt in rawContour)
            {
                double xMm = layout.ImageOffsetXMm + (pt.X + 0.5) * workMmPerPx;
                double yMm = layout.ImageOffsetYMm + (pt.Y + 0.5) * workMmPerPx;
                polyMm.Add(new Point2D(xMm, yMm));
            }

            // Simplify lightly first to remove collinear stair-step pixels
            polyMm = SimplifyClosedRdp(polyMm, Math.Max(0.08, options.SimplifyToleranceMm * 0.5));

            // Chaikin corner-cutting smoothing
            for (int iter = 0; iter < Math.Clamp(options.SmoothIterations, 0, 5); iter++)
            {
                polyMm = ChaikinSmoothClosed(polyMm);
            }

            // Final RDP simplification to keep vertex count clean and accurate
            polyMm = SimplifyClosedRdp(polyMm, Math.Max(0.05, options.SimplifyToleranceMm));

            if (polyMm.Count < 3)
                continue;

            var bounds = ComputeBounds(polyMm);
            double polyArea = Math.Abs(ComputeSignedArea(polyMm));
            if (polyArea < options.MinAreaMm2)
                continue;

            var eyelet = ComputeDefaultEyelet(polyMm, bounds, options);

            cutouts.Add(new CutoutShape
            {
                PolygonMm = polyMm,
                BoundsMm = bounds,
                AreaMm2 = Math.Round(polyArea, 1),
                Enabled = true,
                Eyelet = eyelet
            });
        }

        // 8. Sort cutouts in natural reading order (top-to-bottom rows, left-to-right within each row)
        cutouts = SortReadingOrder(cutouts);
        for (int i = 0; i < cutouts.Count; i++)
        {
            cutouts[i].Id = i + 1;
            cutouts[i].Name = $"Cutout_{i + 1:D2}";
        }

        return (layout, cutouts);
    }

    /// <summary>
    /// Automatically estimates the gap width (in mm) between dashes of a dotted cutout line
    /// by measuring nearest-neighbor spacing of small dash-like components in the foreground mask.
    /// </summary>
    private static double EstimateDashBridgeGapMm(bool[] mask, int w, int h, double workMmPerPx, double fallbackMm)
    {
        var visited = new bool[w * h];
        var queue = new Queue<int>();
        var dashes = new List<(double Cx, double Cy, double HalfLen)>();
        int maxDashPixels = Math.Max(120, (int)(w * h * 0.0015));
        int minCorePixels = Math.Max(400, (int)(w * h * 0.004));
        int largeCoreCount = 0;
        double maxDashDim = Math.Min(w, h) * 0.07;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (!mask[idx] || visited[idx]) continue;

                visited[idx] = true;
                queue.Enqueue(idx);
                int count = 0;
                int minX = x, maxX = x, minY = y, maxY = y;
                double sumX = 0, sumY = 0;

                while (queue.Count > 0)
                {
                    int curr = queue.Dequeue();
                    int cx = curr % w;
                    int cy = curr / w;
                    count++;
                    sumX += cx;
                    sumY += cy;
                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                    if (cy < minY) minY = cy;
                    if (cy > maxY) maxY = cy;

                    if (cx > 0) { int n = curr - 1; if (mask[n] && !visited[n]) { visited[n] = true; queue.Enqueue(n); } }
                    if (cx + 1 < w) { int n = curr + 1; if (mask[n] && !visited[n]) { visited[n] = true; queue.Enqueue(n); } }
                    if (cy > 0) { int n = curr - w; if (mask[n] && !visited[n]) { visited[n] = true; queue.Enqueue(n); } }
                    if (cy + 1 < h) { int n = curr + w; if (mask[n] && !visited[n]) { visited[n] = true; queue.Enqueue(n); } }
                }

                int bw = maxX - minX + 1;
                int bh = maxY - minY + 1;
                double diag = Math.Sqrt(bw * bw + bh * bh);
                if (count >= minCorePixels)
                {
                    largeCoreCount++;
                }
                else if (count >= 4 && count <= maxDashPixels && bw <= maxDashDim && bh <= maxDashDim)
                {
                    dashes.Add((sumX / count, sumY / count, diag * 0.5));
                }
            }
        }

        if (dashes.Count < 12)
            return fallbackMm;

        // Tightly packed multi-cutout sheets need a snug bridge so neighbors stay separate;
        // single or few zoomed-in cutouts can use a more generous bridge so wide dotted loops always close.
        bool isCrowdedSheet = largeCoreCount > 4;
        double diagFactor = isCrowdedSheet ? 0.85 : 0.70;
        double percentile = isCrowdedSheet ? 0.75 : 0.90;
        double safetyMult = isCrowdedSheet ? 1.15 : 1.55;

        // Sample up to 400 dashes evenly for O(1) fast nearest-neighbor estimation
        var sample = dashes;
        if (dashes.Count > 400)
        {
            sample = new List<(double, double, double)>(400);
            double step = (double)dashes.Count / 400.0;
            for (int i = 0; i < 400; i++)
                sample.Add(dashes[(int)(i * step)]);
        }

        var gapsPx = new List<double>(sample.Count);
        for (int i = 0; i < sample.Count; i++)
        {
            double bestGap = double.MaxValue;
            var a = sample[i];
            for (int j = 0; j < dashes.Count; j++)
            {
                var b = dashes[j];
                double dx = b.Cx - a.Cx;
                double dy = b.Cy - a.Cy;
                if (dx == 0 && dy == 0) continue;
                double centerDist = Math.Sqrt(dx * dx + dy * dy);
                double edgeGap = Math.Max(0.5, centerDist - (a.HalfLen + b.HalfLen) * diagFactor);
                if (edgeGap < bestGap)
                    bestGap = edgeGap;
            }
            if (bestGap < maxDashDim * 2.0)
                gapsPx.Add(bestGap);
        }

        if (gapsPx.Count < 8)
            return fallbackMm;

        gapsPx.Sort();
        double pPx = gapsPx[(int)(gapsPx.Count * percentile)];
        double estMm = pPx * safetyMult * workMmPerPx;
        return Math.Clamp(estMm, 0.5, 14.0);
    }

    public static ImageLayoutInfo ComputeLayout(int imgW, int imgH, DetectOptions options)
    {
        double usableW = Math.Max(10, options.PaperWidthMm - 2.0 * options.PageMarginMm);
        double usableH = Math.Max(10, options.PaperHeightMm - 2.0 * options.PageMarginMm);

        double scaleX = usableW / imgW;
        double scaleY = usableH / imgH;
        double mmPerPx = Math.Min(scaleX, scaleY);

        double widthMm = imgW * mmPerPx;
        double heightMm = imgH * mmPerPx;

        double offsetX = (options.PaperWidthMm - widthMm) / 2.0;
        double offsetY = (options.PaperHeightMm - heightMm) / 2.0;

        return new ImageLayoutInfo
        {
            ImageWidthPx = imgW,
            ImageHeightPx = imgH,
            PaperWidthMm = options.PaperWidthMm,
            PaperHeightMm = options.PaperHeightMm,
            ImageOffsetXMm = Math.Round(offsetX, 4),
            ImageOffsetYMm = Math.Round(offsetY, 4),
            ImageWidthMm = Math.Round(widthMm, 4),
            ImageHeightMm = Math.Round(heightMm, 4),
            MmPerPixel = mmPerPx
        };
    }

    /// <summary>
    /// Places the default Phase 2 eyelet just outside the topmost point of the cutout.
    /// </summary>
    private static EyeletConfig ComputeDefaultEyelet(List<Point2D> poly, Bounds2D bounds, DetectOptions options)
    {
        // Find the topmost point(s) within 1.5 mm of MinY to center nicely on flat tops (e.g. snowman hat)
        double topBand = bounds.MinY + 1.5;
        double sumX = 0;
        int count = 0;
        double minY = double.MaxValue;

        foreach (var p in poly)
        {
            if (p.Y <= topBand)
            {
                sumX += p.X;
                count++;
                if (p.Y < minY) minY = p.Y;
            }
        }

        double topX = count > 0 ? sumX / count : (bounds.MinX + bounds.MaxX) / 2.0;

        // Intersect vertical ray at topX with the actual contour so V-notches (bells, antlers, etc.)
        // attach the eyelet firmly to the real surface instead of floating above the notch.
        double surfaceY = double.PositiveInfinity;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            if ((a.X <= topX && b.X >= topX) || (b.X <= topX && a.X >= topX))
            {
                double dx = b.X - a.X;
                double y = Math.Abs(dx) < 1e-6 ? Math.Min(a.Y, b.Y) : a.Y + ((topX - a.X) / dx) * (b.Y - a.Y);
                if (y < surfaceY) surfaceY = y;
            }
        }
        double attachY = double.IsFinite(surfaceY) ? surfaceY : minY;

        double holeR = options.DefaultEyeletHoleMm / 2.0;

        // Place hole center outside attachY while outer ring overlaps firmly into the cutout
        double eyeletY = attachY - holeR - Math.Max(0.4, options.DefaultEyeletWallMm * 0.35);

        return new EyeletConfig
        {
            Enabled = options.DefaultEyeletEnabled,
            X = Math.Round(topX, 2),
            Y = Math.Round(eyeletY, 2),
            HoleDiameterMm = options.DefaultEyeletHoleMm,
            WallThicknessMm = options.DefaultEyeletWallMm
        };
    }

    private static List<CutoutShape> SortReadingOrder(List<CutoutShape> list)
    {
        if (list.Count <= 1) return list;

        // Group into rows where vertical centers overlap or are within half the average height
        double avgH = list.Average(c => c.BoundsMm.Height);
        var sortedByY = list.OrderBy(c => c.BoundsMm.MinY).ToList();
        var rows = new List<List<CutoutShape>>();

        foreach (var item in sortedByY)
        {
            double itemCy = (item.BoundsMm.MinY + item.BoundsMm.MaxY) / 2.0;
            var matchingRow = rows.FirstOrDefault(r =>
            {
                double rowCy = r.Average(x => (x.BoundsMm.MinY + x.BoundsMm.MaxY) / 2.0);
                return Math.Abs(itemCy - rowCy) < avgH * 0.45;
            });

            if (matchingRow != null)
                matchingRow.Add(item);
            else
                rows.Add(new List<CutoutShape> { item });
        }

        var result = new List<CutoutShape>(list.Count);
        foreach (var row in rows.OrderBy(r => r.Average(x => x.BoundsMm.MinY)))
        {
            result.AddRange(row.OrderBy(x => x.BoundsMm.MinX));
        }
        return result;
    }

    // -------------------------------------------------------------------------
    // Exact O(W*H) Euclidean Distance Transform (Felzenszwalb & Huttenlocher)
    // for exact circular morphological dilation & erosion
    // -------------------------------------------------------------------------

    private static bool[] MorphDilate(bool[] src, int w, int h, double radius)
    {
        var distSq = ComputeSquaredDistanceTransform(src, w, h, targetValue: true);
        double rSq = radius * radius;
        var dst = new bool[w * h];
        for (int i = 0; i < dst.Length; i++)
            dst[i] = distSq[i] <= rSq;
        return dst;
    }

    private static bool[] MorphErode(bool[] src, int w, int h, double radius)
    {
        var distSq = ComputeSquaredDistanceTransform(src, w, h, targetValue: false);
        double rSq = radius * radius;
        var dst = new bool[w * h];
        for (int i = 0; i < dst.Length; i++)
            dst[i] = distSq[i] > rSq;
        return dst;
    }

    private static float[] ComputeSquaredDistanceTransform(bool[] mask, int w, int h, bool targetValue)
    {
        const float INF = 1e12f;
        var grid = new float[w * h];
        for (int i = 0; i < grid.Length; i++)
            grid[i] = mask[i] == targetValue ? 0f : INF;

        int maxDim = Math.Max(w, h);
        var f = new float[maxDim];
        var d = new float[maxDim];
        var v = new int[maxDim];
        var z = new float[maxDim + 1];

        // Transform along columns
        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++)
                f[y] = grid[y * w + x];

            DistanceTransform1D(f, d, v, z, h);

            for (int y = 0; y < h; y++)
                grid[y * w + x] = d[y];
        }

        // Transform along rows
        for (int y = 0; y < h; y++)
        {
            int rowOffset = y * w;
            for (int x = 0; x < w; x++)
                f[x] = grid[rowOffset + x];

            DistanceTransform1D(f, d, v, z, w);

            for (int x = 0; x < w; x++)
                grid[rowOffset + x] = d[x];
        }

        return grid;
    }

    private static void DistanceTransform1D(float[] f, float[] d, int[] v, float[] z, int n)
    {
        int k = 0;
        v[0] = 0;
        z[0] = float.NegativeInfinity;
        z[1] = float.PositiveInfinity;

        for (int q = 1; q < n; q++)
        {
            float fq = f[q];
            float s = ((fq + q * q) - (f[v[k]] + v[k] * v[k])) / (2f * (q - v[k]));
            while (s <= z[k])
            {
                k--;
                s = ((fq + q * q) - (f[v[k]] + v[k] * v[k])) / (2f * (q - v[k]));
            }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = float.PositiveInfinity;
        }

        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
                k++;
            int dx = q - v[k];
            d[q] = dx * dx + f[v[k]];
        }
    }

    private static bool[] FillHoles(bool[] src, int w, int h)
    {
        var exterior = new bool[w * h];
        var queue = new Queue<int>();

        void TrySeed(int x, int y)
        {
            int idx = y * w + x;
            if (!src[idx] && !exterior[idx])
            {
                exterior[idx] = true;
                queue.Enqueue(idx);
            }
        }

        for (int x = 0; x < w; x++) { TrySeed(x, 0); TrySeed(x, h - 1); }
        for (int y = 0; y < h; y++) { TrySeed(0, y); TrySeed(w - 1, y); }

        while (queue.Count > 0)
        {
            int curr = queue.Dequeue();
            int cx = curr % w;
            int cy = curr / w;

            if (cx > 0) { int n = curr - 1; if (!src[n] && !exterior[n]) { exterior[n] = true; queue.Enqueue(n); } }
            if (cx + 1 < w) { int n = curr + 1; if (!src[n] && !exterior[n]) { exterior[n] = true; queue.Enqueue(n); } }
            if (cy > 0) { int n = curr - w; if (!src[n] && !exterior[n]) { exterior[n] = true; queue.Enqueue(n); } }
            if (cy + 1 < h) { int n = curr + w; if (!src[n] && !exterior[n]) { exterior[n] = true; queue.Enqueue(n); } }
        }

        var filled = new bool[w * h];
        for (int i = 0; i < filled.Length; i++)
            filled[i] = !exterior[i];
        return filled;
    }

    // -------------------------------------------------------------------------
    // Moore-Neighbor Outer Contour Tracing
    // -------------------------------------------------------------------------

    private static List<(int X, int Y)> TraceOuterContour(int[] labels, int w, int h, int targetLabel, int startX, int startY)
    {
        // Clockwise 8-neighborhood starting from West (index 0)
        ReadOnlySpan<int> dx = stackalloc int[] { -1, -1, 0, 1, 1, 1, 0, -1 };
        ReadOnlySpan<int> dy = stackalloc int[] { 0, -1, -1, -1, 0, 1, 1, 1 };

        var contour = new List<(int X, int Y)>();
        int cx = startX;
        int cy = startY;
        // Since (startX, startY) is the first pixel found in row-major scan, its West neighbor is guaranteed outside
        int backDir = 0; // West

        int maxSteps = w * h * 2;
        int steps = 0;
        int firstDir = -1;

        while (steps++ < maxSteps)
        {
            contour.Add((cx, cy));

            int searchDir = (backDir + 1) & 7;
            bool found = false;
            int nextX = cx, nextY = cy, nextDir = 0;

            for (int i = 0; i < 8; i++)
            {
                int dir = (searchDir + i) & 7;
                int nx = cx + dx[dir];
                int ny = cy + dy[dir];
                if (nx >= 0 && nx < w && ny >= 0 && ny < h && labels[ny * w + nx] == targetLabel)
                {
                    nextX = nx;
                    nextY = ny;
                    nextDir = dir;
                    found = true;
                    break;
                }
            }

            if (!found)
                break;

            if (firstDir < 0)
                firstDir = nextDir;
            else if (cx == startX && cy == startY && nextDir == firstDir && contour.Count > 2)
            {
                contour.RemoveAt(contour.Count - 1);
                break;
            }

            // The backtrack direction from the new pixel back to the previous pixel
            backDir = (nextDir + 4) & 7;
            cx = nextX;
            cy = nextY;
        }

        return contour;
    }

    // -------------------------------------------------------------------------
    // Polygon Smoothing (Chaikin) & Simplification (Ramer-Douglas-Peucker)
    // -------------------------------------------------------------------------

    private static List<Point2D> ChaikinSmoothClosed(List<Point2D> pts)
    {
        int n = pts.Count;
        if (n < 3) return pts;
        var res = new List<Point2D>(n * 2);
        for (int i = 0; i < n; i++)
        {
            var p0 = pts[i];
            var p1 = pts[(i + 1) % n];
            res.Add(new Point2D(0.75 * p0.X + 0.25 * p1.X, 0.75 * p0.Y + 0.25 * p1.Y));
            res.Add(new Point2D(0.25 * p0.X + 0.75 * p1.X, 0.25 * p0.Y + 0.75 * p1.Y));
        }
        return res;
    }

    private static List<Point2D> SimplifyClosedRdp(List<Point2D> pts, double epsilon)
    {
        int n = pts.Count;
        if (n <= 4) return pts;

        // Split closed ring at the pair of farthest points for symmetric RDP
        int idxA = 0;
        int idxB = n / 2;
        double maxDistSq = -1;
        for (int i = 1; i < n; i++)
        {
            double dx = pts[i].X - pts[0].X;
            double dy = pts[i].Y - pts[0].Y;
            double dSq = dx * dx + dy * dy;
            if (dSq > maxDistSq) { maxDistSq = dSq; idxB = i; }
        }

        var half1 = new List<Point2D>();
        for (int i = idxA; i <= idxB; i++) half1.Add(pts[i]);

        var half2 = new List<Point2D>();
        for (int i = idxB; i < n; i++) half2.Add(pts[i]);
        half2.Add(pts[idxA]);

        var simp1 = RdpOpen(half1, epsilon);
        var simp2 = RdpOpen(half2, epsilon);

        var combined = new List<Point2D>(simp1.Count + simp2.Count - 2);
        for (int i = 0; i < simp1.Count - 1; i++) combined.Add(simp1[i]);
        for (int i = 0; i < simp2.Count - 1; i++) combined.Add(simp2[i]);

        return combined;
    }

    private static List<Point2D> RdpOpen(List<Point2D> pts, double epsilon)
    {
        int n = pts.Count;
        if (n <= 2) return pts;

        double maxDist = 0;
        int index = 0;
        var a = pts[0];
        var b = pts[n - 1];

        for (int i = 1; i < n - 1; i++)
        {
            double dist = PerpendicularDistance(pts[i], a, b);
            if (dist > maxDist)
            {
                maxDist = dist;
                index = i;
            }
        }

        if (maxDist > epsilon)
        {
            var left = RdpOpen(pts.GetRange(0, index + 1), epsilon);
            var right = RdpOpen(pts.GetRange(index, n - index), epsilon);
            var res = new List<Point2D>(left.Count + right.Count - 1);
            res.AddRange(left.GetRange(0, left.Count - 1));
            res.AddRange(right);
            return res;
        }
        else
        {
            return new List<Point2D> { a, b };
        }
    }

    private static double PerpendicularDistance(Point2D p, Point2D a, Point2D b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-12)
            return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        return Math.Abs(dy * p.X - dx * p.Y + b.X * a.Y - b.Y * a.X) / Math.Sqrt(lenSq);
    }

    public static Bounds2D ComputeBounds(List<Point2D> pts)
    {
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in pts)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        return new Bounds2D(Math.Round(minX, 3), Math.Round(minY, 3), Math.Round(maxX, 3), Math.Round(maxY, 3));
    }

    public static double ComputeSignedArea(List<Point2D> pts)
    {
        double area = 0;
        int n = pts.Count;
        for (int i = 0; i < n; i++)
        {
            var p0 = pts[i];
            var p1 = pts[(i + 1) % n];
            area += (p0.X * p1.Y - p1.X * p0.Y);
        }
        return area * 0.5;
    }
}
