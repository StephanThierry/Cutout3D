using System.Globalization;
using System.Text;
using Clipper2Lib;
using Cutout3D.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;

namespace Cutout3D.Services;

/// <summary>
/// Pure-C# exact-millimeter PDF 1.4 generator for A4 printing (210 x 297 mm)
/// with X/Y printer calibration compensation and built-in verification rulers.
/// </summary>
public class PdfGenerator
{
    private const double MmToPt = 72.0 / 25.4;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public byte[] GenerateCutoutA4Pdf(
        byte[] originalImageBytes,
        ImageLayoutInfo layout,
        List<CutoutShape> cutouts,
        ExportPdfRequest request)
    {
        var cal = request.Calibration ?? new CalibrationProfile();
        double scaleX = Math.Clamp(cal.PdfScaleX, 0.90, 1.10);
        double scaleY = Math.Clamp(cal.PdfScaleY, 0.90, 1.10);
        double userScale = Math.Clamp(request.ScalePercent, 10.0, 300.0) / 100.0;

        // Flatten image onto white background and encode as high-quality RGB JPEG for PDF /DCTDecode
        var (jpegBytes, imgW, imgH) = EncodeRgbJpeg(originalImageBytes);

        double pageW = layout.PaperWidthMm;
        double pageH = layout.PaperHeightMm;
        double pageWPt = pageW * MmToPt;
        double pageHPt = pageH * MmToPt;

        // Apply user print scale + calibration scaling centered on the A4 sheet
        double drawW = layout.ImageWidthMm * userScale * scaleX;
        double drawH = layout.ImageHeightMm * userScale * scaleY;
        double drawX = (pageW - drawW) / 2.0;
        double drawYTop = (pageH - drawH) / 2.0;
        double drawYBottom = pageH - drawYTop - drawH;

        var cs = new StringBuilder();
        double cx = pageW / 2.0;
        double cy = pageH / 2.0;
        var disabledIds = request.Cutouts?.Where(c => !c.Enabled).Select(c => c.Id).ToHashSet() ?? new HashSet<int>();
        bool hasDisabled = disabledIds.Count > 0 && cutouts.Count > 0;

        // 1. Place the image at exact calibrated millimeter coordinates.
        // If any cutouts are deselected, clip the PDF image to only the enabled cutouts (+1.5 mm pad so dotted lines stay crisp).
        cs.AppendLine("q");
        if (hasDisabled)
        {
            var clipPaths = new Paths64();
            const double clipScale = 1000.0;
            foreach (var cutout in cutouts)
            {
                if (disabledIds.Contains(cutout.Id) || cutout.PolygonMm.Count < 3)
                    continue;

                var path = new Path64(cutout.PolygonMm.Count);
                foreach (var p in cutout.PolygonMm)
                {
                    double px = cx + (p.X - cx) * userScale * scaleX;
                    double py = cy + (p.Y - cy) * userScale * scaleY;
                    path.Add(new Point64((long)Math.Round(px * clipScale), (long)Math.Round(py * clipScale)));
                }
                clipPaths.Add(path);
            }

            if (clipPaths.Count > 0)
            {
                var padded = Clipper.InflatePaths(clipPaths, 1.5 * clipScale, JoinType.Round, EndType.Polygon, 2.0);
                foreach (var ring in padded)
                {
                    if (ring.Count < 3) continue;
                    for (int i = 0; i < ring.Count; i++)
                    {
                        double xPt = (ring[i].X / clipScale) * MmToPt;
                        double yPt = (pageH - (ring[i].Y / clipScale)) * MmToPt;
                        cs.AppendLine(i == 0 ? $"{F(xPt)} {F(yPt)} m" : $"{F(xPt)} {F(yPt)} l");
                    }
                    cs.AppendLine("h");
                }
                cs.AppendLine("W n");
            }
            else
            {
                // All cutouts disabled: clip to empty region so nothing prints
                cs.AppendLine("0 0 0 0 re W n");
            }
        }
        cs.AppendLine($"{F(drawW * MmToPt)} 0 0 {F(drawH * MmToPt)} {F(drawX * MmToPt)} {F(drawYBottom * MmToPt)} cm");
        cs.AppendLine("/Im1 Do");
        cs.AppendLine("Q");

        // 2. Optional faint magenta cutout outlines (useful for images without dotted lines)
        if (request.DrawCutoutOutlines && cutouts.Count > 0)
        {
            cs.AppendLine("q");
            cs.AppendLine("0.85 0.1 0.55 RG");
            cs.AppendLine("0.4 w");
            cs.AppendLine("[3 2] 0 d");

            foreach (var cutout in cutouts)
            {
                if (disabledIds.Contains(cutout.Id) || cutout.PolygonMm.Count < 3)
                    continue;

                for (int i = 0; i < cutout.PolygonMm.Count; i++)
                {
                    var p = cutout.PolygonMm[i];
                    double px = (cx + (p.X - cx) * userScale * scaleX) * MmToPt;
                    double py = (pageH - (cy + (p.Y - cy) * userScale * scaleY)) * MmToPt;
                    cs.AppendLine(i == 0 ? $"{F(px)} {F(py)} m" : $"{F(px)} {F(py)} l");
                }
                cs.AppendLine("s");
            }
            cs.AppendLine("Q");
        }

        // 3. Built-in 100 mm verification ruler in bottom margin + 50 mm vertical check bar on right margin
        if (request.DrawVerificationRuler)
        {
            cs.AppendLine("q");
            cs.AppendLine("0.25 0.25 0.25 RG");
            cs.AppendLine("0.25 0.25 0.25 rg");
            cs.AppendLine("0.45 w");

            // Horizontal 100 mm bar at bottom margin (y = 5.5 mm from bottom edge)
            double barLenMm = 100.0 * scaleX;
            double barX0 = (pageW - barLenMm) / 2.0;
            double barY = 5.5; // from bottom in mm
            DrawLineMm(cs, barX0, barY, barX0 + barLenMm, barY);

            for (int t = 0; t <= 100; t += 10)
            {
                double tx = barX0 + t * scaleX;
                double tickH = (t == 0 || t == 50 || t == 100) ? 2.4 : 1.3;
                DrawLineMm(cs, tx, barY, tx, barY + tickH);
            }

            string calNote = (Math.Abs(scaleX - 1.0) > 0.0001 || Math.Abs(scaleY - 1.0) > 0.0001)
                ? $"Cal: X={(scaleX * 100):0.00}% Y={(scaleY * 100):0.00}%"
                : "Cal: 100.00%";

            DrawTextMm(cs, barX0, barY - 3.2, 6.5,
                $"100 mm CHECK BAR  |  PRINT AT 100%  |  Scale: {request.ScalePercent:0.#}%  |  {calNote}");

            // Vertical 50 mm check bar on right margin (x = pageW - 5.5 mm)
            double vX = pageW - 5.5;
            double vY0 = (pageH - 50.0 * scaleY) / 2.0;
            DrawLineMm(cs, vX, vY0, vX, vY0 + 50.0 * scaleY);
            for (int t = 0; t <= 50; t += 10)
            {
                double ty = vY0 + t * scaleY;
                double tickW = (t == 0 || t == 50) ? 2.4 : 1.3;
                DrawLineMm(cs, vX - tickW, ty, vX, ty);
            }

            cs.AppendLine("Q");
        }

        return BuildPdfDocument(pageWPt, pageHPt, cs.ToString(), jpegBytes, imgW, imgH);
    }

