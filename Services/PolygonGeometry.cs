using Clipper2Lib;
using Cutout3D.Models;

namespace Cutout3D.Services;

public record PolygonWithHoles(List<Point2D> Outer, List<List<Point2D>> Holes);

public static class PolygonGeometry
{
    private const double Scale = 1000.0; // 0.001 mm precision

    /// <summary>
    /// Converts a cutout from A4 page coordinates (Y down) to 3D build-plate coordinates (Y up, no mirroring),
    /// applies optional glue margin offset, and unions the optional Phase 2 top eyelet with its hole.
    /// </summary>
    public static List<PolygonWithHoles> BuildCutoutPolygons(CutoutShape cutout, double glueMarginMm, double paperHeightMm)
    {
        // Convert from Y-down (page) to Y-up (3D print) so front of paper glues face-up onto top of 3D print
        var basePath = ToPath64(cutout.PolygonMm, paperHeightMm);
        var subject = new Paths64 { basePath };

        // Ensure valid orientation via Union
        subject = Clipper.Union(subject, FillRule.NonZero);

        // Apply glue margin offset if requested
        if (Math.Abs(glueMarginMm) > 0.005)
        {
            subject = Clipper.InflatePaths(subject, glueMarginMm * Scale, JoinType.Round, EndType.Polygon, 2.0);
        }

        // Phase 2: Add eyelet outside the cutout area
        if (cutout.Eyelet != null && cutout.Eyelet.Enabled && subject.Count > 0)
        {
            double ex = cutout.Eyelet.X;
            double ey = paperHeightMm - cutout.Eyelet.Y;
            double holeR = Math.Max(0.5, cutout.Eyelet.HoleDiameterMm / 2.0);
            double wall = Math.Max(0.8, cutout.Eyelet.WallThicknessMm);
            double outerR = holeR + wall;

            var outerCircle = MakeCircle(ex, ey, outerR, 40);
            var holeCircle = MakeCircle(ex, ey, holeR, 36);

            // Build a sturdy bridge neck from the eyelet center into the nearest boundary point of the cutout
            var nearest = FindNearestVertex(subject, ex, ey);
            double dx = nearest.X - ex;
            double dy = nearest.Y - ey;
            double dist = Math.Sqrt(dx * dx + dy * dy);

            var toUnion = new Paths64(subject) { outerCircle };
            // Only add a bridge neck when the eyelet circle doesn't already overlap the cutout deeply;
            // keep its width strictly <= outerR * 0.75 so corners never poke outside the circular ring.
            if (dist > outerR * 0.85)
            {
                double ux = dx / dist;
                double uy = dy / dist;
                double px = -uy;
                double py = ux;

                double extend = dist + Math.Min(1.5, outerR * 0.5);
                double halfW = Math.Clamp(outerR * 0.68, 1.2, outerR * 0.75);
                var neck = new Path64
                {
                    Pt(ex + px * halfW, ey + py * halfW),
                    Pt(ex - px * halfW, ey - py * halfW),
                    Pt(ex + ux * extend - px * halfW, ey + uy * extend - py * halfW),
                    Pt(ex + ux * extend + px * halfW, ey + uy * extend + py * halfW)
                };
                toUnion.Add(neck);
            }

            var united = Clipper.Union(toUnion, FillRule.NonZero);
            return ExecuteToPolygonsWithHoles(united, new Paths64 { holeCircle });
        }

        return ExecuteToPolygonsWithHoles(subject, null);
    }

    /// <summary>
    /// Offsets a set of polygons (outer + holes) inward by insetMm for bevel/chamfer layers.
    /// </summary>
    public static List<PolygonWithHoles> InsetPolygons(List<PolygonWithHoles> polys, double insetMm)
    {
        var allPaths = new Paths64();
        foreach (var p in polys)
        {
            allPaths.Add(ToPath64Direct(p.Outer));
            foreach (var h in p.Holes)
                allPaths.Add(ToPath64Direct(h));
        }

        var inflated = Clipper.InflatePaths(allPaths, -insetMm * Scale, JoinType.Round, EndType.Polygon, 2.0);
        return ExecuteToPolygonsWithHoles(inflated, null);
    }

