using System;
using System.Collections.Generic;
using System.Linq;

namespace CS2MCP
{
    /// <summary>
    /// Plans a walkway from a building's entrance to the edge of its lot that keeps
    /// clear of the ground floor. The game itself joins a spawn point to the nearest
    /// walkable lane in a straight line, through walls if need be.
    /// Coordinates are metres from the asset's origin, +z is the front (road side).
    /// Knows nothing of the game, so that it can be tested without it.
    /// </summary>
    public sealed class EntrancePath
    {
        /// <summary>Model faces between these heights block the way.</summary>
        public const double Low = 0.15, High = 2.0;
        private const double Cell = 0.25;
        /// <summary>Metres kept from walls, and the distance below which a way costs more.</summary>
        private const double Clear = 0.6, Comfort = 2.0;
        private const double StepOut = 1.0;
        /// <summary>Built-in buildings end their walkway this far inside the edge; the game joins it to the sidewalk.</summary>
        private const double Inset = 1.2;
        /// <summary>Around the door the walls may be closer than the clearance.</summary>
        private const double DoorRadius = 2.0;

        public static readonly string[] Edges = { "front", "back", "left", "right" };

        public struct Point
        {
            public double X, Z;
            public Point(double x, double z) { X = x; Z = z; }
            public double To(Point other) { return Math.Sqrt((X - other.X) * (X - other.X) + (Z - other.Z) * (Z - other.Z)); }
        }

        public sealed class Result
        {
            public List<Point> Points;
            public string Edge;
            public double Length;
            public double WallClearance;
        }

        private readonly double m_HalfX, m_HalfZ;
        private readonly int m_Width, m_Height;
        private readonly bool[] m_Wall;
        private double[] m_Distance;

        public EntrancePath(int lotWidth, int lotDepth)
        {
            m_HalfX = lotWidth * 4.0;
            m_HalfZ = lotDepth * 4.0;
            m_Width = (int)Math.Round(2 * m_HalfX / Cell) + 1;
            m_Height = (int)Math.Round(2 * m_HalfZ / Cell) + 1;
            m_Wall = new bool[m_Width * m_Height];
        }

