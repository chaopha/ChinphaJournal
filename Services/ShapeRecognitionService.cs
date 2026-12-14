using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using ChinphaJournal.Models;

namespace ChinphaJournal.Services
{
    public static class ShapeRecognitionService
    {
        public static Stroke? TryRecognize(Stroke stroke, ShapeSnapMode mode)
        {
            if (mode == ShapeSnapMode.Off) return null;

            var raw = stroke.StylusPoints;
            if (raw.Count < 6) return null;

            var bounds = stroke.GetBounds();
            double maxDim = Math.Max(bounds.Width, bounds.Height);
            if (maxDim < 22) return null;

            var pts = CleanPoints(raw);
            if (pts.Count < 4) return null;

            double pathLen = ComputePathLength(pts);
            if (pathLen < 24) return null;

            bool isClosed = TryExtractClosedLoop(pts, pathLen, maxDim, out var loopPts);

            if (!isClosed)
            {
                if (mode == ShapeSnapMode.PolygonsOnly) return null;

                // 1. Đường thẳng (tự căn ngang/dọc nếu lệch nhẹ < 7 độ)
                double chord = (pts[^1] - pts[0]).Length;
                if (chord >= 24 && chord / pathLen >= 0.93 && IsStraightSegment(pts, 0, pts.Count - 1))
                {
                    var (s, e) = SnapAxisIfClose(pts[0], pts[^1], 7.0);
                    return BuildPolylineStroke(new[] { s, e }, stroke.DrawingAttributes);
                }

                // 2. Mũi tên 1 nét
                var arrow = TryBuildArrow(pts, stroke.DrawingAttributes);
                if (arrow != null) return arrow;

                return null;
            }

            if (loopPts.Count < 8) return null;

            var pca = ComputePcaFrame(loopPts);
            if (pca.Width < 16 || pca.Height < 16) return null;
            double diag = Math.Sqrt(pca.Width * pca.Width + pca.Height * pca.Height);
            double ellipseRms = ComputeOrientedEllipseRms(loopPts, pca) / diag;

            // Chế độ CHỈ ĐA GIÁC (5–6 cạnh: Ngũ giác, Lục giác)
            if (mode == ShapeSnapMode.PolygonsOnly)
            {
                var polyVerts = SimplifyClosedPolygon(loopPts, pca.Center, diag, allowPolygons: true);
                if (polyVerts.Count == 5 || polyVerts.Count == 6)
                {
                    double polyRms = ComputePolygonRms(loopPts, polyVerts) / diag;
                    if (polyRms < 0.056)
                    {
                        var closed = new List<Point>(polyVerts) { polyVerts[0] };
                        return BuildPolylineStroke(closed.ToArray(), stroke.DrawingAttributes);
                    }
                }
                return null;
            }

            // Chế độ HÌNH PHỔ THÔNG hoặc TẤT CẢ
            bool allowPolys = (mode == ShapeSnapMode.AllShapes);
            var verts = SimplifyClosedPolygon(loopPts, pca.Center, diag, allowPolygons: allowPolys);

            bool validCount = verts.Count == 3 || verts.Count == 4 || (allowPolys && (verts.Count == 5 || verts.Count == 6));
            double rms = validCount ? ComputePolygonRms(loopPts, verts) / diag : 1.0;

            if (verts.Count == 3 && rms < 0.05 && rms <= ellipseRms * 1.1)
            {
                return BuildPolylineStroke(new[] { verts[0], verts[1], verts[2], verts[0] }, stroke.DrawingAttributes);
            }

            if (verts.Count == 4 && rms < 0.05 && rms < ellipseRms * 0.98)
            {
                var q = SnapQuadrilateral(verts);
                return BuildPolylineStroke(new[] { q[0], q[1], q[2], q[3], q[0] }, stroke.DrawingAttributes);
            }

            if (allowPolys && (verts.Count == 5 || verts.Count == 6) && rms < 0.034 && rms < ellipseRms * 0.78)
            {
                var closed = new List<Point>(verts) { verts[0] };
                return BuildPolylineStroke(closed.ToArray(), stroke.DrawingAttributes);
            }

            if (ellipseRms < 0.062)
            {
                return BuildOrientedEllipseStroke(pca, stroke.DrawingAttributes);
            }

            if (verts.Count == 4 && rms < 0.068 && rms < ellipseRms)
            {
                var q = SnapQuadrilateral(verts);
                return BuildPolylineStroke(new[] { q[0], q[1], q[2], q[3], q[0] }, stroke.DrawingAttributes);
            }

            return null;
        }

