using Clipper2Lib;
using Cutout3D.Models;

namespace Cutout3D.Services;

public record struct Vec3(float X, float Y, float Z);
public record struct Tri(int A, int B, int C);

public class Mesh3D
{
    public string Name { get; set; } = "Cutout";
    public List<Vec3> Vertices { get; } = new();
    public List<Tri> Triangles { get; } = new();

    public (float MinX, float MinY, float MaxX, float MaxY, float MinZ, float MaxZ) GetBounds()
    {
        if (Vertices.Count == 0) return (0, 0, 0, 0, 0, 0);
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        foreach (var v in Vertices)
        {
            if (v.X < minX) minX = v.X;
            if (v.Y < minY) minY = v.Y;
            if (v.Z < minZ) minZ = v.Z;
            if (v.X > maxX) maxX = v.X;
            if (v.Y > maxY) maxY = v.Y;
            if (v.Z > maxZ) maxZ = v.Z;
        }
        return (minX, minY, maxX, maxY, minZ, maxZ);
    }

    public void Translate(float dx, float dy, float dz)
    {
        for (int i = 0; i < Vertices.Count; i++)
        {
            var v = Vertices[i];
            Vertices[i] = new Vec3(v.X + dx, v.Y + dy, v.Z + dz);
        }
    }

    public void Append(Mesh3D other, float dx = 0, float dy = 0, float dz = 0)
    {
        int offset = Vertices.Count;
        foreach (var v in other.Vertices)
            Vertices.Add(new Vec3(v.X + dx, v.Y + dy, v.Z + dz));
        foreach (var t in other.Triangles)
            Triangles.Add(new Tri(t.A + offset, t.B + offset, t.C + offset));
    }
}

public class PlacedMesh
{
    public Mesh3D Mesh { get; set; } = new();
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
}

