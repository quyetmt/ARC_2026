using System;
using System.Collections.Concurrent;
using Autodesk.Revit.UI;

namespace ARC2026
{
    public sealed class RevitEventService : IDisposable
    {
        private readonly ConcurrentQueue<RevitRequest> _requests;
        private readonly RevitExternalEventHandler _handler;
        private readonly ExternalEvent _externalEvent;
        private bool _disposed;

        public RevitEventService()
        {
            _requests = new ConcurrentQueue<RevitRequest>();
            _handler = new RevitExternalEventHandler(_requests);
            _externalEvent = ExternalEvent.Create(_handler);
        }

        public ExternalEventRequest Raise(RevitRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException("request");
            }

            if (_disposed)
            {
                throw new ObjectDisposedException(typeof(RevitEventService).FullName);
            }

            _requests.Enqueue(request);
            return _externalEvent.Raise();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _externalEvent.Dispose();
            _disposed = true;
        }
    }
}