        public static Stroke BuildStraightLineStroke(Point a, Point b, DrawingAttributes templateDa)
            => BuildPolylineStroke(new[] { a, b }, templateDa);

        private static List<Point> CleanPoints(StylusPointCollection raw)
        {
            var pts = new List<Point>(raw.Count) { (Point)raw[0] };
            for (int i = 1; i < raw.Count; i++)
            {
                var p = (Point)raw[i];
                if ((p - pts[^1]).Length >= 1.5 || i == raw.Count - 1)
                    pts.Add(p);
            }
            return pts;
        }

        private static double ComputePathLength(List<Point> pts)
        {
            double len = 0;
            for (int i = 1; i < pts.Count; i++) len += (pts[i] - pts[i - 1]).Length;
            return len;
        }

        private static bool TryExtractClosedLoop(List<Point> pts, double pathLen, double maxDim, out List<Point> loop)
        {
            loop = pts;
            if (pts.Count < 8 || pathLen < 65) return false;

            double closeTol = Math.Max(34.0, Math.Min(maxDim * 0.34, pathLen * 0.22));
            if ((pts[^1] - pts[0]).Length <= closeTol)
            {
                loop = new List<Point>(pts);
                return true;
            }

            int headLimit = Math.Max(2, pts.Count / 5);
            int tailStart = Math.Min(pts.Count - 2, pts.Count * 4 / 5);
            double bestDist = double.MaxValue;
            int bestI = 0, bestJ = pts.Count - 1;

            for (int i = 0; i < headLimit; i++)
            {
                for (int j = tailStart; j < pts.Count; j++)
                {
                    double d = (pts[j] - pts[i]).Length;
                    if (d < bestDist) { bestDist = d; bestI = i; bestJ = j; }
                }
            }

            if (bestDist <= Math.Max(24.0, maxDim * 0.20) && (bestJ - bestI) >= 8)
            {
                loop = pts.GetRange(bestI, bestJ - bestI + 1);
                return true;
            }
            return false;
        }

        private static bool IsStraightSegment(List<Point> pts, int fromIdx, int toIdx)
        {
            if (toIdx - fromIdx < 2) return true;
            Point a = pts[fromIdx], b = pts[toIdx];
            double len = (b - a).Length;
            if (len < 20) return false;

            double maxDist = 0;
            for (int i = fromIdx + 1; i < toIdx; i++)
            {
                double d = PointToSegmentDistance(pts[i], a, b);
                if (d > maxDist) maxDist = d;
            }
            return maxDist <= Math.Max(9.0, len * 0.068);
        }

        private static (Point, Point) SnapAxisIfClose(Point a, Point b, double tolDeg)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double deg = Math.Abs(Math.Atan2(dy, dx) * 180.0 / Math.PI);
            if (deg < tolDeg || Math.Abs(deg - 180.0) < tolDeg)
            {
                double midY = (a.Y + b.Y) * 0.5;
                return (new Point(a.X, midY), new Point(b.X, midY));
            }
            if (Math.Abs(deg - 90.0) < tolDeg)
            {
                double midX = (a.X + b.X) * 0.5;
                return (new Point(midX, a.Y), new Point(midX, b.Y));
            }
            return (a, b);
        }

