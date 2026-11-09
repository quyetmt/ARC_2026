// Copy L1's template-controlled settings (V/G, filters, view range, display...) to L2..L5
// like Revit's "Apply Template Properties": temp template from L1 -> apply -> delete temp.
// Views stay WITHOUT an assigned template, same as L1.
var L1 = document.GetElement(new ElementId(1350581L)) as View;
var tpl = L1.CreateViewTemplate();
tpl.Name = "ARC_TMP_from_L1_" + System.DateTime.Now.ToString("HHmmss");
long[] ids = { 1350631, 1350675, 1350701, 1350727 };
var sb = new System.Text.StringBuilder();
foreach (long id in ids)
{
    var v = document.GetElement(new ElementId(id)) as View;
    v.ApplyViewTemplateParameters(tpl);
    sb.AppendLine(v.Name + ": applied, template now=" + (v.ViewTemplateId == ElementId.InvalidElementId ? "-" : v.ViewTemplateId.ToString()));
}
var tplId = tpl.Id;
document.Delete(tplId);
sb.AppendLine("temp template deleted: " + (document.GetElement(tplId) == null));
return sb.ToString();
