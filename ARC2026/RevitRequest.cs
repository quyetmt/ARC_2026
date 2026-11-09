using System;

namespace ARC2026
{
    // TODO: REQUEST TYPE
    public enum RevitRequestType
    {
        None = 0,
        Execute = 1
    }

    public sealed class RevitRequest
    {
        private readonly Action<RevitRequestResult> _completed;

        public RevitRequest(
            RevitRequestType type,
            object payload,
            Action<RevitRequestResult> completed)
        {
            Type = type;
            Payload = payload;
            _completed = completed;
        }

        public RevitRequestType Type { get; private set; }

        public object Payload { get; private set; }

        internal void Complete(RevitRequestResult result)
        {
            if (_completed != null)
            {
                _completed(result);
            }
        }
    }

    public sealed class RevitRequestResult
    {
        private RevitRequestResult(bool isSuccessful, string message)
        {
            IsSuccessful = isSuccessful;
            Message = message;
        }

        public bool IsSuccessful { get; private set; }

        public string Message { get; private set; }

        public static RevitRequestResult Success(string message)
        {
            return new RevitRequestResult(true, message);
        }

        public static RevitRequestResult Failure(string message)
        {
            return new RevitRequestResult(false, message);
        }
    }
}
