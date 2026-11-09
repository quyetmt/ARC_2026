// Read-only: compare L1 with L2..L5 (template, view range, V/G hidden categories, filters, grid 2D extents/bubbles).
// Also compile-checks the API members we plan to use (lambdas are never invoked).
System.Func<View, View> chk1 = x => x.CreateViewTemplate();
System.Action<View, View> chk2 = (x, t) => x.ApplyViewTemplateParameters(t);
System.Action<Grid, View, System.Collections.Generic.ISet<ElementId>> chk3 = (g, x, set) => g.PropagateToViews(x, set);

var sb = new System.Text.StringBuilder();
long[] ids = { 1350581, 1350631, 1350675, 1350701, 1350727 };
var views = new System.Collections.Generic.List<View>();
foreach (long id in ids) views.Add(document.GetElement(new ElementId(id)) as View);
var L1 = views[0];

System.Func<ElementId, string> nm = eid => {
    if (eid == null || eid == ElementId.InvalidElementId) return "-";
    var e = document.GetElement(eid); return e == null ? eid.ToString() : e.Name;
};

foreach (var v in views)
{
    sb.Append(v.Name + " | template=" + nm(v.ViewTemplateId));
    var vp = v as ViewPlan;
    if (vp != null)
    {
        var r = vp.GetViewRange();
        sb.Append(" | range top=" + nm(r.GetLevelId(PlanViewPlane.TopClipPlane)) + "+" + r.GetOffset(PlanViewPlane.TopClipPlane).ToString("F2")
            + " cut=" + nm(r.GetLevelId(PlanViewPlane.CutPlane)) + "+" + r.GetOffset(PlanViewPlane.CutPlane).ToString("F2")
            + " bottom=" + nm(r.GetLevelId(PlanViewPlane.BottomClipPlane)) + "+" + r.GetOffset(PlanViewPlane.BottomClipPlane).ToString("F2")
            + " depth=" + nm(r.GetLevelId(PlanViewPlane.ViewDepthPlane)) + "+" + r.GetOffset(PlanViewPlane.ViewDepthPlane).ToString("F2"));
    }
    int hiddenDiff = 0; int hiddenCount = 0;
    var diffNames = new System.Collections.Generic.List<string>();
    foreach (Category c in document.Settings.Categories)
    {
        if (!v.CanCategoryBeHidden(c.Id)) continue;
        bool h = v.GetCategoryHidden(c.Id);
        if (h) hiddenCount++;
        if (h != L1.GetCategoryHidden(c.Id)) { hiddenDiff++; if (diffNames.Count < 12) diffNames.Add(c.Name + (L1.GetCategoryHidden(c.Id) ? "(L1 ẩn)" : "(L1 hiện)")); }
    }
    sb.Append(" | hiddenCats=" + hiddenCount + " diffVsL1=" + hiddenDiff);
    if (diffNames.Count > 0) sb.Append(" [" + string.Join(", ", diffNames) + "]");
    sb.Append(" | filters=" + v.GetFilters().Count);
    sb.AppendLine();
}

// Grids: compare per-view extent type and bubble visibility with L1.
var grids = new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_Grids).WhereElementIsNotElementType().ToElements();
sb.AppendLine("Grids in model: " + grids.Count);
int shownL1 = 0, viewSpecL1 = 0;
foreach (var e in grids)
{
    var g = e as Grid; if (g == null) continue;
    if (!g.CanBeVisibleInView(L1) || g.IsHidden(L1)) continue;
    shownL1++;
    if (g.GetDatumExtentTypeInView(DatumEnds.End0, L1) == DatumExtentType.ViewSpecific || g.GetDatumExtentTypeInView(DatumEnds.End1, L1) == DatumExtentType.ViewSpecific) viewSpecL1++;
}
sb.AppendLine("L1: grids not hidden=" + shownL1 + ", 2D (ViewSpecific) grids=" + viewSpecL1);
for (int i = 1; i < views.Count; i++)
{
    var v = views[i];
    int extDiff = 0, bubDiff = 0, hidDiff = 0, curveDiff = 0, n = 0;
    foreach (var e in grids)
    {
        var g = e as Grid; if (g == null) continue;
        if (!g.CanBeVisibleInView(L1) || !g.CanBeVisibleInView(v)) continue;
        n++;
        if (g.IsHidden(v) != g.IsHidden(L1)) hidDiff++;
        foreach (DatumEnds end in new[] { DatumEnds.End0, DatumEnds.End1 })
        {
            if (g.GetDatumExtentTypeInView(end, v) != g.GetDatumExtentTypeInView(end, L1)) extDiff++;
            if (g.IsBubbleVisibleInView(end, v) != g.IsBubbleVisibleInView(end, L1)) bubDiff++;
        }
        var c1 = g.GetCurvesInView(DatumExtentType.ViewSpecific, L1);
        var c2 = g.GetCurvesInView(DatumExtentType.ViewSpecific, v);
        if (c1.Count > 0 && c2.Count > 0)
        {
            var a = c1[0]; var b = c2[0];
            double d = System.Math.Abs(a.GetEndPoint(0).X - b.GetEndPoint(0).X) + System.Math.Abs(a.GetEndPoint(0).Y - b.GetEndPoint(0).Y)
                     + System.Math.Abs(a.GetEndPoint(1).X - b.GetEndPoint(1).X) + System.Math.Abs(a.GetEndPoint(1).Y - b.GetEndPoint(1).Y);
            if (d > 0.01) curveDiff++;
        }
    }
    sb.AppendLine(v.Name + " vs L1: grids=" + n + " hiddenDiff=" + hidDiff + " extentTypeDiff(ends)=" + extDiff + " bubbleDiff(ends)=" + bubDiff + " 2DcurveDiff=" + curveDiff);
}
return sb.ToString();
