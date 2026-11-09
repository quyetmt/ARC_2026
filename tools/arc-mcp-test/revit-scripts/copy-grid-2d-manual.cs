// Set the 2D (ViewSpecific) extents of L1's 2D grids in L2..L5 to the same XY as in L1.
// Each target keeps its own Z (the view's plane). Bubbles were synced in the previous step.
var L1 = document.GetElement(new ElementId(1350581L)) as View;
long[] ids = { 1350631, 1350675, 1350701, 1350727 };
var sb = new System.Text.StringBuilder();
int ok = 0, errors = 0;
var grids = new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_Grids).WhereElementIsNotElementType().ToElements();
foreach (var e in grids)
{
    var g = e as Grid; if (g == null) continue;
    if (!g.CanBeVisibleInView(L1) || g.IsHidden(L1)) continue;
    bool vs = g.GetDatumExtentTypeInView(DatumEnds.End0, L1) == DatumExtentType.ViewSpecific
           || g.GetDatumExtentTypeInView(DatumEnds.End1, L1) == DatumExtentType.ViewSpecific;
    if (!vs) continue;
    var src = g.GetCurvesInView(DatumExtentType.ViewSpecific, L1)[0];
    foreach (long id in ids)
    {
        var v = document.GetElement(new ElementId(id)) as View;
        try
        {
            if (!g.CanBeVisibleInView(v)) { sb.AppendLine("skip " + g.Name + " in " + v.Name + ": cannot be visible"); continue; }
            var cur = g.GetCurvesInView(DatumExtentType.ViewSpecific, v)[0];
            double z = cur.GetEndPoint(0).Z;
            var p0 = new XYZ(src.GetEndPoint(0).X, src.GetEndPoint(0).Y, z);
            var p1 = new XYZ(src.GetEndPoint(1).X, src.GetEndPoint(1).Y, z);
            g.SetDatumExtentType(DatumEnds.End0, v, DatumExtentType.ViewSpecific);
            g.SetDatumExtentType(DatumEnds.End1, v, DatumExtentType.ViewSpecific);
            g.SetCurveInView(DatumExtentType.ViewSpecific, v, Line.CreateBound(p0, p1));
            ok++;
        }
        catch (System.Exception ex) { errors++; sb.AppendLine("ERROR grid " + g.Name + " in " + v.Name + ": " + ex.Message); }
    }
}
sb.AppendLine("SUMMARY set=" + ok + " errors=" + errors);
return sb.ToString();