        private static Stroke? TryBuildArrow(List<Point> pts, DrawingAttributes templateDa)
        {
            Point start = pts[0];
            int tipIdx = 0;
            double maxDistFromStart = 0;
            for (int i = 1; i < pts.Count; i++)
            {
                double d = (pts[i] - start).Length;
                if (d > maxDistFromStart) { maxDistFromStart = d; tipIdx = i; }
            }

            if (maxDistFromStart < 45 || tipIdx < 3 || tipIdx >= pts.Count - 2) return null;
            if (!IsStraightSegment(pts, 0, tipIdx)) return null;

            double shaftLen = 0;
            for (int i = 1; i <= tipIdx; i++) shaftLen += (pts[i] - pts[i - 1]).Length;
            if (maxDistFromStart / Math.Max(1, shaftLen) < 0.90) return null;

            Point tip = pts[tipIdx];
            double headPath = 0, maxHeadRadius = 0;
            for (int i = tipIdx + 1; i < pts.Count; i++)
            {
                headPath += (pts[i] - pts[i - 1]).Length;
                maxHeadRadius = Math.Max(maxHeadRadius, (pts[i] - tip).Length);
            }

            if (headPath < 12 || maxHeadRadius < 8 || maxHeadRadius > maxDistFromStart * 0.42) return null;

            var (s, t) = SnapAxisIfClose(start, tip, 7.0);
            Vector dir = s - t;
            dir.Normalize();
            double headLen = Math.Clamp((t - s).Length * 0.16, 14, 28);
            double angle = 28.0 * Math.PI / 180.0;
            double cos = Math.Cos(angle), sin = Math.Sin(angle);

            Point wing1 = t + new Vector(dir.X * cos - dir.Y * sin, dir.X * sin + dir.Y * cos) * headLen;
            Point wing2 = t + new Vector(dir.X * cos + dir.Y * sin, -dir.X * sin + dir.Y * cos) * headLen;
            return BuildPolylineStroke(new[] { s, t, wing1, t, wing2 }, templateDa);
        }

        private readonly struct PcaFrame
        {
            public Point Center { get; init; }
            public double AngleRad { get; init; }
            public double Width { get; init; }
            public double Height { get; init; }
        }

        private static PcaFrame ComputePcaFrame(List<Point> pts)
        {
            double mx = 0, my = 0;
            foreach (var p in pts) { mx += p.X; my += p.Y; }
            mx /= pts.Count; my /= pts.Count;

            double cxx = 0, cyy = 0, cxy = 0;
            foreach (var p in pts)
            {
                double dx = p.X - mx, dy = p.Y - my;
                cxx += dx * dx; cyy += dy * dy; cxy += dx * dy;
            }

            double angle = 0.5 * Math.Atan2(2.0 * cxy, cxx - cyy);
            double cos = Math.Cos(-angle), sin = Math.Sin(-angle);

            double minU = double.MaxValue, maxU = double.MinValue;
            double minV = double.MaxValue, maxV = double.MinValue;
            foreach (var p in pts)
            {
                double dx = p.X - mx, dy = p.Y - my;
                double u = dx * cos - dy * sin;
                double v = dx * sin + dy * cos;
                if (u < minU) minU = u; if (u > maxU) maxU = u;
                if (v < minV) minV = v; if (v > maxV) maxV = v;
            }

            double midU = (minU + maxU) * 0.5, midV = (minV + maxV) * 0.5;
            double cosB = Math.Cos(angle), sinB = Math.Sin(angle);
            return new PcaFrame
            {
                Center = new Point(mx + midU * cosB - midV * sinB, my + midU * sinB + midV * cosB),
                AngleRad = angle,
                Width = maxU - minU,
                Height = maxV - minV
            };
        }

        private static double ComputeOrientedEllipseRms(List<Point> pts, PcaFrame pca)
        {
            double rx = Math.Max(1.0, pca.Width * 0.5), ry = Math.Max(1.0, pca.Height * 0.5);
            double cos = Math.Cos(-pca.AngleRad), sin = Math.Sin(-pca.AngleRad);

            double sumSq = 0;
            foreach (var p in pts)
            {
                double dx = p.X - pca.Center.X, dy = p.Y - pca.Center.Y;
                double u = dx * cos - dy * sin, v = dx * sin + dy * cos;
                double d = Math.Sqrt(u * u + v * v);
                double k = Math.Sqrt((u / rx) * (u / rx) + (v / ry) * (v / ry));
                double errPx = k > 1e-4 ? Math.Abs(d - d / k) : Math.Min(rx, ry);
                sumSq += errPx * errPx;
            }
            return Math.Sqrt(sumSq / pts.Count);
        }