public class MeshGenerator
{
    /// <summary>
    /// Builds 3D meshes for all enabled cutouts and arranges them on the build plate.
    /// </summary>
    public List<PlacedMesh> BuildPlateMeshes(
        ImageLayoutInfo layout,
        List<CutoutShape> cutouts,
        Export3DRequest request)
    {
        double thickness = Math.Clamp(request.ThicknessMm, 0.2, 30.0);
        double bevel = Math.Clamp(request.BevelMm, 0.0, thickness * 0.45);
        double glueMargin = Math.Clamp(request.GlueMarginMm, -3.0, 5.0);
        double scale = Math.Clamp(request.ScalePercent, 10.0, 300.0) / 100.0;
        double cx = layout.PaperWidthMm / 2.0;
        double cy = layout.PaperHeightMm / 2.0;

        var overrideMap = request.Cutouts.ToDictionary(c => c.Id);
        var built = new List<(Mesh3D Mesh, double OrigMinX, double OrigMinY, double Width, double Height)>();

        foreach (var cutout in cutouts)
        {
            var effective = CloneWithOverride(cutout, overrideMap, scale, cx, cy);
            if (!effective.Enabled)
                continue;

            var polys = PolygonGeometry.BuildCutoutPolygons(effective, glueMargin, layout.PaperHeightMm);
            if (polys.Count == 0)
                continue;

            var mesh = ExtrudePolygons(polys, effective.Name, thickness, bevel);
            if (mesh.Triangles.Count == 0)
                continue;

            var b = mesh.GetBounds();
            // Normalize each object mesh so its local origin is (0, 0, 0) for clean 3MF/STL transforms
            mesh.Translate(-b.MinX, -b.MinY, -b.MinZ);
            built.Add((mesh, b.MinX, b.MinY, b.MaxX - b.MinX, b.MaxY - b.MinY));
        }

        if (built.Count == 0)
            return new List<PlacedMesh>();

        if (!request.AutoPack)
        {
            // Keep original A4 row/column layout, gently pushing apart any overlapping eyelets/parts
            // by PartSpacingMm without changing any part's physical size.
            double spacing = Math.Max(1.0, request.PartSpacingMm);
            var posX = built.Select(x => x.OrigMinX).ToArray();
            var posY = built.Select(x => x.OrigMinY).ToArray();

            for (int iter = 0; iter < 80; iter++)
            {
                bool moved = false;
                for (int i = 0; i < built.Count; i++)
                {
                    for (int j = i + 1; j < built.Count; j++)
                    {
                        double ax0 = posX[i], ax1 = posX[i] + built[i].Width;
                        double ay0 = posY[i], ay1 = posY[i] + built[i].Height;
                        double bx0 = posX[j], bx1 = posX[j] + built[j].Width;
                        double by0 = posY[j], by1 = posY[j] + built[j].Height;

                        double ox = Math.Min(ax1, bx1) - Math.Max(ax0, bx0) + spacing;
                        double oy = Math.Min(ay1, by1) - Math.Max(ay0, by0) + spacing;

                        if (ox > 0.01 && oy > 0.01)
                        {
                            moved = true;
                            if (oy <= ox)
                            {
                                double push = oy * 0.5;
                                if ((ay0 + ay1) <= (by0 + by1)) { posY[i] -= push; posY[j] += push; }
                                else { posY[i] += push; posY[j] -= push; }
                            }
                            else
                            {
                                double push = ox * 0.5;
                                if ((ax0 + ax1) <= (bx0 + bx1)) { posX[i] -= push; posX[j] += push; }
                                else { posX[i] += push; posX[j] -= push; }
                            }
                        }
                    }
                }
                if (!moved) break;
            }

            double minX = Enumerable.Range(0, built.Count).Min(i => posX[i]);
            double minY = Enumerable.Range(0, built.Count).Min(i => posY[i]);
            double maxX = Enumerable.Range(0, built.Count).Max(i => posX[i] + built[i].Width);
            double maxY = Enumerable.Range(0, built.Count).Max(i => posY[i] + built[i].Height);
            double shiftX = (request.PlateWidthMm - (maxX - minX)) / 2.0 - minX;
            double shiftY = (request.PlateDepthMm - (maxY - minY)) / 2.0 - minY;

            return Enumerable.Range(0, built.Count).Select(i => new PlacedMesh
            {
                Mesh = built[i].Mesh,
                OffsetX = (float)(posX[i] + shiftX),
                OffsetY = (float)(posY[i] + shiftY)
            }).ToList();
        }

        return ShelfPack(built, request.PlateWidthMm, request.PlateDepthMm, Math.Max(1.0, request.PartSpacingMm));
    }

    /// <summary>
    /// Builds the matching 3D calibration gauge frame (default 150x150 mm, 2 mm thick, 8 mm wide border)
    /// with 50 mm / 100 mm inner reference notches and an origin corner marker.
    /// </summary>
    public Mesh3D BuildCalibrationGauge(double targetSizeMm = 150.0, double thicknessMm = 2.0)
    {
        double border = 8.0;
        var outer = PolygonGeometry.MakeRect(0, 0, targetSizeMm, targetSizeMm);

        // Inner cutout leaving an 8 mm perimeter frame
        var inner = PolygonGeometry.MakeRect(border, border, targetSizeMm - 2 * border, targetSizeMm - 2 * border);

        // Add subtle 1.5 mm inward ticks at 50 mm and 100 mm along the bottom (X) and left (Y) inner edges,
        // plus a small triangular corner gusset at (0,0) so X/Y orientation is unmistakable
        var notchSubjects = new Paths64 { outer };
        var originTab = new Path64
        {
            new Point64((long)(border * 1000), (long)(border * 1000)),
            new Point64((long)((border + 12.0) * 1000), (long)(border * 1000)),
            new Point64((long)(border * 1000), (long)((border + 12.0) * 1000))
        };

        var framePolys = PolygonGeometry.ExecuteToPolygonsWithHoles(notchSubjects, new Paths64 { inner });

        // Union the origin corner gusset & 100mm tick marks back onto the frame
        var framePaths = new Paths64();
        foreach (var fp in framePolys)
        {
            framePaths.Add(ToPath64(fp.Outer));
            foreach (var h in fp.Holes) framePaths.Add(ToPath64(h));
        }

        var extras = new Paths64 { originTab };
        if (targetSizeMm >= 120)
        {
            // 100 mm tick on bottom X rail and left Y rail
            extras.Add(PolygonGeometry.MakeRect(99.2, border, 1.6, 3.5));
            extras.Add(PolygonGeometry.MakeRect(border, 99.2, 3.5, 1.6));
            // 50 mm tick
            extras.Add(PolygonGeometry.MakeRect(49.2, border, 1.6, 2.5));
            extras.Add(PolygonGeometry.MakeRect(border, 49.2, 2.5, 1.6));
        }

        var all = new Paths64(framePaths);
        all.AddRange(extras);
        var finalPolys = PolygonGeometry.ExecuteToPolygonsWithHoles(all, null);

        return ExtrudePolygons(finalPolys, $"CalibrationGauge_{targetSizeMm:0}mm", thicknessMm, bevelMm: 0);
    }

