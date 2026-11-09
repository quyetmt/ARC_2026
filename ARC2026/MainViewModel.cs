using System;
using System.Windows.Input;
using Autodesk.Revit.UI;

namespace ARC2026
{
    public sealed class MainViewModel : ViewModelBase
    {
        private readonly RevitEventService _eventService;
        private readonly Action _requestClose;
        private string _statusText;
        private bool _isBusy;

        public MainViewModel(
            RevitEventService eventService,
            Action requestClose)
        {
            _eventService = eventService;
            _requestClose = requestClose;
            _statusText = "Ready.";

            RunCommand = new RelayCommand(
                ExecuteRevitRequest,
                parameter => !IsBusy);
            CloseCommand = new RelayCommand(parameter => _requestClose());
        }

        public string WindowTitle
        {
            get { return "ARC2026"; }
        }

        // TODO: VIEWMODEL PROPERTIES
        public string StatusText
        {
            get { return _statusText; }
            private set { SetProperty(ref _statusText, value); }
        }

        public bool IsBusy
        {
            get { return _isBusy; }
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public ICommand RunCommand { get; private set; }

        public ICommand CloseCommand { get; private set; }

        private void ExecuteRevitRequest(object parameter)
        {
            IsBusy = true;
            StatusText = "Waiting for Revit...";

            RevitRequest request = new RevitRequest(
                RevitRequestType.Execute,
                null,
                OnRequestCompleted);

            ExternalEventRequest raiseResult = _eventService.Raise(request);
            if (raiseResult != ExternalEventRequest.Accepted
                && raiseResult != ExternalEventRequest.Pending)
            {
                IsBusy = false;
                StatusText = "Revit rejected the request: " + raiseResult;
            }
        }

        private void OnRequestCompleted(RevitRequestResult result)
        {
            IsBusy = false;
            StatusText = result.Message;
        }
    }
}
