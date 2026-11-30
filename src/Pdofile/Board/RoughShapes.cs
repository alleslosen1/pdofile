using System.Numerics;
using Pdofile.Ink;

namespace Pdofile.Board;

/// <summary>
/// Hand-drawn shapes for the blackboard: outlines traced twice with a little wobble, and hatched
/// fills. Everything is an ordinary stroke, so erasing, lasso and saving treat it like any ink.
/// The same seed gives the same wobble, so a shape doesn't shimmer while it is dragged out.
/// </summary>
public static class RoughShapes
{
    const float HatchAngle = -41 * MathF.PI / 180;
    const int MaxHatchLines = 600;

    public static List<Stroke> FromDrag(Tool tool, int page, Vector2 a, Vector2 b, bool shift, ToolSettings st, int seed)
    {
        var c = new Context(page, st.PenWidth / 2, st.PenColor, st.Sloppiness, new Random(seed));
        switch (tool)
        {
            case Tool.Line:
                c.Trace(a, Shapes.SnapAngle(a, b, shift));
                break;
            case Tool.Arrow:
                AddArrow(c, a, Shapes.SnapAngle(a, b, shift));
                break;
            case Tool.Rect:
            {
                var box = Box.Around(a, Shapes.Square(a, b, shift));
                Vector2[] v = [new(box.MinX, box.MinY), new(box.MaxX, box.MinY), new(box.MaxX, box.MaxY), new(box.MinX, box.MaxY)];
                AddFill(c, v, st);
                c.TraceClosed(v);
                break;
            }
            case Tool.Diamond:
            {
                var box = Box.Around(a, Shapes.Square(a, b, shift));
                var m = box.Center;
                Vector2[] v = [new(m.X, box.MinY), new(box.MaxX, m.Y), new(m.X, box.MaxY), new(box.MinX, m.Y)];
                AddFill(c, v, st);
                c.TraceClosed(v);
                break;
            }
            case Tool.Ellipse:
            {
                var box = Box.Around(a, Shapes.Square(a, b, shift));
                float rx = box.Width / 2, ry = box.Height / 2;
                var v = new Vector2[48];
                for (int i = 0; i < v.Length; i++)
                {
                    float t = i * 2 * MathF.PI / v.Length;
                    v[i] = box.Center + new Vector2(rx * MathF.Cos(t), ry * MathF.Sin(t));
                }
                AddFill(c, v, st);
                AddEllipse(c, box.Center, rx, ry);
                break;
            }
            default:
                return Shapes.FromDrag(tool, page, a, b, shift, st, c.R, c.Color);
        }
        return c.Output;
    }

    static void AddArrow(Context c, Vector2 a, Vector2 b)
    {
        c.Trace(a, b);
        float len = Vector2.Distance(a, b);
        if (len < 1) return;
        float size = MathF.Min(len * 0.3f, 14 + 3 * c.R);
        var dir = Vector2.Normalize(a - b);
        foreach (float angle in new[] { 0.45f, -0.45f })
            c.Trace(b, b + Vector2.TransformNormal(dir, Matrix3x2.CreateRotation(angle)) * size);
    }

    static void AddEllipse(Context c, Vector2 center, float rx, float ry)
    {
        if (c.Sloppy == 0 || rx < 1e-3f || ry < 1e-3f)
        {
            c.Output.AddRange(Shapes.Ellipse(c.Page, center, rx, ry, c.R, c.Color));
            return;
        }
        // A fixed number of anchors: the wobble stays put as the shape grows.
        const int anchors = 12;
        float amp = c.Sloppy * MathF.Min(1.6f, MathF.Min(rx, ry) / 8);
        for (int pass = 0; pass < 2; pass++)
        {
            float start = c.Rnd.NextSingle() * 2 * MathF.PI;
            float sweep = 2 * MathF.PI + 0.15f + c.Rnd.NextSingle() * 0.25f;   // ends overlap, as a pen would
            var pts = new InkPoint[anchors + 2];
            for (int i = 0; i < pts.Length; i++)
            {
                float t = start + sweep * i / (pts.Length - 1);
                var p = center + new Vector2((rx + c.Jitter(amp)) * MathF.Cos(t), (ry + c.Jitter(amp)) * MathF.Sin(t));
                pts[i] = new InkPoint(p.X, p.Y, c.R);
            }
            c.Output.Add(new Stroke { Page = c.Page, Points = pts, Color = c.Color, Smooth = true });
        }
    }

