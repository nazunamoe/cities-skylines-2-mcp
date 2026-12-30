using System;
using System.Linq;

namespace CS2MCP
{
    public static class EntrancePathTests
    {
        private static void Wall(EntrancePath plan, double x0, double z0, double x1, double z1, double bottom, double top)
        {
            plan.AddTriangle(new[] { x0, bottom, z0, x1, bottom, z1, x1, top, z1 });
            plan.AddTriangle(new[] { x0, bottom, z0, x1, top, z1, x0, top, z0 });
        }

        private static EntrancePath Box(double bottom, double top)
        {
            var plan = new EntrancePath(5, 5);
            Wall(plan, -8, -8, 8, -8, bottom, top);
            Wall(plan, 8, -8, 8, 8, bottom, top);
            Wall(plan, 8, 8, -8, 8, bottom, top);
            Wall(plan, -8, 8, -8, -8, bottom, top);
            return plan;
        }

        public static int Run()
        {
            int checks = 0;
            Action<bool, string> check = (ok, what) =>
            {
                if (!ok) throw new Exception("entrance path: " + what);
                checks++;
            };
            string problem;

            EntrancePath box = Box(0, 90);
            EntrancePath.Result front = box.Plan(0, 8.5, 0, "front", out problem);
            check(front != null && front.Edge == "front" && front.Length > 9 && front.Length < 11, "a front door leads straight out: " + problem);
            check(front.Points.Count == 2, "a straight way needs no corners");

            EntrancePath.Result back = box.Plan(2, -8.5, 180, "front", out problem);
            check(back != null && back.Edge == "front" && back.Length > 27, "a back door leads around the building: " + problem);
            check(back.WallClearance >= 0.6, "the way keeps clear of the walls: " + back.WallClearance);
            check(back.Points.All(p => Math.Abs(p.X) > 8 || Math.Abs(p.Z) > 8), "no corner is inside the building");
            check(back.Points[0].X == 2 && back.Points[0].Z == -8.5, "the way begins at the entrance");
            check(back.Points.Last().Z >= 18.5 && back.Points.Last().Z <= 19, "the way ends just inside the front edge");

            check(box.Plan(2, -8.5, 180, "nearest", out problem).Edge == "back", "the nearest edge is the one behind");
            check(box.Plan(0, 8, 0, "front", out problem) != null, "a point on the wall's cell still works: " + problem);
            check(box.Plan(0, 0, null, "front", out problem) == null && problem.Contains("inside"), "a hollow building is solid");
            check(box.Plan(0, 25, null, "front", out problem) == null && problem.Contains("outside"), "points off the lot are refused");

            EntrancePath raised = Box(3, 90);
            check(raised.Plan(0, 0, null, "front", out problem) != null, "one can walk under a raised building: " + problem);
            var paved = new EntrancePath(5, 5);
            paved.AddTriangle(new[] { -100.0, 0.1, -100, 100, 0.1, -100, 0, 0.1, 100 });
            check(paved.Plan(0, 0, null, "front", out problem) != null, "pavement does not block: " + problem);

            var slab = new EntrancePath(5, 5);
            slab.AddTriangle(new[] { -100.0, 1, 10, 100, 1, 10, 0, 1, 14 });
            check(slab.Plan(0, 0, null, "front", out problem) == null && problem.Contains("no way"), "a barrier across the lot is reported");

            string[] map = box.Map(front.Points);
            check(map.Length == 40 && map.All(r => r.Length == 40), "one character per metre");
            check(map[20][20] == '#' && map[0][0] == '.' && map.Any(r => r.Contains("E")) && map[35].Contains("*"), "the map shows walls and way");
            return checks;
        }
    }
}