        private static Stroke BuildOrientedEllipseStroke(PcaFrame pca, DrawingAttributes templateDa)
        {
            double rx = pca.Width * 0.5, ry = pca.Height * 0.5;
            double angle = pca.AngleRad;

            if (Math.Abs(rx - ry) / Math.Max(rx, ry) < 0.16)
            {
                rx = ry = (rx + ry) * 0.5;
                angle = 0;
            }
            else
            {
                double deg = NormalizeAngle180(angle * 180.0 / Math.PI);
                if (deg < 10.0 || deg > 170.0) angle = 0;
                else if (Math.Abs(deg - 90.0) < 10.0) angle = Math.PI * 0.5;
            }

            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            var spc = new StylusPointCollection();
            const int segs = 72;
            for (int i = 0; i <= segs; i++)
            {
                double a = i * 2.0 * Math.PI / segs;
                double u = rx * Math.Cos(a), v = ry * Math.Sin(a);
                spc.Add(new StylusPoint(pca.Center.X + u * cos - v * sin, pca.Center.Y + u * sin + v * cos));
            }

            var da = templateDa.Clone();
            da.FitToCurve = true;
            da.IgnorePressure = true;
            return new Stroke(spc, da);
        }

        private static List<Point> SimplifyClosedPolygon(List<Point> loop, Point center, double diag, bool allowPolygons)
        {
            int idxA = 0;
            double maxDistA = -1;
            for (int i = 0; i < loop.Count; i++)
            {
                double d = (loop[i] - center).LengthSquared;
                if (d > maxDistA) { maxDistA = d; idxA = i; }
            }

            int idxB = (idxA + loop.Count / 2) % loop.Count;
            double maxDistB = -1;
            for (int i = 0; i < loop.Count; i++)
            {
                double d = (loop[i] - loop[idxA]).LengthSquared;
                if (d > maxDistB) { maxDistB = d; idxB = i; }
            }

            var half1 = ExtractCyclicSlice(loop, idxA, idxB);
            var half2 = ExtractCyclicSlice(loop, idxB, idxA);

            double eps = allowPolygons ? Math.Max(6.5, diag * 0.052) : Math.Max(8.5, diag * 0.072);
            var simp1 = DouglasPeucker(half1, eps);
            var simp2 = DouglasPeucker(half2, eps);

            var verts = new List<Point>();
            for (int i = 0; i < simp1.Count - 1; i++) verts.Add(simp1[i]);
            for (int i = 0; i < simp2.Count - 1; i++) verts.Add(simp2[i]);

            double minEdge = allowPolygons ? Math.Max(13.0, diag * 0.095) : Math.Max(16.0, diag * 0.12);
            double maxCornerAngle = allowPolygons ? 156.0 : 148.0;

            bool changed = true;
            while (changed && verts.Count > 3)
            {
                changed = false;

                for (int i = 0; i < verts.Count && verts.Count > 3; i++)
                {
                    int next = (i + 1) % verts.Count;
                    if ((verts[next] - verts[i]).Length < minEdge)
                    {
                        verts[i] = new Point((verts[i].X + verts[next].X) * 0.5, (verts[i].Y + verts[next].Y) * 0.5);
                        verts.RemoveAt(next);
                        changed = true;
                        break;
                    }
                }
                if (changed) continue;

                int flattestIdx = -1;
                double maxAngle = maxCornerAngle;
                for (int i = 0; i < verts.Count; i++)
                {
                    double ang = InteriorAngleDeg(verts[(i - 1 + verts.Count) % verts.Count], verts[i], verts[(i + 1) % verts.Count]);
                    if (ang > maxAngle) { maxAngle = ang; flattestIdx = i; }
                }
                if (flattestIdx >= 0) { verts.RemoveAt(flattestIdx); changed = true; }
            }

            return verts;
        }

        private static List<Point> ExtractCyclicSlice(List<Point> pts, int startIdx, int endIdx)
        {
            var res = new List<Point>();
            int i = startIdx;
            while (true)
            {
                res.Add(pts[i]);
                if (i == endIdx) break;
                i = (i + 1) % pts.Count;
            }
            return res;
        }

