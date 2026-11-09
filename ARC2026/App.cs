using System.Linq;
using System.Reflection;
using Autodesk.Revit.UI;

namespace ARC2026
{
    public sealed class App : IExternalApplication
    {
        // TODO: ADDIN NAME
        private const string AddinName = "ARC2026";

        // TODO: RIBBON NAME
        private const string RibbonTabName = "ARC Tools";
        private const string RibbonPanelName = "ARC2026";

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                application.CreateRibbonTab(RibbonTabName);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                // The tab already exists. Reuse it so multiple add-ins can share a tab.
            }

            RibbonPanel panel = application
                .GetRibbonPanels(RibbonTabName)
                .FirstOrDefault(item => item.Name == RibbonPanelName);

            if (panel == null)
            {
                panel = application.CreateRibbonPanel(RibbonTabName, RibbonPanelName);
            }

            PushButtonData buttonData = new PushButtonData(
                "ShowModelessWindow",
                "Open" + System.Environment.NewLine + AddinName,
                Assembly.GetExecutingAssembly().Location,
                typeof(ShowWindowCommand).FullName);

            buttonData.ToolTip = "Open the ARC2026 window.";
            panel.AddItem(buttonData);

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            WindowManager.Shutdown();
            return Result.Succeeded;
        }
    }
}