    /// <summary>
    /// Generates an unscaled 1:1 A4 calibration sheet with a 150x150 mm precision frame & ruler grid
    /// designed to match the 3D calibration gauge.
    /// </summary>
    public byte[] GenerateCalibrationPdf(double targetSizeMm = 150.0)
    {
        const double pageW = 210.0;
        const double pageH = 297.0;
        double pageWPt = pageW * MmToPt;
        double pageHPt = pageH * MmToPt;

        double left = (pageW - targetSizeMm) / 2.0;
        double bottom = (pageH - targetSizeMm) / 2.0;
        double right = left + targetSizeMm;
        double top = bottom + targetSizeMm;

        var cs = new StringBuilder();

        // Title banner
        cs.AppendLine("0.1 0.1 0.1 rg");
        DrawTextMm(cs, 15, pageH - 20, 14, "CUTOUT3D - 2D / 3D SCALE CALIBRATION SHEET");
        DrawTextMm(cs, 15, pageH - 27, 9.5, "IMPORTANT: Print on A4 at 100% / Actual Size (disable Fit-to-Page / Shrink-to-Margins).");
        DrawTextMm(cs, 15, pageH - 33, 8.5, $"Target outer square: {targetSizeMm:0.0} mm x {targetSizeMm:0.0} mm   |   Inner dashed square: 100.0 mm x 100.0 mm");

        // Outer target square (thick crisp line)
        cs.AppendLine("q");
        cs.AppendLine("0 0 0 RG");
        cs.AppendLine("0.6 w");
        DrawRectMm(cs, left, bottom, targetSizeMm, targetSizeMm);
        cs.AppendLine("Q");

        // Origin corner triangle at bottom-left (matches 3D gauge origin gusset!)
        cs.AppendLine("q");
        cs.AppendLine("0.15 0.15 0.15 rg");
        cs.AppendLine($"{F((left + 8) * MmToPt)} {F((bottom + 8) * MmToPt)} m");
        cs.AppendLine($"{F((left + 20) * MmToPt)} {F((bottom + 8) * MmToPt)} l");
        cs.AppendLine($"{F((left + 8) * MmToPt)} {F((bottom + 20) * MmToPt)} l");
        cs.AppendLine("f");
        cs.AppendLine("Q");
        DrawTextMm(cs, left + 22, bottom + 9.5, 7.5, "ORIGIN (0,0) - Align 3D gauge corner here");

        // 8 mm inner frame outline (matches the 3D calibration gauge's 8 mm wide border!)
        cs.AppendLine("q");
        cs.AppendLine("0.65 0.65 0.65 RG");
        cs.AppendLine("0.35 w");
        DrawRectMm(cs, left + 8, bottom + 8, targetSizeMm - 16, targetSizeMm - 16);
        cs.AppendLine("Q");

        // 100 mm inner reference square (anchored at bottom-left origin)
        if (targetSizeMm >= 120)
        {
            cs.AppendLine("q");
            cs.AppendLine("0.35 0.35 0.35 RG");
            cs.AppendLine("0.4 w");
            cs.AppendLine("[4 3] 0 d");
            DrawRectMm(cs, left, bottom, 100.0, 100.0);
            cs.AppendLine("Q");
            DrawTextMm(cs, left + 101.5, bottom + 96, 7.5, "100.0 mm");
        }

        // Millimeter ruler ticks along bottom (X) and left (Y) edges
        cs.AppendLine("q");
        cs.AppendLine("0 0 0 RG");
        cs.AppendLine("0.35 w");
        for (int mm = 0; mm <= (int)targetSizeMm; mm += 5)
        {
            double len = (mm % 50 == 0) ? 5.0 : (mm % 10 == 0 ? 3.2 : 1.6);
            // Bottom edge X ticks (outside)
            DrawLineMm(cs, left + mm, bottom - len, left + mm, bottom);
            // Left edge Y ticks (outside)
            DrawLineMm(cs, left - len, bottom + mm, left, bottom + mm);

            if (mm % 50 == 0)
            {
                DrawTextMm(cs, left + mm - 2.5, bottom - 9.0, 7.0, $"{mm}");
                DrawTextMm(cs, left - 12.5, bottom + mm - 1.2, 7.0, $"{mm}");
            }
        }
        cs.AppendLine("Q");

        // Center crosshairs
        double cx = pageW / 2.0;
        double cy = pageH / 2.0;
        cs.AppendLine("q");
        cs.AppendLine("0.4 0.4 0.4 RG");
        cs.AppendLine("0.35 w");
        DrawLineMm(cs, cx - 8, cy, cx + 8, cy);
        DrawLineMm(cs, cx, cy - 8, cx, cy + 8);
        cs.AppendLine("Q");

        // Dimension labels
        DrawTextMm(cs, cx - 22, bottom - 15.5, 9.0, $"<--- Measure X ({targetSizeMm:0.0} mm) --->");
        DrawTextMm(cs, left - 20, top + 4.0, 9.0, $"Measure Y ({targetSizeMm:0.0} mm) ^");

        // Step-by-step calibration guide in footer
        DrawTextMm(cs, 15, 42, 9.0, "HOW TO CALIBRATE:");
        DrawTextMm(cs, 15, 35, 8.2, "1. Print this A4 sheet on your Brother laser printer at 100% / Actual Size (no scaling).");
        DrawTextMm(cs, 15, 29, 8.2, "2. Optionally print calibration_3d.3mf on your Bambu Lab printer and place it directly over the frame above.");
        DrawTextMm(cs, 15, 23, 8.2, $"3. Measure the printed outer square width (X) and height (Y) in mm (nominal {targetSizeMm:0.0} mm).");
        DrawTextMm(cs, 15, 17, 8.2, "4. Enter Measured 2D X/Y (and Measured 3D X/Y if measured) into Cutout3D's Calibration tab and click Save.");

        return BuildPdfDocument(pageWPt, pageHPt, cs.ToString(), null, 0, 0);
    }

