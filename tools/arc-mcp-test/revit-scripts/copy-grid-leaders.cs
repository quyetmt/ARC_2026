// Copy grid bubble leaders from L1 to L2..L5, keeping each view's Z.
// Verified on Revit 2027: Leader.Anchor is read-only; setting Elbow ALONE moves the anchor (bubble) with it,
// while setting End in the same SetLeader call snaps the elbow back. So: End first (own call), then Elbow (own call).
var L1 = document.GetElement(new ElementId(1350581L)) as View;
long[] ids = { 1350631, 1350675, 1350701, 1350727 };
var sb = new System.Text.StringBuilder();
int ok = 0, errors = 0;
var grids = new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_Grids).WhereElementIsNotElementType().ToElements();
foreach (var e in grids)
{
    var g = e as Grid; if (g == null) continue;
    if (!g.CanBeVisibleInView(L1)) continue;
    foreach (DatumEnds end in new[] { DatumEnds.End0, DatumEnds.End1 })
    {
        var src = g.GetLeader(end, L1);
        if (src == null) continue;
        foreach (long id in ids)
        {
            var v = document.GetElement(new ElementId(id)) as View;
            if (!g.CanBeVisibleInView(v)) continue;
            try
            {
                if (g.GetLeader(end, v) == null) g.AddLeader(end, v);
                var l = g.GetLeader(end, v);
                double z = l.End.Z;
                if (l.End.DistanceTo(new XYZ(src.End.X, src.End.Y, z)) > 1e-6)
                {
                    l.End = new XYZ(src.End.X, src.End.Y, z);
                    g.SetLeader(end, v, l);
                    l = g.GetLeader(end, v);
                }
                l.Elbow = new XYZ(src.Elbow.X, src.Elbow.Y, z);
                g.SetLeader(end, v, l);
                ok++;
            }
            catch (System.Exception ex) { errors++; sb.AppendLine("ERROR grid " + g.Name + " " + end + " in " + v.Name + ": " + ex.Message); }
        }
    }
}
sb.AppendLine("SUMMARY leadersSet=" + ok + " errors=" + errors);
return sb.ToString();