    private static Path64 ToPath64(List<Point2D> pts)
    {
        var p = new Path64(pts.Count);
        foreach (var pt in pts)
            p.Add(new Point64((long)Math.Round(pt.X * 1000.0), (long)Math.Round(pt.Y * 1000.0)));
        return p;
    }

    /// <summary>
    /// Extrudes 2D polygons with holes into a watertight manifold 3D mesh.
    /// If bevelMm > 0, uses a 3-step micro-chamfer stack near the top edge (guaranteed manifold even at sharp corners).
    /// </summary>
    private static Mesh3D ExtrudePolygons(List<PolygonWithHoles> basePolys, string name, double thicknessMm, double bevelMm)
    {
        var mesh = new Mesh3D { Name = name };

        if (bevelMm <= 0.02)
        {
            foreach (var poly in basePolys)
                AppendExtrudedSlab(mesh, poly, 0.0, thicknessMm);
            return mesh;
        }

        // Main vertical body up to (thickness - bevel)
        double bodyTop = thicknessMm - bevelMm;
        foreach (var poly in basePolys)
            AppendExtrudedSlab(mesh, poly, 0.0, bodyTop);

        // 3 micro-stepped chamfer slabs (each ~0.1-0.2 mm) for a clean, guaranteed-manifold top bevel
        const int steps = 3;
        double stepH = bevelMm / steps;
        for (int s = 1; s <= steps; s++)
        {
            double inset = bevelMm * s / steps;
            double z0 = bodyTop + stepH * (s - 1);
            double z1 = bodyTop + stepH * s;
            var insetPolys = PolygonGeometry.InsetPolygons(basePolys, inset);
            if (insetPolys.Count == 0)
                break;
            foreach (var p in insetPolys)
                AppendExtrudedSlab(mesh, p, z0, z1);
        }

        return mesh;
    }

    private static void AppendExtrudedSlab(Mesh3D mesh, PolygonWithHoles poly, double zBottom, double zTop)
    {
        var (verts2d, triIndices) = PolygonGeometry.Triangulate(poly);
        if (verts2d.Count < 3 || triIndices.Count < 3)
            return;

        float zb = (float)zBottom;
        float zt = (float)zTop;

        // Bottom cap (reversed winding -> normal -Z)
        int botBase = mesh.Vertices.Count;
        foreach (var v in verts2d)
            mesh.Vertices.Add(new Vec3((float)v.X, (float)v.Y, zb));

        for (int i = 0; i < triIndices.Count; i += 3)
            mesh.Triangles.Add(new Tri(botBase + triIndices[i], botBase + triIndices[i + 2], botBase + triIndices[i + 1]));

        // Top cap (CCW winding -> normal +Z)
        int topBase = mesh.Vertices.Count;
        foreach (var v in verts2d)
            mesh.Vertices.Add(new Vec3((float)v.X, (float)v.Y, zt));

        for (int i = 0; i < triIndices.Count; i += 3)
            mesh.Triangles.Add(new Tri(topBase + triIndices[i], topBase + triIndices[i + 1], topBase + triIndices[i + 2]));

        // Outer side walls (outer ring is CCW -> outward normal faces right of edge)
        AppendRingWalls(mesh, poly.Outer, zb, zt);

        // Inner hole side walls (holes are CW -> outward normal faces into the hole)
        foreach (var hole in poly.Holes)
            AppendRingWalls(mesh, hole, zb, zt);
    }