        private static List<Point> DouglasPeucker(List<Point> pts, double eps)
        {
            if (pts.Count <= 2) return new List<Point>(pts);
            double maxDist = 0;
            int splitIdx = 0;
            for (int i = 1; i < pts.Count - 1; i++)
            {
                double d = PointToSegmentDistance(pts[i], pts[0], pts[^1]);
                if (d > maxDist) { maxDist = d; splitIdx = i; }
            }

            if (maxDist > eps)
            {
                var left = DouglasPeucker(pts.GetRange(0, splitIdx + 1), eps);
                var right = DouglasPeucker(pts.GetRange(splitIdx, pts.Count - splitIdx), eps);
                left.RemoveAt(left.Count - 1);
                left.AddRange(right);
                return left;
            }
            return new List<Point> { pts[0], pts[^1] };
        }

        private static double ComputePolygonRms(List<Point> pts, List<Point> verts)
        {
            double sumSq = 0;
            foreach (var p in pts)
            {
                double minD = double.MaxValue;
                for (int i = 0; i < verts.Count; i++)
                {
                    double d = PointToSegmentDistance(p, verts[i], verts[(i + 1) % verts.Count]);
                    if (d < minD) minD = d;
                }
                sumSq += minD * minD;
            }
            return Math.Sqrt(sumSq / pts.Count);
        }

        private static Point[] SnapQuadrilateral(List<Point> v)
        {
            double[] angles = new double[4];
            for (int i = 0; i < 4; i++)
                angles[i] = InteriorAngleDeg(v[(i + 3) % 4], v[i], v[(i + 1) % 4]);

            if (angles.All(a => Math.Abs(a - 90.0) <= 20.0))
                return BuildOrientedRectangle(v);

            Vector e01 = v[1] - v[0], e32 = v[2] - v[3];
            Vector e12 = v[2] - v[1], e03 = v[3] - v[0];
            bool parallelA = AngleBetweenDeg(e01, e32) <= 18.0;
            bool parallelB = AngleBetweenDeg(e12, e03) <= 18.0;

            if (parallelA && parallelB)
            {
                Vector avgA = SnapVectorAxis(NormalizeSafe(NormalizeSafe(e01) + NormalizeSafe(e32)), 9.0);
                Vector avgB = NormalizeSafe(NormalizeSafe(e12) + NormalizeSafe(e03));

                double lenA = (e01.Length + e32.Length) * 0.5;
                double lenB = (e12.Length + e03.Length) * 0.5;
                if (Math.Abs(lenA - lenB) / Math.Max(lenA, lenB) < 0.14) lenA = lenB = (lenA + lenB) * 0.5;

                Point c = new((v[0].X + v[1].X + v[2].X + v[3].X) * 0.25, (v[0].Y + v[1].Y + v[2].Y + v[3].Y) * 0.25);
                Vector halfA = avgA * (lenA * 0.5), halfB = avgB * (lenB * 0.5);
                return new[] { c - halfA - halfB, c + halfA - halfB, c + halfA + halfB, c - halfA + halfB };
            }

            if (parallelA)
            {
                Vector dir = SnapVectorAxis(NormalizeSafe(NormalizeSafe(e01) + NormalizeSafe(e32)), 10.0);
                var (p0, p1) = AlignEdgeToDir(v[0], v[1], dir);
                var (p3, p2) = AlignEdgeToDir(v[3], v[2], dir);
                return new[] { p0, p1, p2, p3 };
            }
            if (parallelB)
            {
                Vector dir = SnapVectorAxis(NormalizeSafe(NormalizeSafe(e12) + NormalizeSafe(e03)), 10.0);
                var (p1, p2) = AlignEdgeToDir(v[1], v[2], dir);
                var (p0, p3) = AlignEdgeToDir(v[0], v[3], dir);
                return new[] { p0, p1, p2, p3 };
            }

            return v.ToArray();
        }