    private static (byte[] JpegBytes, int Width, int Height) EncodeRgbJpeg(byte[] imageBytes)
    {
        using var img = Image.Load<Rgba32>(imageBytes);
        int w = img.Width;
        int h = img.Height;

        // Composite onto pure white so transparent PNGs print cleanly
        using var rgb = new Image<Rgb24>(w, h, new Rgb24(255, 255, 255));
        img.ProcessPixelRows(rgb, (srcAcc, dstAcc) =>
        {
            for (int y = 0; y < h; y++)
            {
                var srcRow = srcAcc.GetRowSpan(y);
                var dstRow = dstAcc.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    var p = srcRow[x];
                    if (p.A == 255)
                    {
                        dstRow[x] = new Rgb24(p.R, p.G, p.B);
                    }
                    else if (p.A > 0)
                    {
                        int a = p.A;
                        int inv = 255 - a;
                        byte r = (byte)((p.R * a + 255 * inv) / 255);
                        byte g = (byte)((p.G * a + 255 * inv) / 255);
                        byte b = (byte)((p.B * a + 255 * inv) / 255);
                        dstRow[x] = new Rgb24(r, g, b);
                    }
                }
            }
        });

        using var ms = new MemoryStream();
        rgb.SaveAsJpeg(ms, new JpegEncoder
        {
            Quality = 95,
            ColorType = JpegEncodingColor.Rgb
        });
        return (ms.ToArray(), w, h);
    }

    private static void DrawLineMm(StringBuilder sb, double x1, double y1, double x2, double y2)
    {
        sb.AppendLine($"{F(x1 * MmToPt)} {F(y1 * MmToPt)} m {F(x2 * MmToPt)} {F(y2 * MmToPt)} l S");
    }

    private static void DrawRectMm(StringBuilder sb, double x, double y, double w, double h)
    {
        sb.AppendLine($"{F(x * MmToPt)} {F(y * MmToPt)} {F(w * MmToPt)} {F(h * MmToPt)} re S");
    }

    private static void DrawTextMm(StringBuilder sb, double xMm, double yMm, double fontSizePt, string text)
    {
        string escaped = text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
        sb.AppendLine($"BT /F1 {F(fontSizePt)} Tf {F(xMm * MmToPt)} {F(yMm * MmToPt)} Td ({escaped}) Tj ET");
    }

    private static string F(double v) => v.ToString("0.####", Inv);

    private static byte[] BuildPdfDocument(
        double pageWPt,
        double pageHPt,
        string contentStream,
        byte[]? jpegBytes,
        int imgW,
        int imgH)
    {
        using var ms = new MemoryStream();
        var offsets = new List<long>();

        void WriteAscii(string s)
        {
            var b = Encoding.ASCII.GetBytes(s);
            ms.Write(b, 0, b.Length);
        }

        void BeginObj(int id)
        {
            offsets.Add(ms.Position);
            WriteAscii($"{id} 0 obj\n");
        }

        void EndObj() => WriteAscii("endobj\n");

        // Header
        WriteAscii("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");

        // 1: Catalog
        BeginObj(1);
        WriteAscii("<< /Type /Catalog /Pages 2 0 R >>\n");
        EndObj();

        // 2: Pages
        BeginObj(2);
        WriteAscii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>\n");
        EndObj();

        // 3: Page
        BeginObj(3);
        string xobj = jpegBytes != null ? " /XObject << /Im1 6 0 R >>" : "";
        WriteAscii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(pageWPt)} {F(pageHPt)}] /Resources << /Font << /F1 4 0 R >>{xobj} >> /Contents 5 0 R >>\n");
        EndObj();

        // 4: Standard Helvetica font
        BeginObj(4);
        WriteAscii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\n");
        EndObj();

        // 5: Content stream
        var contentBytes = Encoding.ASCII.GetBytes(contentStream);
        BeginObj(5);
        WriteAscii($"<< /Length {contentBytes.Length} >>\nstream\n");
        ms.Write(contentBytes, 0, contentBytes.Length);
        WriteAscii("\nendstream\n");
        EndObj();

        // 6: Optional JPEG Image XObject
        if (jpegBytes != null)
        {
            BeginObj(6);
            WriteAscii($"<< /Type /XObject /Subtype /Image /Width {imgW} /Height {imgH} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpegBytes.Length} >>\nstream\n");
            ms.Write(jpegBytes, 0, jpegBytes.Length);
            WriteAscii("\nendstream\n");
            EndObj();
        }

        // Cross-reference table
        long xrefPos = ms.Position;
        WriteAscii($"xref\n0 {offsets.Count + 1}\n");
        WriteAscii("0000000000 65535 f \n");
        foreach (long off in offsets)
        {
            WriteAscii($"{off:D10} 00000 n \n");
        }

        WriteAscii($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return ms.ToArray();
    }
}
