var sb = new System.Text.StringBuilder();
sb.AppendLine("Revit " + app.VersionNumber + " build " + app.VersionBuild + " | doc: " + document.Title);
long[] ids = { 1350581, 1350631, 1350675, 1350701, 1350727 };
foreach (long id in ids)
{
    var v = document.GetElement(new ElementId(id)) as View;
    if (v == null) { sb.AppendLine(id + ": not a view"); continue; }
    var cb = v.CropBox;
    var t = cb.Transform;
    var sm = v.GetCropRegionShapeManager();
    sb.AppendLine(v.Name + " [" + v.ViewType + "] active=" + v.CropBoxActive + " visible=" + v.CropBoxVisible
        + " | min=(" + cb.Min.X.ToString("F3") + ", " + cb.Min.Y.ToString("F3") + ", " + cb.Min.Z.ToString("F3") + ")"
        + " max=(" + cb.Max.X.ToString("F3") + ", " + cb.Max.Y.ToString("F3") + ", " + cb.Max.Z.ToString("F3") + ")"
        + " | origin=(" + t.Origin.X.ToString("F3") + ", " + t.Origin.Y.ToString("F3") + ", " + t.Origin.Z.ToString("F3") + ")"
        + " basisX=(" + t.BasisX.X.ToString("F3") + ", " + t.BasisX.Y.ToString("F3") + ")"
        + " | shapeSet=" + sm.ShapeSet + " canHaveShape=" + sm.CanHaveShape + " split=" + sm.Split);
}
return sb.ToString();