    static void AddFill(Context c, Vector2[] outline, ToolSettings st)
    {
        if (st.FillColor == ToolSettings.NoFill) return;
        float gap = MathF.Max(4, st.PenWidth * 4), r = st.PenWidth / 4;
        switch (st.FillStyle)
        {
            case FillStyle.Solid:
                Hatch(c, outline, st.FillColor, 0, 2, 2, solid: true);
                break;
            case FillStyle.Cross:
                Hatch(c, outline, st.FillColor, HatchAngle, gap, r, solid: false);
                Hatch(c, outline, st.FillColor, HatchAngle + MathF.PI / 2, gap, r, solid: false);
                break;
            default:
                Hatch(c, outline, st.FillColor, HatchAngle, gap, r, solid: false);
                break;
        }
    }

    /// <summary>Parallel lines across a polygon: rotate it so they are horizontal, scan, rotate back.</summary>
    static void Hatch(Context c, Vector2[] outline, uint color, float angle, float gap, float r, bool solid)
    {
        var toFlat = Matrix3x2.CreateRotation(-angle);
        var back = Matrix3x2.CreateRotation(angle);
        var flat = outline.Select(p => Vector2.Transform(p, toFlat)).ToArray();
        float minY = flat.Min(p => p.Y), maxY = flat.Max(p => p.Y);
        if (maxY - minY > gap * MaxHatchLines)
        {
            float grow = (maxY - minY) / (gap * MaxHatchLines);
            gap *= grow;
            if (solid) r *= grow;
        }
        var xs = new List<float>();
        for (float y = minY + gap / 2; y < maxY; y += gap)
        {
            xs.Clear();
            for (int i = 0; i < flat.Length; i++)
            {
                var p = flat[i];
                var q = flat[(i + 1) % flat.Length];
                if ((p.Y <= y) != (q.Y <= y)) xs.Add(p.X + (y - p.Y) / (q.Y - p.Y) * (q.X - p.X));
            }
            xs.Sort();
            for (int i = 0; i + 1 < xs.Count; i += 2)
            {
                float x0 = xs[i] + r, x1 = xs[i + 1] - r;
                if (x1 <= x0) continue;
                c.Output.Add(c.Wobble(Vector2.Transform(new Vector2(x0, y), back), Vector2.Transform(new Vector2(x1, y), back),
                    r, color, solid ? 0 : c.Sloppy * 0.5f, fill: true));
            }
        }
    }

    sealed class Context(int page, float r, uint color, int sloppy, Random rnd)
    {
        public readonly int Page = page;
        public readonly float R = r;
        public readonly uint Color = color;
        public readonly int Sloppy = sloppy;
        public readonly Random Rnd = rnd;
        public readonly List<Stroke> Output = new();

        public float Jitter(float amp) => (Rnd.NextSingle() * 2 - 1) * amp;

        /// <summary>One side of a shape: drawn twice when hand-drawn, so it looks gone over.</summary>
        public void Trace(Vector2 a, Vector2 b)
        {
            for (int pass = 0; pass < (Sloppy > 0 ? 2 : 1); pass++)
                Output.Add(Wobble(a, b, R, Color, Sloppy, fill: false));
        }

        public void TraceClosed(Vector2[] v)
        {
            for (int i = 0; i < v.Length; i++) Trace(v[i], v[(i + 1) % v.Length]);
        }

        public Stroke Wobble(Vector2 a, Vector2 b, float r, uint color, float sloppy, bool fill)
        {
            float len = Vector2.Distance(a, b);
            if (sloppy <= 0 || len < 1e-3f)
                return new Stroke { Page = Page, Points = [new(a.X, a.Y, r), new(b.X, b.Y, r)], Color = color, Smooth = false, IsFill = fill };
            var dir = (b - a) / len;
            var n = new Vector2(-dir.Y, dir.X);
            // Long lines wander proportionally less, or they would read as curves.
            float gain = Math.Clamp(1.3f - len / 600, 0.4f, 1f);
            float amp = sloppy * gain * MathF.Min(1.6f, len / 10);
            float bow = sloppy * Jitter(MathF.Min(len / 40, 3f));
            float t1 = 0.3f + Rnd.NextSingle() * 0.15f, t2 = 0.6f + Rnd.NextSingle() * 0.15f;
            Vector2[] p =
            [
                a + new Vector2(Jitter(amp), Jitter(amp)),
                a + dir * len * t1 + n * (bow + Jitter(amp / 2)),
                a + dir * len * t2 + n * (bow + Jitter(amp / 2)),
                b + new Vector2(Jitter(amp), Jitter(amp)),
            ];
            return new Stroke { Page = Page, Points = p.Select(q => new InkPoint(q.X, q.Y, r)).ToArray(), Color = color, Smooth = true, IsFill = fill };
        }
    }
}
