// Polygon triangulation with holes. Port of mapbox/earcut (ISC licence) without z-order hashing; data is 2D flat [x0,y0,x1,y1,...].
using System;
using System.Collections.Generic;

namespace BluWorld.World
{
    public static class Earcut
    {
        sealed class Node { public int i; public double x, y; public Node prev, next; public bool steiner; }

        public static List<int> Triangulate(float[] data, int[] holeIndices)
        {
            var tris = new List<int>();
            bool hasHoles = holeIndices != null && holeIndices.Length > 0;
            int outerLen = hasHoles ? holeIndices[0] * 2 : data.Length;
            Node outer = LinkedList(data, 0, outerLen, true);
            if (outer == null || outer.next == outer.prev) return tris;
            if (hasHoles) outer = EliminateHoles(data, holeIndices, outer);
            EarcutLinked(outer, tris, 0);
            return tris;
        }

        static Node LinkedList(float[] d, int start, int end, bool clockwise)
        {
            Node last = null;
            if (clockwise == (SignedArea(d, start, end) > 0))
                for (int i = start; i < end; i += 2) last = Insert(i / 2, d[i], d[i + 1], last);
            else
                for (int i = end - 2; i >= start; i -= 2) last = Insert(i / 2, d[i], d[i + 1], last);
            if (last != null && Equals(last, last.next)) { Remove(last); last = last.next; }
            return last;
        }

        static Node Filter(Node start, Node end = null)
        {
            if (start == null) return start; if (end == null) end = start;
            Node p = start; bool again;
            do
            {
                again = false;
                if (!p.steiner && (Equals(p, p.next) || Area(p.prev, p, p.next) == 0))
                {
                    Remove(p); p = end = p.prev; if (p == p.next) break; again = true;
                }
                else p = p.next;
            } while (again || p != end);
            return end;
        }

        static void EarcutLinked(Node ear, List<int> tris, int pass)
        {
            if (ear == null) return;
            Node stop = ear; int guard = 0;
            while (ear.prev != ear.next)
            {
                if (++guard > 1000000) return;
                Node prev = ear.prev, next = ear.next;
                if (IsEar(ear))
                {
                    tris.Add(prev.i); tris.Add(ear.i); tris.Add(next.i);
                    Remove(ear); ear = next.next; stop = next.next; continue;
                }
                ear = next;
                if (ear == stop)
                {
                    if (pass == 0) EarcutLinked(Filter(ear), tris, 1);
                    else if (pass == 1) { ear = CureLocalIntersections(Filter(ear), tris); EarcutLinked(ear, tris, 2); }
                    else if (pass == 2) SplitEarcut(ear, tris);
                    break;
                }
            }
        }

        static bool IsEar(Node ear)
        {
            Node a = ear.prev, b = ear, c = ear.next;
            if (Area(a, b, c) >= 0) return false;
            Node p = ear.next.next;
            while (p != ear.prev)
            {
                if (PointInTriangle(a.x, a.y, b.x, b.y, c.x, c.y, p.x, p.y) && Area(p.prev, p, p.next) >= 0) return false;
                p = p.next;
            }
            return true;
        }

        static Node CureLocalIntersections(Node start, List<int> tris)
        {
            Node p = start;
            do
            {
                Node a = p.prev, b = p.next.next;
                if (!Equals(a, b) && Intersects(a, p, p.next, b) && LocallyInside(a, b) && LocallyInside(b, a))
                {
                    tris.Add(a.i); tris.Add(p.i); tris.Add(b.i);
                    Remove(p); Remove(p.next); p = start = b;
                }
                p = p.next;
            } while (p != start);
            return Filter(p);
        }

        static void SplitEarcut(Node start, List<int> tris)
        {
            Node a = start;
            do
            {
                Node b = a.next.next;
                while (b != a.prev)
                {
                    if (a.i != b.i && IsValidDiagonal(a, b))
                    {
                        Node c = SplitPolygon(a, b);
                        a = Filter(a, a.next); c = Filter(c, c.next);
                        EarcutLinked(a, tris, 0); EarcutLinked(c, tris, 0); return;
                    }
                    b = b.next;
                }
                a = a.next;
            } while (a != start);
        }

        static Node EliminateHoles(float[] d, int[] holes, Node outer)
        {
            var queue = new List<Node>();
            for (int i = 0; i < holes.Length; i++)
            {
                int start = holes[i] * 2, end = i < holes.Length - 1 ? holes[i + 1] * 2 : d.Length;
                Node list = LinkedList(d, start, end, false);
                if (list == null) continue;
                if (list == list.next) list.steiner = true;
                queue.Add(GetLeftmost(list));
            }
            queue.Sort((p, q) => p.x.CompareTo(q.x));
            foreach (var h in queue) outer = EliminateHole(h, outer);
            return outer;
        }

        static Node EliminateHole(Node hole, Node outer)
        {
            Node bridge = FindHoleBridge(hole, outer);
            if (bridge == null) return outer;
            Node bridgeReverse = SplitPolygon(bridge, hole);
            Filter(bridgeReverse, bridgeReverse.next);
            return Filter(bridge, bridge.next);
        }