        private static Point[] BuildOrientedRectangle(List<Point> v)
        {
            Vector bestEdge = v[1] - v[0];
            for (int i = 1; i < 4; i++)
            {
                Vector e = v[(i + 1) % 4] - v[i];
                if (e.Length > bestEdge.Length) bestEdge = e;
            }

            double deg = NormalizeAngle180(Math.Atan2(bestEdge.Y, bestEdge.X) * 180.0 / Math.PI);
            if (deg < 11.0 || deg > 169.0) deg = 0.0;
            else if (Math.Abs(deg - 90.0) < 11.0) deg = 90.0;
            else if (Math.Abs(deg - 45.0) < 8.0) deg = 45.0;
            else if (Math.Abs(deg - 135.0) < 8.0) deg = 135.0;

            double rad = deg * Math.PI / 180.0;
            Vector ux = new(Math.Cos(rad), Math.Sin(rad)), uy = new(-ux.Y, ux.X);

            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            foreach (var p in v)
            {
                double x = p.X * ux.X + p.Y * ux.Y, y = p.X * uy.X + p.Y * uy.Y;
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }

            double w = maxX - minX, h = maxY - minY;
            double cx = (minX + maxX) * 0.5, cy = (minY + maxY) * 0.5;
            if (Math.Abs(w - h) / Math.Max(w, h) < 0.14) w = h = (w + h) * 0.5;

            Point ToWorld(double lx, double ly) => new(ux.X * lx + uy.X * ly, ux.Y * lx + uy.Y * ly);
            return new[]
            {
                ToWorld(cx - w * 0.5, cy - h * 0.5),
                ToWorld(cx + w * 0.5, cy - h * 0.5),
                ToWorld(cx + w * 0.5, cy + h * 0.5),
                ToWorld(cx - w * 0.5, cy + h * 0.5)
            };
        }

        private static (Point, Point) AlignEdgeToDir(Point a, Point b, Vector dir)
        {
            Point mid = new((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
            double halfProj = ((b.X - a.X) * dir.X + (b.Y - a.Y) * dir.Y) * 0.5;
            return (mid - dir * halfProj, mid + dir * halfProj);
        }

        private static Vector SnapVectorAxis(Vector v, double tolDeg)
        {
            if (v.Length < 1e-5) return new Vector(1, 0);
            double deg = NormalizeAngle180(Math.Atan2(v.Y, v.X) * 180.0 / Math.PI);
            if (deg < tolDeg || deg > 180.0 - tolDeg) return new Vector(v.X >= 0 ? 1 : -1, 0);
            if (Math.Abs(deg - 90.0) < tolDeg) return new Vector(0, v.Y >= 0 ? 1 : -1);
            return v;
        }

        private static Vector NormalizeSafe(Vector v) => v.Length > 1e-5 ? new Vector(v.X / v.Length, v.Y / v.Length) : new Vector(1, 0);
        private static double NormalizeAngle180(double deg) { deg %= 180.0; return deg < 0 ? deg + 180.0 : deg; }

        private static double InteriorAngleDeg(Point prev, Point cur, Point next)
        {
            Vector u = NormalizeSafe(prev - cur), v = NormalizeSafe(next - cur);
            return Math.Acos(Math.Clamp(u.X * v.X + u.Y * v.Y, -1.0, 1.0)) * 180.0 / Math.PI;
        }

        private static double AngleBetweenDeg(Vector a, Vector b)
        {
            Vector u = NormalizeSafe(a), v = NormalizeSafe(b);
            return Math.Acos(Math.Clamp(u.X * v.X + u.Y * v.Y, -1.0, 1.0)) * 180.0 / Math.PI;
        }

        private static Stroke BuildPolylineStroke(Point[] vertices, DrawingAttributes templateDa)
        {
            var spc = new StylusPointCollection();
            for (int i = 0; i < vertices.Length - 1; i++)
            {
                Point a = vertices[i], b = vertices[i + 1];
                int steps = Math.Max(4, (int)((b - a).Length / 10.0));
                for (int s = 0; s < steps; s++)
                {
                    double t = (double)s / steps;
                    spc.Add(new StylusPoint(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
                }
            }
            spc.Add(new StylusPoint(vertices[^1].X, vertices[^1].Y));

            var da = templateDa.Clone();
            da.FitToCurve = false;
            da.IgnorePressure = true;
            return new Stroke(spc, da);
        }

        private static double PointToSegmentDistance(Point p, Point a, Point b)
        {
            Vector ab = b - a;
            double lenSq = ab.LengthSquared;
            if (lenSq < 1e-6) return (p - a).Length;
            double t = Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / lenSq, 0.0, 1.0);
            var proj = new Point(a.X + t * ab.X, a.Y + t * ab.Y);
            return (p - proj).Length;
        }
    }
}