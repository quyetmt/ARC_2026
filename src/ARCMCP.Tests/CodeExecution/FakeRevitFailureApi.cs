namespace ARCMCP.Tests.CodeExecution;

/// <summary>
/// Source of a tiny stand-in for the part of the Revit API the generated
/// failure policy (ScriptSource.FailureHelperSource) uses, plus an engine that
/// follows the documented failure-processing pipeline at Transaction.Commit():
///   1. the transaction's IFailuresPreprocessor,
///   2. the Application.FailuresProcessing event (most prohibitive result wins),
///   3. Revit's own modal dialog when an error is still there and nobody decided.
/// ProceedWithCommit restarts the pipeline; a resolved failure only disappears on
/// that restart, and only when the resolution really fixed it; resolution types
/// already attempted are reported by GetAttemptedResolutionTypes.
/// The real FailuresAccessor cannot be created outside Revit, so the policy is
/// compiled against this stand-in to exercise its decisions.
/// </summary>
internal static class FakeRevitFailureApi
{
    public const string Source = @"
using System;
using System.Collections.Generic;
using System.Linq;

namespace Autodesk.Revit.DB
{
    public enum FailureSeverity { None, Warning, Error, DocumentCorruption }
    public enum FailureResolutionType { Invalid, Default, CreateElements, DeleteElements, SkipElements, MoveElements, FixElements, DetachElements, QuitEditMode, UnlockConstraints, SetValue, SaveDocument, ShowElements, Others }
    public enum FailureProcessingResult { Continue, ProceedWithCommit, ProceedWithRollBack, WaitForUserInput }
    public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed }

    public class ElementId
    {
        private readonly int _value;
        public ElementId(int value) { _value = value; }
        public override string ToString() { return _value.ToString(); }
    }

    public class FailureDefinitionId { public Guid Guid { get; set; } }

    /// <summary>Test model of one failure posted on the document.</summary>
    public class FakeFailure
    {
        public string Text = """";
        public FailureSeverity Severity = FailureSeverity.Error;
        public Guid Definition = Guid.NewGuid();
        public List<int> Elements = new List<int>();
        public List<FailureResolutionType> Offered = new List<FailureResolutionType>();
        public List<FailureResolutionType> Effective = new List<FailureResolutionType>();
        public List<FailureResolutionType> Attempted = new List<FailureResolutionType>();
        public FailureResolutionType? Requested;
        public bool Deleted;
        public FakeFailure FollowUp;
    }

    public class FailureMessageAccessor
    {
        internal readonly FakeFailure Failure;
        private FailureResolutionType _current = FailureResolutionType.Invalid;
        internal FailureMessageAccessor(FakeFailure failure) { Failure = failure; }

        public FailureSeverity GetSeverity() { return Failure.Severity; }
        public string GetDescriptionText() { return Failure.Text; }
        public bool HasResolutions() { return Failure.Offered.Count > 0; }
        public int GetNumberOfResolutions() { return Failure.Offered.Count; }
        public bool HasResolutionOfType(FailureResolutionType type) { return Failure.Offered.Contains(type); }
        public FailureResolutionType GetCurrentResolutionType() { return _current != FailureResolutionType.Invalid ? _current : (Failure.Offered.Count > 0 ? Failure.Offered[0] : FailureResolutionType.Invalid); }
        public void SetCurrentResolutionType(FailureResolutionType type)
        {
            if (!Failure.Offered.Contains(type)) throw new ArgumentException(""This FailureMessageAccessor has no resolution of resolutionType."");
            _current = type;
        }
        public ICollection<ElementId> GetFailingElementIds() { return Failure.Elements.Select(e => new ElementId(e)).ToList(); }
        public FailureDefinitionId GetFailureDefinitionId() { return new FailureDefinitionId { Guid = Failure.Definition }; }
        public string GetDefaultResolutionCaption() { return Failure.Offered.Count > 0 ? Failure.Offered[0].ToString() : """"; }
    }

