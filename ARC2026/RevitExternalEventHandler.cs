using System;
using System.Collections.Concurrent;
using Autodesk.Revit.UI;

namespace ARC2026
{
    public sealed class RevitExternalEventHandler : IExternalEventHandler
    {
        private readonly ConcurrentQueue<RevitRequest> _requests;

        public RevitExternalEventHandler(ConcurrentQueue<RevitRequest> requests)
        {
            _requests = requests;
        }

        public void Execute(UIApplication application)
        {
            RevitRequest request;
            while (_requests.TryDequeue(out request))
            {
                try
                {
                    string message = ExecuteRequest(application, request);
                    request.Complete(RevitRequestResult.Success(message));
                }
                catch (Exception exception)
                {
                    request.Complete(RevitRequestResult.Failure(exception.Message));
                }
            }
        }

        public string GetName()
        {
            return "ARC2026 External Event Handler";
        }

        private static string ExecuteRequest(UIApplication application, RevitRequest request)
        {
            switch (request.Type)
            {
                case RevitRequestType.Execute:
                    if (application.ActiveUIDocument == null)
                    {
                        throw new InvalidOperationException("No active Revit document.");
                    }

                    // TODO: REVIT BUSINESS LOGIC
                    // For model changes, create and commit an Autodesk.Revit.DB.Transaction here.
                    return "Request completed in: "
                        + application.ActiveUIDocument.Document.Title;

                default:
                    throw new InvalidOperationException(
                        "Unsupported request type: " + request.Type);
            }
        }
    }
}
