// Copy the rectangular crop region (X/Y extents) of view L1 to L2..L5.
// Each target keeps its own Transform (level elevation) and Z extents.
var src = document.GetElement(new ElementId(1350581L)) as View;
var s = src.CropBox;
long[] ids = { 1350631, 1350675, 1350701, 1350727 };
var outp = new System.Text.StringBuilder();
foreach (long id in ids)
{
    var v = document.GetElement(new ElementId(id)) as View;
    if (v == null) { outp.AppendLine(id + ": not a view"); continue; }
    var cb = v.CropBox;
    var nb = new BoundingBoxXYZ();
    nb.Transform = cb.Transform;
    nb.Min = new XYZ(s.Min.X, s.Min.Y, cb.Min.Z);
    nb.Max = new XYZ(s.Max.X, s.Max.Y, cb.Max.Z);
    v.CropBoxActive = true;
    v.CropBox = nb;
    var r = v.CropBox;
    outp.AppendLine(v.Name + ": min=(" + r.Min.X.ToString("F3") + ", " + r.Min.Y.ToString("F3") + ") max=(" + r.Max.X.ToString("F3") + ", " + r.Max.Y.ToString("F3") + ") active=" + v.CropBoxActive);
}
return outp.ToString();