    public class FailuresAccessor
    {
        private readonly List<FailureMessageAccessor> _messages;
        internal FailuresAccessor(IEnumerable<FakeFailure> failures) { _messages = failures.Select(f => new FailureMessageAccessor(f)).ToList(); }

        public IList<FailureMessageAccessor> GetFailureMessages() { return _messages.Where(m => !m.Failure.Deleted).ToList(); }
        public IList<FailureMessageAccessor> GetFailureMessages(FailureSeverity severity) { return GetFailureMessages().Where(m => m.Failure.Severity == severity).ToList(); }
        public void DeleteWarning(FailureMessageAccessor failure)
        {
            if (failure.Failure.Severity != FailureSeverity.Warning) throw new ArgumentException(""Only warnings can be deleted."");
            failure.Failure.Deleted = true;
        }
        public void ResolveFailure(FailureMessageAccessor failure)
        {
            if (failure.Failure.Offered.Count == 0) throw new InvalidOperationException(""The failure has no resolution."");
            failure.Failure.Requested = failure.GetCurrentResolutionType();
        }
        public IList<FailureResolutionType> GetAttemptedResolutionTypes(FailureMessageAccessor failure) { return failure.Failure.Attempted.ToList(); }
        public bool IsFailureResolutionPermitted(FailureMessageAccessor failure, FailureResolutionType type) { return true; }
        public bool IsFailureResolutionPermitted(FailureMessageAccessor failure) { return true; }
    }