        static Node FindHoleBridge(Node hole, Node outer)
        {
            Node p = outer; double hx = hole.x, hy = hole.y, qx = double.NegativeInfinity; Node m = null;
            do
            {
                if (hy <= p.y && hy >= p.next.y && p.next.y != p.y)
                {
                    double x = p.x + (hy - p.y) * (p.next.x - p.x) / (p.next.y - p.y);
                    if (x <= hx && x > qx) { qx = x; m = p.x < p.next.x ? p : p.next; if (x == hx) return m; }
                }
                p = p.next;
            } while (p != outer);
            if (m == null) return null;
            Node stop = m; double mx = m.x, my = m.y, tanMin = double.PositiveInfinity;
            p = m;
            do
            {
                if (hx >= p.x && p.x >= mx && hx != p.x &&
                    PointInTriangle(hy < my ? hx : qx, hy, mx, my, hy < my ? qx : hx, hy, p.x, p.y))
                {
                    double tan = Math.Abs(hy - p.y) / (hx - p.x);
                    if (LocallyInside(p, hole) && (tan < tanMin || (tan == tanMin && (p.x > m.x || (p.x == m.x && SectorContainsSector(m, p))))))
                    { m = p; tanMin = tan; }
                }
                p = p.next;
            } while (p != stop);
            return m;
        }

        static bool SectorContainsSector(Node m, Node p) { return Area(m.prev, m, p.prev) < 0 && Area(p.next, m, m.next) < 0; }
        static Node GetLeftmost(Node start) { Node p = start, l = start; do { if (p.x < l.x || (p.x == l.x && p.y < l.y)) l = p; p = p.next; } while (p != start); return l; }
        static bool PointInTriangle(double ax, double ay, double bx, double by, double cx, double cy, double px, double py)
        {
            return (cx - px) * (ay - py) >= (ax - px) * (cy - py) && (ax - px) * (by - py) >= (bx - px) * (ay - py) && (bx - px) * (cy - py) >= (cx - px) * (by - py);
        }
        static bool IsValidDiagonal(Node a, Node b)
        {
            return a.next.i != b.i && a.prev.i != b.i && !IntersectsPolygon(a, b) &&
                   (LocallyInside(a, b) && LocallyInside(b, a) && MiddleInside(a, b) && (Area(a.prev, a, b.prev) != 0 || Area(a, b.prev, b) != 0) ||
                    Equals(a, b) && Area(a.prev, a, a.next) > 0 && Area(b.prev, b, b.next) > 0);
        }
        static double Area(Node p, Node q, Node r) { return (q.y - p.y) * (r.x - q.x) - (q.x - p.x) * (r.y - q.y); }
        static bool Equals(Node a, Node b) { return a.x == b.x && a.y == b.y; }
        static bool Intersects(Node p1, Node q1, Node p2, Node q2)
        {
            int o1 = Sign(Area(p1, q1, p2)), o2 = Sign(Area(p1, q1, q2)), o3 = Sign(Area(p2, q2, p1)), o4 = Sign(Area(p2, q2, q1));
            if (o1 != o2 && o3 != o4) return true;
            if (o1 == 0 && OnSegment(p1, p2, q1)) return true; if (o2 == 0 && OnSegment(p1, q2, q1)) return true;
            if (o3 == 0 && OnSegment(p2, p1, q2)) return true; if (o4 == 0 && OnSegment(p2, q1, q2)) return true;
            return false;
        }
        static bool OnSegment(Node p, Node q, Node r) { return q.x <= Math.Max(p.x, r.x) && q.x >= Math.Min(p.x, r.x) && q.y <= Math.Max(p.y, r.y) && q.y >= Math.Min(p.y, r.y); }
        static int Sign(double v) { return v > 0 ? 1 : v < 0 ? -1 : 0; }
        static bool IntersectsPolygon(Node a, Node b)
        {
            Node p = a;
            do { if (p.i != a.i && p.next.i != a.i && p.i != b.i && p.next.i != b.i && Intersects(p, p.next, a, b)) return true; p = p.next; } while (p != a);
            return false;
        }
        static bool LocallyInside(Node a, Node b)
        {
            return Area(a.prev, a, a.next) < 0 ? Area(a, b, a.next) >= 0 && Area(a, a.prev, b) >= 0 : Area(a, b, a.prev) < 0 || Area(a, a.next, b) < 0;
        }
        static bool MiddleInside(Node a, Node b)
        {
            Node p = a; bool inside = false; double px = (a.x + b.x) / 2, py = (a.y + b.y) / 2;
            do
            {
                if (((p.y > py) != (p.next.y > py)) && p.next.y != p.y && (px < (p.next.x - p.x) * (py - p.y) / (p.next.y - p.y) + p.x)) inside = !inside;
                p = p.next;
            } while (p != a);
            return inside;
        }
        static Node SplitPolygon(Node a, Node b)
        {
            Node a2 = new Node { i = a.i, x = a.x, y = a.y }, b2 = new Node { i = b.i, x = b.x, y = b.y };
            Node an = a.next, bp = b.prev;
            a.next = b; b.prev = a; a2.next = an; an.prev = a2; b2.next = a2; a2.prev = b2; bp.next = b2; b2.prev = bp;
            return b2;
        }
        static Node Insert(int i, double x, double y, Node last)
        {
            var p = new Node { i = i, x = x, y = y };
            if (last == null) { p.prev = p; p.next = p; }
            else { p.next = last.next; p.prev = last; last.next.prev = p; last.next = p; }
            return p;
        }
        static void Remove(Node p) { p.next.prev = p.prev; p.prev.next = p.next; }
        static double SignedArea(float[] d, int start, int end)
        {
            double sum = 0;
            for (int i = start, j = end - 2; i < end; i += 2) { sum += (d[j] - d[i]) * (d[i + 1] + d[j + 1]); j = i; }
            return sum;
        }
    }
}
