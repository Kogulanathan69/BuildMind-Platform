using BuildMind.Application.Features.PlanEditor.Contracts;

namespace BuildMind.Infrastructure.CaptainIntegration.Assistant;

/// <summary>
/// The same area figures the floor-plan view shows, so the assistant never quotes a different number than the screen.
/// Room polygons are wall centrelines. Net (clear) area removes half the wall thickness along each bounding wall; gross adds
/// the outer half of the exterior walls. Mirrors the frontend's areaBreakdown (shared/plan/architectural-drawing.ts).
/// </summary>
public static class PlanAreas
{
    private const double Eps = 1e-6;
    private static readonly HashSet<string> Circulation = new(StringComparer.Ordinal) { "hallway", "foyer", "circulation" };

    public sealed record Totals(double GrossFloorAreaM2, double NetUsableRoomAreaM2, double CirculationAreaM2);

    private static (double MinX, double MaxX, double MinY, double MaxY) Bounds(RoomDto r) =>
        (r.Polygon.Min(p => (double)p.X), r.Polygon.Max(p => (double)p.X), r.Polygon.Min(p => (double)p.Y), r.Polygon.Max(p => (double)p.Y));

    private static double Length(WallDto w) => Math.Sqrt(Math.Pow((double)w.End.X - (double)w.Start.X, 2) + Math.Pow((double)w.End.Y - (double)w.Start.Y, 2));

    private static double PolygonArea(RoomDto r)
    {
        double sum = 0;
        for (var i = 0; i < r.Polygon.Count; i++)
        {
            var a = r.Polygon[i];
            var b = r.Polygon[(i + 1) % r.Polygon.Count];
            sum += (double)a.X * (double)b.Y - (double)b.X * (double)a.Y;
        }
        return Math.Abs(sum) / 2;
    }

    public static double NetClearArea(FloorDto floor, RoomDto room)
    {
        var (minX, maxX, minY, maxY) = Bounds(room);
        var walls = room.WallIds.Select(id => floor.Walls.FirstOrDefault(w => w.Id == id)).Where(w => w is not null).Select(w => w!).ToArray();
        var area = (maxX - minX) * (maxY - minY);
        foreach (var w in walls) area -= Length(w) * (w.Thickness / 2);

        (double Half, double Len) At(double x, double y, bool vertical)
        {
            foreach (var w in walls)
            {
                double sx = (double)w.Start.X, sy = (double)w.Start.Y, ex = (double)w.End.X, ey = (double)w.End.Y;
                if ((Math.Abs(sx - ex) < Eps) != vertical) continue;
                var touches = vertical
                    ? Math.Abs(sx - x) < Eps && Math.Min(sy, ey) <= y + Eps && Math.Max(sy, ey) >= y - Eps
                    : Math.Abs(sy - y) < Eps && Math.Min(sx, ex) <= x + Eps && Math.Max(sx, ex) >= x - Eps;
                if (touches) return (w.Thickness / 2, Length(w));
            }
            return (0, 0);
        }

        foreach (var (x, y) in new[] { (minX, minY), (maxX, minY), (maxX, maxY), (minX, maxY) })
        {
            var (hv, lv) = At(x, y, true);
            var (hh, lh) = At(x, y, false);
            area += Math.Min(hv, lh) * Math.Min(hh, lv);
        }
        return Math.Max(0, area);
    }

    public static Totals Of(IReadOnlyList<FloorDto> floors)
    {
        double gross = 0, net = 0, circulation = 0;
        foreach (var floor in floors)
        {
            var sides = floor.Rooms.SelectMany(r => r.WallIds).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
            var exterior = floor.Walls.Where(w => sides.GetValueOrDefault(w.Id) == 1).ToArray();
            var footprint = floor.Rooms.Sum(PolygonArea);
            var half = exterior.Length == 0 ? 0 : Math.Max(0, exterior.Max(w => w.Thickness / 2));
            gross += exterior.Length == 0 ? footprint : footprint + exterior.Sum(Length) * half + 4 * half * half;
            foreach (var room in floor.Rooms)
            {
                if (Circulation.Contains(room.Type)) circulation += NetClearArea(floor, room);
                else if (room.Type != "staircase") net += NetClearArea(floor, room);
            }
        }
        return new(Math.Round(gross, 1), Math.Round(net, 1), Math.Round(circulation, 1));
    }
}