    public interface IFailuresPreprocessor { FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor); }

    public class FailureHandlingOptions
    {
        internal IFailuresPreprocessor Preprocessor;
        internal bool ClearAfterRollback;
        public FailureHandlingOptions SetFailuresPreprocessor(IFailuresPreprocessor preprocessor) { Preprocessor = preprocessor; return this; }
        public FailureHandlingOptions SetClearAfterRollback(bool clear) { ClearAfterRollback = clear; return this; }
    }

    public class Document
    {
        public Autodesk.Revit.ApplicationServices.Application App;
        public List<FakeFailure> Failures = new List<FakeFailure>();
        public List<string> AppliedResolutions = new List<string>();
        public bool ModalDialogShown;
        public int WarningsShown;
        public int CommitAttempts;

        private static List<FailureResolutionType> Parse(string csv)
        {
            return (csv ?? """").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => (FailureResolutionType)Enum.Parse(typeof(FailureResolutionType), s.Trim())).ToList();
        }

        public FakeFailure PostError(string text, string offered, string effective, params int[] elements)
        {
            var failure = new FakeFailure { Text = text, Severity = FailureSeverity.Error, Offered = Parse(offered), Effective = Parse(effective), Elements = elements.ToList() };
            Failures.Add(failure);
            return failure;
        }

        public FakeFailure PostWarning(string text)
        {
            var failure = new FakeFailure { Text = text, Severity = FailureSeverity.Warning };
            Failures.Add(failure);
            return failure;
        }

        public FakeFailure MakeError(string text, string offered, string effective, params int[] elements)
        {
            return new FakeFailure { Text = text, Severity = FailureSeverity.Error, Offered = Parse(offered), Effective = Parse(effective), Elements = elements.ToList() };
        }
    }

    public class Transaction : IDisposable
    {
        private readonly Document _document;
        private FailureHandlingOptions _options = new FailureHandlingOptions();
        private TransactionStatus _status = TransactionStatus.Uninitialized;

        public Transaction(Document document, string name) { _document = document; }
        public FailureHandlingOptions GetFailureHandlingOptions() { return _options; }
        public void SetFailureHandlingOptions(FailureHandlingOptions options) { _options = options; }
        public TransactionStatus GetStatus() { return _status; }
        public TransactionStatus Start() { return _status = TransactionStatus.Started; }
        public TransactionStatus RollBack() { return _status = TransactionStatus.RolledBack; }
        public void Dispose() { }

        public TransactionStatus Commit()
        {
            for (int attempt = 1; ; attempt++)
            {
                if (attempt > 60) throw new InvalidOperationException(""Infinite commit loop: failure handling never settled."");
                _document.CommitAttempts = attempt;
                var active = _document.Failures.Where(f => !f.Deleted).ToList();
                if (active.Count == 0) return _status = TransactionStatus.Committed;

                var accessor = new FailuresAccessor(active);
                var result = _options.Preprocessor != null
                    ? _options.Preprocessor.PreprocessFailures(accessor)
                    : FailureProcessingResult.Continue;

                if (result == FailureProcessingResult.Continue)
                    result = _document.App.RaiseFailuresProcessing(accessor);

                bool errorsLeft = _document.Failures.Any(f => !f.Deleted && f.Severity != FailureSeverity.Warning);

                if (result == FailureProcessingResult.Continue)
                {
                    if (errorsLeft)
                    {
                        // Nobody decided: Revit opens its modal error dialog (this is the freeze).
                        _document.ModalDialogShown = true;
                        return _status = TransactionStatus.RolledBack;
                    }
                    _document.WarningsShown = _document.Failures.Count(f => !f.Deleted);
                    _document.Failures.Clear();
                    return _status = TransactionStatus.Committed;
                }

                if (result != FailureProcessingResult.ProceedWithCommit)
                {
                    if (errorsLeft && !_options.ClearAfterRollback) _document.ModalDialogShown = true;
                    return _status = TransactionStatus.RolledBack;
                }

                // ProceedWithCommit: apply what was asked for, then run the checks again.
                foreach (var failure in _document.Failures.ToList())
                {
                    if (failure.Deleted) { _document.Failures.Remove(failure); continue; }
                    if (failure.Requested == null) continue;
                    var type = failure.Requested.Value;
                    failure.Requested = null;
                    failure.Attempted.Add(type);
                    if (!failure.Effective.Contains(type)) continue; // comes back in the next pass
                    _document.AppliedResolutions.Add(type.ToString());
                    _document.Failures.Remove(failure);
                    if (failure.FollowUp != null) _document.Failures.Add(failure.FollowUp);
                }
            }
        }
    }
}

namespace Autodesk.Revit.DB.Events
{
    public class FailuresProcessingEventArgs : EventArgs
    {
        private readonly Autodesk.Revit.DB.FailuresAccessor _accessor;
        private Autodesk.Revit.DB.FailureProcessingResult _result = Autodesk.Revit.DB.FailureProcessingResult.Continue;
        internal FailuresProcessingEventArgs(Autodesk.Revit.DB.FailuresAccessor accessor) { _accessor = accessor; }
        public Autodesk.Revit.DB.FailuresAccessor GetFailuresAccessor() { return _accessor; }
        public Autodesk.Revit.DB.FailureProcessingResult GetProcessingResult() { return _result; }
        // The most prohibitive result set by all handlers is used.
        public void SetProcessingResult(Autodesk.Revit.DB.FailureProcessingResult result) { if ((int)result > (int)_result) _result = result; }
    }
}

namespace Autodesk.Revit.UI
{
    public class UIDocument { }
}

namespace Autodesk.Revit.ApplicationServices
{
    public class Application
    {
        public event EventHandler<Autodesk.Revit.DB.Events.FailuresProcessingEventArgs> FailuresProcessing;
        public int EventsRaised;

        internal Autodesk.Revit.DB.FailureProcessingResult RaiseFailuresProcessing(Autodesk.Revit.DB.FailuresAccessor accessor)
        {
            EventsRaised++;
            var args = new Autodesk.Revit.DB.Events.FailuresProcessingEventArgs(accessor);
            var handlers = FailuresProcessing;
            if (handlers != null) handlers(this, args);
            return args.GetProcessingResult();
        }
    }
}
";
}
