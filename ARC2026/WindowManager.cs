using System;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.UI;

namespace ARC2026
{
    public static class WindowManager
    {
        private static MainWindow _window;
        private static RevitEventService _eventService;

        public static void Show(ExternalCommandData commandData)
        {
            if (_window != null)
            {
                if (_window.WindowState == WindowState.Minimized)
                {
                    _window.WindowState = WindowState.Normal;
                }

                _window.Activate();
                return;
            }

            _eventService = new RevitEventService();
            MainViewModel viewModel = new MainViewModel(_eventService, Close);
            _window = new MainWindow(viewModel);
            _window.Closed += OnWindowClosed;

            IntPtr mainWindowHandle = commandData.Application.MainWindowHandle;
            new WindowInteropHelper(_window).Owner = mainWindowHandle;

            _window.Show();
        }

        public static void Close()
        {
            if (_window != null)
            {
                _window.Close();
            }
        }

        public static void Shutdown()
        {
            Close();
            DisposeEventService();
        }

        private static void OnWindowClosed(object sender, EventArgs eventArgs)
        {
            if (_window != null)
            {
                _window.Closed -= OnWindowClosed;
                _window = null;
            }

            DisposeEventService();
        }

        private static void DisposeEventService()
        {
            if (_eventService == null)
            {
                return;
            }

            _eventService.Dispose();
            _eventService = null;
        }
    }
}