    private static void AppendRingWalls(Mesh3D mesh, List<Point2D> ring, float zBottom, float zTop)
    {
        int n = ring.Count;
        if (n < 3) return;

        int bStart = mesh.Vertices.Count;
        for (int i = 0; i < n; i++)
            mesh.Vertices.Add(new Vec3((float)ring[i].X, (float)ring[i].Y, zBottom));

        int tStart = mesh.Vertices.Count;
        for (int i = 0; i < n; i++)
            mesh.Vertices.Add(new Vec3((float)ring[i].X, (float)ring[i].Y, zTop));

        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            int b0 = bStart + i;
            int b1 = bStart + next;
            int t0 = tStart + i;
            int t1 = tStart + next;

            // Outward-facing quad split into 2 triangles
            mesh.Triangles.Add(new Tri(b0, b1, t1));
            mesh.Triangles.Add(new Tri(b0, t1, t0));
        }
    }

    private static List<PlacedMesh> ShelfPack(
        List<(Mesh3D Mesh, double OrigMinX, double OrigMinY, double Width, double Height)> items,
        double plateW,
        double plateD,
        double spacing)
    {
        // Sort tallest first for clean shelf packing
        var sorted = items.OrderByDescending(x => x.Height).ToList();
        var placed = new List<PlacedMesh>(sorted.Count);

        double curX = 0;
        double curY = 0;
        double rowH = 0;
        double usableW = Math.Max(40, plateW - 10.0);

        foreach (var item in sorted)
        {
            if (curX > 0 && curX + item.Width > usableW)
            {
                curX = 0;
                curY += rowH + spacing;
                rowH = 0;
            }

            placed.Add(new PlacedMesh
            {
                Mesh = item.Mesh,
                OffsetX = (float)curX,
                OffsetY = (float)curY
            });

            curX += item.Width + spacing;
            if (item.Height > rowH) rowH = item.Height;
        }

        // Center the packed bounding box on the Bambu build plate
        double totalW = placed.Max(p => p.OffsetX + p.Mesh.GetBounds().MaxX);
        double totalH = placed.Max(p => p.OffsetY + p.Mesh.GetBounds().MaxY);
        float shiftX = (float)Math.Max(5.0, (plateW - totalW) / 2.0);
        float shiftY = (float)Math.Max(5.0, (plateD - totalH) / 2.0);

        foreach (var p in placed)
        {
            p.OffsetX += shiftX;
            p.OffsetY += shiftY;
        }

        return placed;
    }

    private static CutoutShape CloneWithOverride(
        CutoutShape src,
        Dictionary<int, CutoutOverride> overrides,
        double scale,
        double cx,
        double cy)
    {
        overrides.TryGetValue(src.Id, out var ov);

        var poly = Math.Abs(scale - 1.0) < 1e-6
            ? src.PolygonMm
            : src.PolygonMm.Select(p => new Point2D(cx + (p.X - cx) * scale, cy + (p.Y - cy) * scale)).ToList();

        var baseEyelet = ov?.Eyelet ?? src.Eyelet;
        var scaledEyelet = baseEyelet == null ? new EyeletConfig() : new EyeletConfig
        {
            Enabled = baseEyelet.Enabled,
            X = cx + (baseEyelet.X - cx) * scale,
            Y = cy + (baseEyelet.Y - cy) * scale,
            HoleDiameterMm = baseEyelet.HoleDiameterMm,
            WallThicknessMm = baseEyelet.WallThicknessMm
        };

        return new CutoutShape
        {
            Id = src.Id,
            Name = string.IsNullOrWhiteSpace(ov?.Name) ? src.Name : ov!.Name!,
            Enabled = ov?.Enabled ?? src.Enabled,
            PolygonMm = poly,
            BoundsMm = src.BoundsMm,
            AreaMm2 = src.AreaMm2 * scale * scale,
            Eyelet = scaledEyelet
        };
    }
}
