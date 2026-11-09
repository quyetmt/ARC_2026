// Read-only: full per-view grid shape in L1 vs L2..L5: curves (count/endpoints), leaders (elbow/end/anchor), bubbles, extent types.
var L1 = document.GetElement(new ElementId(1350581L)) as View;
long[] ids = { 1350631, 1350675, 1350701, 1350727 };
var sb = new System.Text.StringBuilder();
System.Func<XYZ, string> P = p => p == null ? "null" : "(" + p.X.ToString("F2") + "," + p.Y.ToString("F2") + ")";
System.Func<Grid, View, string> Shape = (g, v) => {
    var s = new System.Text.StringBuilder();
    var cs = g.GetCurvesInView(DatumExtentType.ViewSpecific, v);
    s.Append("curves=" + cs.Count);
    foreach (var c in cs) s.Append(" " + (c is Line ? "Line" : (c is Arc ? "Arc" : "Curve")) + P(c.GetEndPoint(0)) + "->" + P(c.GetEndPoint(1)));
    foreach (DatumEnds end in new[] { DatumEnds.End0, DatumEnds.End1 })
    {
        s.Append(" | " + end + ": ext=" + g.GetDatumExtentTypeInView(end, v) + " bubble=" + g.IsBubbleVisibleInView(end, v));
        var ld = g.GetLeader(end, v);
        if (ld != null) s.Append(" leader[elbow=" + P(ld.Elbow) + " end=" + P(ld.End) + " anchor=" + P(ld.Anchor) + "]");
        else s.Append(" leader=none");
    }
    return s.ToString();
};
var grids = new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_Grids).WhereElementIsNotElementType().ToElements();
int diffs = 0;
foreach (var e in grids)
{
    var g = e as Grid; if (g == null) continue;
    if (!g.CanBeVisibleInView(L1)) continue;
    string s1 = Shape(g, L1);
    bool any = false;
    var lines = new System.Text.StringBuilder();
    foreach (long id in ids)
    {
        var v = document.GetElement(new ElementId(id)) as View;
        if (!g.CanBeVisibleInView(v)) { lines.AppendLine("   " + v.Name + ": cannot be visible"); any = true; continue; }
        string s2 = Shape(g, v);
        if (s2 != s1) { any = true; diffs++; lines.AppendLine("   " + v.Name + ": " + s2); }
    }
    sb.AppendLine("Grid " + g.Name + (g.IsHidden(L1) ? " (hidden in L1)" : "") + " | L1: " + s1);
    if (any) sb.Append(lines.ToString());
}
sb.AppendLine("DIFF views*grids = " + diffs);
return sb.ToString();