    public static List<PolygonWithHoles> ExecuteToPolygonsWithHoles(Paths64 subjects, Paths64? clips)
    {
        var clipper = new Clipper64();
        clipper.AddSubject(subjects);
        var clipType = ClipType.Union;
        if (clips != null && clips.Count > 0)
        {
            clipper.AddClip(clips);
            clipType = ClipType.Difference;
        }

        var tree = new PolyTree64();
        clipper.Execute(clipType, FillRule.NonZero, tree);

        var result = new List<PolygonWithHoles>();
        CollectFromPolyTree(tree, result);
        return result;
    }

    private static void CollectFromPolyTree(PolyPath64 node, List<PolygonWithHoles> result)
    {
        for (int i = 0; i < node.Count; i++)
        {
            var child = node[i];
            if (child.Polygon != null && child.Polygon.Count >= 3)
            {
                var outer = FromPath64(child.Polygon);
                EnsureWinding(outer, ccw: true);

                var holes = new List<List<Point2D>>();
                for (int h = 0; h < child.Count; h++)
                {
                    var holeNode = child[h];
                    if (holeNode.Polygon != null && holeNode.Polygon.Count >= 3)
                    {
                        var hole = FromPath64(holeNode.Polygon);
                        EnsureWinding(hole, ccw: false);
                        holes.Add(hole);
                    }

                    // Any islands nested inside holes become their own outer polygons
                    if (holeNode.Count > 0)
                        CollectFromPolyTree(holeNode, result);
                }

                result.Add(new PolygonWithHoles(outer, holes));
            }
        }
    }

    public static Path64 MakeCircle(double cx, double cy, double radius, int segments)
    {
        var path = new Path64(segments);
        for (int i = 0; i < segments; i++)
        {
            double angle = 2.0 * Math.PI * i / segments;
            path.Add(Pt(cx + Math.Cos(angle) * radius, cy + Math.Sin(angle) * radius));
        }
        return path;
    }

    public static Path64 MakeRect(double x, double y, double w, double h)
    {
        return new Path64
        {
            Pt(x, y),
            Pt(x + w, y),
            Pt(x + w, y + h),
            Pt(x, y + h)
        };
    }