        /// <summary>One model triangle as x, y (up), z of its three corners.</summary>
        public void AddTriangle(double[] c)
        {
            List<double[]> shape = Clip(Clip(new List<double[]>
            {
                new[] { c[0], c[1], c[2] }, new[] { c[3], c[4], c[5] }, new[] { c[6], c[7], c[8] },
            }, Low, true), High, false);
            if (shape.Count == 0)
            {
                return;
            }
            m_Distance = null;
            for (int i = 0; i < shape.Count; i++)
            {
                double[] a = shape[i], b = shape[(i + 1) % shape.Count];
                double length = Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[2] - b[2]) * (a[2] - b[2]));
                int steps = Math.Max(1, (int)Math.Ceiling(Math.Min(length, 4000) / (Cell / 2)));
                for (int s = 0; s <= steps; s++)
                {
                    Block(a[0] + (b[0] - a[0]) * s / steps, a[2] + (b[2] - a[2]) * s / steps);
                }
            }
            int column0 = Math.Max(0, Column(shape.Min(p => p[0]))), column1 = Math.Min(m_Width - 1, Column(shape.Max(p => p[0])));
            int row0 = Math.Max(0, Row(shape.Min(p => p[2]))), row1 = Math.Min(m_Height - 1, Row(shape.Max(p => p[2])));
            for (int row = row0; row <= row1; row++)
            {
                for (int column = column0; column <= column1; column++)
                {
                    int cell = row * m_Width + column;
                    if (!m_Wall[cell] && Contains(shape, At(cell)))
                    {
                        m_Wall[cell] = true;
                    }
                }
            }
        }

        /// <summary>Null and a reason when there is no way.</summary>
        public Result Plan(double x, double z, double? facing, string edge, out string problem)
        {
            problem = null;
            double[] distance = Distances();
            var entrance = new Point(x, z);
            int door = CellOf(entrance);
            if (door < 0)
            {
                problem = "the entrance is outside the lot";
                return null;
            }
            Point start = entrance;
            if (distance[door] <= 0)
            {
                // A point right at the door can fall on the wall's cell; begin at the nearest free one.
                int[] free = Enumerable.Range(0, distance.Length)
                    .Where(c => distance[c] > 0 && At(c).To(entrance) <= 1.0).OrderBy(c => At(c).To(entrance)).Take(1).ToArray();
                if (free.Length == 0)
                {
                    problem = "the entrance is inside a wall; move it in front of the door";
                    return null;
                }
                start = At(free[0]);
            }
            if (facing.HasValue)
            {
                double angle = facing.Value * Math.PI / 180;
                var step = new Point(x + StepOut * Math.Sin(angle), z + StepOut * Math.Cos(angle));
                int cell = CellOf(step);
                if (cell >= 0 && distance[cell] > Clear)
                {
                    start = step;
                }
            }

            Func<int, bool> open = c => distance[c] > (At(c).To(entrance) < DoorRadius ? 0 : Clear);
            int[] came;
            double[] cost;
            int end = Search(CellOf(start), open, c => IsGoal(c, edge), out came, out cost);
            if (end < 0)
            {
                problem = $"no way from the entrance to the {edge} edge of the lot; enlarge the lot or choose another edge";
                return null;
            }
            var cells = new List<int>();
            for (int c = end; c >= 0; c = came[c])
            {
                cells.Add(c);
            }
            cells.Reverse();

            var points = new List<Point> { start };
            for (int i = 0; i < cells.Count - 1;)
            {
                // Fewest corners: a straight piece is taken when it costs little more than the walked cells.
                int j = cells.Count - 1;
                for (; j > i + 1; j--)
                {
                    double straight = LineCost(At(cells[i]), At(cells[j]), open);
                    if (straight <= (cost[cells[j]] - cost[cells[i]]) * 1.05)
                    {
                        break;
                    }
                }
                points.Add(At(cells[j]));
                i = j;
            }
            if (start.To(entrance) > 0)
            {
                points.Insert(0, entrance);
            }
            points = WithoutShortPieces(points);

            double clearance = double.MaxValue;
            double length = 0;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                double piece = points[i].To(points[i + 1]);
                length += piece;
                int steps = Math.Max(1, (int)Math.Ceiling(piece / (Cell / 2)));
                for (int s = 0; s <= steps; s++)
                {
                    Point p = Between(points[i], points[i + 1], (double)s / steps);
                    if (p.To(entrance) >= DoorRadius)
                    {
                        clearance = Math.Min(clearance, distance[CellOf(p)]);
                    }
                }
            }
            if (clearance <= 0)
            {
                problem = "the simplified path touches a wall; move the entrance a little";
                return null;
            }
            return new Result
            {
                Points = points.Select(p => new Point(Math.Round(p.X, 2), Math.Round(p.Z, 2))).ToList(),
                Edge = Edges.OrderBy(name => ToEdge(points[points.Count - 1], name)).First(),
                Length = Math.Round(length, 1),
                WallClearance = Math.Round(clearance == double.MaxValue ? distance[CellOf(points[points.Count - 1])] : clearance, 2),
            };
        }

        /// <summary>Ground floor from above, one character per metre, front at the bottom, +x at the left.</summary>
        public string[] Map(IList<Point> path)
        {
            double[] distance = Distances();
            int per = (int)Math.Round(1 / Cell);
            int rows = (m_Height - 1) / per, columns = (m_Width - 1) / per;
            var map = new char[rows][];
            for (int row = 0; row < rows; row++)
            {
                map[row] = new char[columns];
                for (int column = 0; column < columns; column++)
                {
                    bool blocked = false;
                    for (int i = 0; i < per * per; i++)
                    {
                        blocked |= distance[(row * per + i / per) * m_Width + column * per + i % per] <= 0;
                    }
                    map[row][columns - 1 - column] = blocked ? '#' : '.';
                }
            }
            for (int i = 0; path != null && i < path.Count; i++)
            {
                double piece = i == 0 ? 0 : path[i - 1].To(path[i]);
                int steps = Math.Max(1, (int)Math.Ceiling(piece * 4));
                for (int s = i == 0 ? steps : 0; s <= steps; s++)
                {
                    Point p = i == 0 ? path[0] : Between(path[i - 1], path[i], (double)s / steps);
                    int row = Math.Max(0, Math.Min(rows - 1, (int)Math.Floor(p.Z + m_HalfZ)));
                    int column = Math.Max(0, Math.Min(columns - 1, (int)Math.Floor(p.X + m_HalfX)));
                    ref char spot = ref map[row][columns - 1 - column];
                    spot = i == 0 ? 'E' : spot == 'E' ? 'E' : '*';
                }
            }
            return map.Select(row => new string(row)).ToArray();
        }

        private static List<double[]> Clip(List<double[]> shape, double level, bool keepAbove)
        {
            var kept = new List<double[]>();
            for (int i = 0; i < shape.Count; i++)
            {
                double[] a = shape[i], b = shape[(i + 1) % shape.Count];
                bool insideA = keepAbove ? a[1] >= level : a[1] <= level;
                bool insideB = keepAbove ? b[1] >= level : b[1] <= level;
                if (insideA)
                {
                    kept.Add(a);
                }
                if (insideA != insideB)
                {
                    double t = (level - a[1]) / (b[1] - a[1]);
                    kept.Add(new[] { a[0] + t * (b[0] - a[0]), level, a[2] + t * (b[2] - a[2]) });
                }
            }
            return kept;
        }

        private static bool Contains(List<double[]> shape, Point p)
        {
            bool left = false, right = false;
            double area = 0;
            for (int i = 0; i < shape.Count; i++)
            {
                double[] a = shape[i], b = shape[(i + 1) % shape.Count];
                double side = (b[0] - a[0]) * (p.Z - a[2]) - (b[2] - a[2]) * (p.X - a[0]);
                left |= side > 0;
                right |= side < 0;
                area += a[0] * b[2] - b[0] * a[2];
            }
            return Math.Abs(area) > 1e-6 && !(left && right);
        }

        private void Block(double x, double z)
        {
            int cell = CellOf(new Point(x, z));
            if (cell >= 0)
            {
                m_Wall[cell] = true;
            }
        }

        private int Column(double x) { return (int)Math.Round((x + m_HalfX) / Cell); }

        private int Row(double z) { return (int)Math.Round((z + m_HalfZ) / Cell); }

        private Point At(int cell) { return new Point(cell % m_Width * Cell - m_HalfX, cell / m_Width * Cell - m_HalfZ); }

        private int CellOf(Point p)
        {
            int column = Column(p.X), row = Row(p.Z);
            return column < 0 || row < 0 || column >= m_Width || row >= m_Height ? -1 : row * m_Width + column;
        }

        private static Point Between(Point a, Point b, double t) { return new Point(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t); }

        private double ToEdge(Point p, string edge)
        {
            return edge == "front" ? m_HalfZ - p.Z : edge == "back" ? m_HalfZ + p.Z : edge == "right" ? m_HalfX - p.X : m_HalfX + p.X;
        }

        private bool IsGoal(int cell, string edge)
        {
            Point p = At(cell);
            return edge == "nearest" ? Edges.Any(name => ToEdge(p, name) <= Inset + Cell / 2) : ToEdge(p, edge) <= Inset + Cell / 2;
        }

        /// <summary>Metres from every cell to the nearest wall; 0 inside the building.</summary>
        private double[] Distances()
        {
            if (m_Distance != null)
            {
                return m_Distance;
            }
            // Walls may be hollow: what cannot be reached from the edge of the lot counts as inside.
            var outside = new bool[m_Wall.Length];
            var queue = new Queue<int>();
            Action<int> visit = c =>
            {
                if (!m_Wall[c] && !outside[c])
                {
                    outside[c] = true;
                    queue.Enqueue(c);
                }
            };
            for (int c = 0; c < m_Wall.Length; c++)
            {
                if (c < m_Width || c >= m_Wall.Length - m_Width || c % m_Width == 0 || c % m_Width == m_Width - 1)
                {
                    visit(c);
                }
            }
            while (queue.Count > 0)
            {
                int c = queue.Dequeue(), column = c % m_Width;
                if (column > 0) visit(c - 1);
                if (column < m_Width - 1) visit(c + 1);
                if (c >= m_Width) visit(c - m_Width);
                if (c < m_Wall.Length - m_Width) visit(c + m_Width);
            }

            // Squared distance, first along the columns, then along the rows (lower envelope of parabolas).
            const double far = 1e12;
            var squared = new double[m_Wall.Length];
            for (int column = 0; column < m_Width; column++)
            {
                double last = far;
                for (int row = 0; row < m_Height; row++)
                {
                    last = outside[row * m_Width + column] ? last + 1 : 0;
                    squared[row * m_Width + column] = last;
                }
                last = far;
                for (int row = m_Height - 1; row >= 0; row--)
                {
                    int c = row * m_Width + column;
                    last = outside[c] ? last + 1 : 0;
                    double nearest = Math.Min(squared[c], last);
                    squared[c] = nearest >= far ? far : nearest * nearest;
                }
            }
            var result = new double[m_Wall.Length];
            var centers = new int[m_Width];
            var from = new double[m_Width + 1];
            for (int row = 0; row < m_Height; row++)
            {
                int offset = row * m_Width, k = 0;
                centers[0] = 0;
                from[0] = double.NegativeInfinity;
                from[1] = double.PositiveInfinity;
                for (int q = 1; q < m_Width; q++)
                {
                    double at;
                    while ((at = (squared[offset + q] + (double)q * q - squared[offset + centers[k]] - (double)centers[k] * centers[k])
                        / (2.0 * (q - centers[k]))) <= from[k])
                    {
                        k--;
                    }
                    centers[++k] = q;
                    from[k] = at;
                    from[k + 1] = double.PositiveInfinity;
                }
                k = 0;
                for (int q = 0; q < m_Width; q++)
                {
                    while (from[k + 1] < q)
                    {
                        k++;
                    }
                    double d = (double)(q - centers[k]) * (q - centers[k]) + squared[offset + centers[k]];
                    result[offset + q] = Math.Min(Math.Sqrt(d) * Cell, 1000);
                }
            }
            return m_Distance = result;
        }

        private double StepCost(int cell)
        {
            double d = m_Distance[cell];
            return d >= Comfort ? 1 : 1 + 3 * (Comfort - d) / Comfort;
        }

        private int Search(int start, Func<int, bool> open, Func<int, bool> goal, out int[] came, out double[] cost)
        {
            int[] cameFrom = Enumerable.Repeat(-1, m_Wall.Length).ToArray();
            double[] best = Enumerable.Repeat(double.MaxValue, m_Wall.Length).ToArray();
            came = cameFrom;
            cost = best;
            var next = new SortedSet<Tuple<double, int>> { Tuple.Create(0.0, start) };
            best[start] = 0;
            while (next.Count > 0)
            {
                Tuple<double, int> first = next.Min;
                next.Remove(first);
                int c = first.Item2;
                if (goal(c))
                {
                    return c;
                }
                for (int i = 0; i < 9; i++)
                {
                    int dc = i % 3 - 1, dr = i / 3 - 1;
                    int column = c % m_Width + dc, row = c / m_Width + dr;
                    if (i == 4 || column < 0 || row < 0 || column >= m_Width || row >= m_Height)
                    {
                        continue;
                    }
                    int n = row * m_Width + column;
                    if (!open(n))
                    {
                        continue;
                    }
                    double g = first.Item1 + (dc != 0 && dr != 0 ? 1.41421356 : 1) * StepCost(n);
                    if (g < best[n])
                    {
                        next.Remove(Tuple.Create(best[n], n));
                        best[n] = g;
                        cameFrom[n] = c;
                        next.Add(Tuple.Create(g, n));
                    }
                }
            }
            return -1;
        }

        /// <summary>Cost of the straight line in cells; infinite when something is in the way.</summary>
        private double LineCost(Point a, Point b, Func<int, bool> open)
        {
            int steps = Math.Max(1, (int)Math.Ceiling(a.To(b) / Cell * 2));
            double total = 0;
            for (int s = 0; s <= steps; s++)
            {
                int cell = CellOf(Between(a, b, (double)s / steps));
                if (!open(cell))
                {
                    return double.PositiveInfinity;
                }
                total += StepCost(cell);
            }
            return total / (steps + 1) * a.To(b) / Cell;
        }

        /// <summary>The network tool dislikes very short pieces.</summary>
        private List<Point> WithoutShortPieces(List<Point> points)
        {
            Point last = points[points.Count - 1];
            var kept = new List<Point> { points[0] };
            for (int i = 1; i < points.Count - 1; i++)
            {
                if (points[i].To(kept[kept.Count - 1]) >= 2.0 && points[i].To(last) >= 2.0)
                {
                    kept.Add(points[i]);
                }
            }
            kept.Add(last);
            return kept;
        }
    }
}