    private static Point2D FindNearestVertex(Paths64 paths, double x, double y)
    {
        double bestDistSq = double.MaxValue;
        double bestX = x, bestY = y;
        foreach (var path in paths)
        {
            foreach (var p in path)
            {
                double px = p.X / Scale;
                double py = p.Y / Scale;
                double dSq = (px - x) * (px - x) + (py - y) * (py - y);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestX = px;
                    bestY = py;
                }
            }
        }
        return new Point2D(bestX, bestY);
    }

    private static Point64 Pt(double x, double y) =>
        new((long)Math.Round(x * Scale), (long)Math.Round(y * Scale));

    private static Path64 ToPath64(List<Point2D> pts, double paperHeightMm)
    {
        var path = new Path64(pts.Count);
        foreach (var p in pts)
            path.Add(Pt(p.X, paperHeightMm - p.Y));
        return path;
    }

    private static Path64 ToPath64Direct(List<Point2D> pts)
    {
        var path = new Path64(pts.Count);
        foreach (var p in pts)
            path.Add(Pt(p.X, p.Y));
        return path;
    }

    private static List<Point2D> FromPath64(Path64 path)
    {
        var pts = new List<Point2D>(path.Count);
        foreach (var p in path)
            pts.Add(new Point2D(p.X / Scale, p.Y / Scale));
        return pts;
    }

    public static void EnsureWinding(List<Point2D> pts, bool ccw)
    {
        double area = SignedArea(pts);
        if ((ccw && area < 0) || (!ccw && area > 0))
            pts.Reverse();
    }

    public static double SignedArea(List<Point2D> pts)
    {
        double a = 0;
        int n = pts.Count;
        for (int i = 0; i < n; i++)
        {
            var p0 = pts[i];
            var p1 = pts[(i + 1) % n];
            a += p0.X * p1.Y - p1.X * p0.Y;
        }
        return a * 0.5;
    }

    // -------------------------------------------------------------------------
    // Earcut 2D Triangulation (supports concave polygons & arbitrary holes)
    // -------------------------------------------------------------------------

    private sealed class Node
    {
        public int Index;
        public double X;
        public double Y;
        public Node Prev = null!;
        public Node Next = null!;
        public bool Steiner;
    }

    /// <summary>
    /// Triangulates a CCW outer polygon with optional CW holes.
    /// Returns flattened vertex list and CCW triangle index triples.
    /// </summary>
    public static (List<Point2D> Vertices, List<int> Indices) Triangulate(PolygonWithHoles poly)
    {
        var vertices = new List<Point2D>(poly.Outer.Count + poly.Holes.Sum(h => h.Count));
        var indices = new List<int>();

        Node? outerNode = LinkedList(poly.Outer, vertices, ccw: true);
        if (outerNode == null || outerNode.Next == outerNode.Prev)
            return (vertices, indices);

        if (poly.Holes.Count > 0)
        {
            outerNode = EliminateHoles(poly.Holes, outerNode, vertices);
        }

        EarcutLinked(outerNode, indices, pass: 0);
        return (vertices, indices);
    }

    private static Node? LinkedList(List<Point2D> ring, List<Point2D> vertices, bool ccw)
    {
        if (ring.Count < 3) return null;

        bool isCcw = SignedArea(ring) > 0;
        Node? last = null;

        if (isCcw == ccw)
        {
            for (int i = 0; i < ring.Count; i++)
            {
                int idx = vertices.Count;
                vertices.Add(ring[i]);
                last = InsertNode(idx, ring[i].X, ring[i].Y, last);
            }
        }
        else
        {
            for (int i = ring.Count - 1; i >= 0; i--)
            {
                int idx = vertices.Count;
                vertices.Add(ring[i]);
                last = InsertNode(idx, ring[i].X, ring[i].Y, last);
            }
        }

        if (last != null && EqualsPt(last, last.Next))
        {
            RemoveNode(last);
            last = last.Next;
        }

        return last;
    }

    private static Node InsertNode(int idx, double x, double y, Node? last)
    {
        var p = new Node { Index = idx, X = x, Y = y };
        if (last == null)
        {
            p.Prev = p;
            p.Next = p;
        }
        else
        {
            p.Next = last.Next;
            p.Prev = last;
            last.Next.Prev = p;
            last.Next = p;
        }
        return p;
    }

    private static void RemoveNode(Node p)
    {
        p.Next.Prev = p.Prev;
        p.Prev.Next = p.Next;
    }

    private static Node? FilterPoints(Node? start, Node? end = null)
    {
        if (start == null) return start;
        end ??= start;

        Node p = start;
        bool again;
        do
        {
            again = false;
            if (!p.Steiner && (EqualsPt(p, p.Next) || Area(p.Prev, p, p.Next) == 0))
            {
                RemoveNode(p);
                p = end = p.Prev;
                if (p == p.Next) break;
                again = true;
            }
            else
            {
                p = p.Next;
            }
        } while (again || p != end);

        return end;
    }

    private static Node EliminateHoles(List<List<Point2D>> holes, Node outerNode, List<Point2D> vertices)
    {
        var queue = new List<Node>(holes.Count);
        foreach (var hole in holes)
        {
            var list = LinkedList(hole, vertices, ccw: false);
            if (list != null)
            {
                if (list == list.Next) list.Steiner = true;
                queue.Add(GetLeftmost(list));
            }
        }

        queue.Sort((a, b) => a.X.CompareTo(b.X));

        foreach (var hole in queue)
        {
            outerNode = EliminateHole(hole, outerNode);
        }

        return outerNode;
    }

    private static Node EliminateHole(Node hole, Node outerNode)
    {
        var bridge = FindHoleBridge(hole, outerNode);
        if (bridge == null) return outerNode;

        var bridgeReverse = SplitPolygon(bridge, hole);
        FilterPoints(bridgeReverse, bridgeReverse.Next);
        return FilterPoints(bridge, bridge.Next) ?? outerNode;
    }

    private static Node? FindHoleBridge(Node hole, Node outerNode)
    {
        Node p = outerNode;
        double hx = hole.X;
        double hy = hole.Y;
        double qx = double.NegativeInfinity;
        Node? m = null;

        do
        {
            if (hy <= p.Y && hy >= p.Next.Y && p.Next.Y != p.Y)
            {
                double x = p.X + (hy - p.Y) * (p.Next.X - p.X) / (p.Next.Y - p.Y);
                if (x <= hx && x > qx)
                {
                    qx = x;
                    m = p.X < p.Next.X ? p : p.Next;
                    if (x == hx) return m;
                }
            }
            p = p.Next;
        } while (p != outerNode);

        if (m == null) return null;

        Node stop = m;
        double mx = m.X;
        double my = m.Y;
        double tanMin = double.PositiveInfinity;

        p = m;
        do
        {
            if (hx >= p.X && p.X >= mx && hx != p.X &&
                PointInTriangle(hy < my ? hx : qx, hy, mx, my, hy < my ? qx : hx, hy, p.X, p.Y))
            {
                double tan = Math.Abs(hy - p.Y) / (hx - p.X);
                if (LocallyInside(p, hole) &&
                    (tan < tanMin || (tan == tanMin && (p.X > m.X || (p.X == m.X && SectorContainsSector(m, p))))))
                {
                    m = p;
                    tanMin = tan;
                }
            }
            p = p.Next;
        } while (p != stop);

        return m;
    }

    private static Node SplitPolygon(Node a, Node b)
    {
        var a2 = new Node { Index = a.Index, X = a.X, Y = a.Y };
        var b2 = new Node { Index = b.Index, X = b.X, Y = b.Y };
        var an = a.Next;
        var bp = b.Prev;

        a.Next = b;
        b.Prev = a;

        a2.Next = an;
        an.Prev = a2;

        b2.Next = a2;
        a2.Prev = b2;

        bp.Next = b2;
        b2.Prev = bp;

        return b2;
    }

    private static void EarcutLinked(Node? ear, List<int> triangles, int pass)
    {
        if (ear == null) return;

        Node? stop = ear;
        while (ear!.Prev != ear.Next)
        {
            Node prev = ear.Prev;
            Node next = ear.Next;

            if (IsEar(ear))
            {
                triangles.Add(prev.Index);
                triangles.Add(ear.Index);
                triangles.Add(next.Index);

                RemoveNode(ear);
                ear = next.Next;
                stop = next.Next;
                continue;
            }

            ear = next;
            if (ear == stop)
            {
                if (pass == 0)
                {
                    EarcutLinked(FilterPoints(ear), triangles, 1);
                }
                else if (pass == 1)
                {
                    ear = CureLocalIntersections(FilterPoints(ear)!, triangles);
                    EarcutLinked(ear, triangles, 2);
                }
                else if (pass == 2)
                {
                    SplitEarcut(ear, triangles);
                }
                break;
            }
        }
    }

    private static bool IsEar(Node ear)
    {
        Node a = ear.Prev;
        Node b = ear;
        Node c = ear.Next;

        if (Area(a, b, c) <= 0) return false; // reflex or collinear (CCW positive)

        double minX = Math.Min(a.X, Math.Min(b.X, c.X));
        double maxX = Math.Max(a.X, Math.Max(b.X, c.X));
        double minY = Math.Min(a.Y, Math.Min(b.Y, c.Y));
        double maxY = Math.Max(a.Y, Math.Max(b.Y, c.Y));

        Node p = ear.Next.Next;
        while (p != ear.Prev)
        {
            if (p.X >= minX && p.X <= maxX && p.Y >= minY && p.Y <= maxY &&
                PointInTriangle(a.X, a.Y, b.X, b.Y, c.X, c.Y, p.X, p.Y) &&
                Area(p.Prev, p, p.Next) <= 0)
            {
                return false;
            }
            p = p.Next;
        }
        return true;
    }

    private static Node CureLocalIntersections(Node start, List<int> triangles)
    {
        Node p = start;
        do
        {
            Node a = p.Prev;
            Node b = p.Next.Next;
            if (!EqualsPt(a, b) && Intersects(a, p, p.Next, b) && LocallyInside(a, b) && LocallyInside(b, a))
            {
                triangles.Add(a.Index);
                triangles.Add(p.Index);
                triangles.Add(b.Index);
                RemoveNode(p);
                RemoveNode(p.Next);
                p = start = b;
            }
            p = p.Next;
        } while (p != start);

        return FilterPoints(p)!;
    }

    private static void SplitEarcut(Node start, List<int> triangles)
    {
        Node a = start;
        do
        {
            Node b = a.Next.Next;
            while (b != a.Prev)
            {
                if (a.Index != b.Index && IsValidDiagonal(a, b))
                {
                    Node c = SplitPolygon(a, b);
                    a = FilterPoints(a, a.Next)!;
                    c = FilterPoints(c, c.Next)!;
                    EarcutLinked(a, triangles, 0);
                    EarcutLinked(c, triangles, 0);
                    return;
                }
                b = b.Next;
            }
            a = a.Next;
        } while (a != start);
    }

    private static bool IsValidDiagonal(Node a, Node b) =>
        a.Next.Index != b.Index && a.Prev.Index != b.Index && !IntersectsPolygon(a, b) &&
        ((LocallyInside(a, b) && LocallyInside(b, a) && MiddleInside(a, b) &&
          (Area(a.Prev, a, b.Prev) != 0 || Area(a, b.Prev, b) != 0)) ||
         (EqualsPt(a, b) && Area(a.Prev, a, a.Next) > 0 && Area(b.Prev, b, b.Next) > 0));

    private static bool IntersectsPolygon(Node a, Node b)
    {
        Node p = a;
        do
        {
            if (p.Index != a.Index && p.Next.Index != a.Index && p.Index != b.Index && p.Next.Index != b.Index &&
                Intersects(p, p.Next, a, b))
                return true;
            p = p.Next;
        } while (p != a);
        return false;
    }

    private static bool LocallyInside(Node a, Node b) =>
        Area(a.Prev, a, a.Next) > 0
            ? Area(a, b, a.Next) <= 0 && Area(a, a.Prev, b) <= 0
            : Area(a, b, a.Prev) > 0 || Area(a, a.Next, b) > 0;

    private static bool MiddleInside(Node a, Node b)
    {
        Node p = a;
        bool inside = false;
        double px = (a.X + b.X) / 2.0;
        double py = (a.Y + b.Y) / 2.0;
        do
        {
            if (((p.Y > py) != (p.Next.Y > py)) && p.Next.Y != p.Y &&
                (px < (p.Next.X - p.X) * (py - p.Y) / (p.Next.Y - p.Y) + p.X))
                inside = !inside;
            p = p.Next;
        } while (p != a);
        return inside;
    }

    private static bool SectorContainsSector(Node m, Node p) =>
        Area(m.Prev, m, p.Prev) > 0 && Area(p.Next, m, m.Next) > 0;

    private static Node GetLeftmost(Node start)
    {
        Node p = start;
        Node leftmost = start;
        do
        {
            if (p.X < leftmost.X || (p.X == leftmost.X && p.Y < leftmost.Y))
                leftmost = p;
            p = p.Next;
        } while (p != start);
        return leftmost;
    }

    // Positive for CCW in standard Y-up coordinates
    private static double Area(Node p, Node q, Node r) =>
        (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);

    private static bool EqualsPt(Node p1, Node p2) => p1.X == p2.X && p1.Y == p2.Y;

    private static bool PointInTriangle(double ax, double ay, double bx, double by, double cx, double cy, double px, double py) =>
        (cx - px) * (ay - py) >= (ax - px) * (cy - py) &&
        (ax - px) * (by - py) >= (bx - px) * (ay - py) &&
        (bx - px) * (cy - py) >= (cx - px) * (by - py);

    private static bool Intersects(Node p1, Node q1, Node p2, Node q2)
    {
        int o1 = Math.Sign(Area(p1, q1, p2));
        int o2 = Math.Sign(Area(p1, q1, q2));
        int o3 = Math.Sign(Area(p2, q2, p1));
        int o4 = Math.Sign(Area(p2, q2, q1));
        if (o1 != o2 && o3 != o4) return true;
        if (o1 == 0 && OnSegment(p1, p2, q1)) return true;
        if (o2 == 0 && OnSegment(p1, q2, q1)) return true;
        if (o3 == 0 && OnSegment(p2, p1, q2)) return true;
        if (o4 == 0 && OnSegment(p2, q1, q2)) return true;
        return false;
    }

    private static bool OnSegment(Node p, Node q, Node r) =>
        q.X <= Math.Max(p.X, r.X) && q.X >= Math.Min(p.X, r.X) &&
        q.Y <= Math.Max(p.Y, r.Y) && q.Y >= Math.Min(p.Y, r.Y);
}
