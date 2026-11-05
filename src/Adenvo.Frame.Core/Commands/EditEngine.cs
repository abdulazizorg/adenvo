using Adenvo.Frame.Core.Model;
using static Adenvo.Frame.Core.Commands.ErrorCodes;

namespace Adenvo.Frame.Core.Commands;

/// <summary>A group of commands applied atomically: all succeed or nothing changes.</summary>
public sealed record EditRequest
{
    public required string Label { get; init; }
    public required IReadOnlyList<EditCommand> Commands { get; init; }
    /// <summary>When set, the request is rejected unless the project is still at this revision.</summary>
    public long? ExpectedRevision { get; init; }
    /// <summary>Validate and report the outcome without changing the project.</summary>
    public bool DryRun { get; init; }
    /// <summary>Who issued the edit ("ui", "mcp", "ai"); recorded in the audit log.</summary>
    public string Source { get; init; } = "ui";
    /// <summary>
    /// Continuous gestures (dragging a value, scrubbing a slider) send many requests with the same key;
    /// consecutive requests with an equal key collapse into one undo step that restores the state before the first.
    /// </summary>
    public string? MergeKey { get; init; }

    public static EditRequest Of(string label, params EditCommand[] commands) => new() { Label = label, Commands = commands };
}

public sealed record EditResult
{
    public bool Success { get; init; }
    public long Revision { get; init; }
    public bool DryRun { get; init; }
    public IReadOnlyList<EditError> Errors { get; init; } = [];
    public IReadOnlyList<string> CreatedIds { get; init; } = [];
    public IReadOnlyList<string> ChangedIds { get; init; } = [];
    /// <summary>Side effects worth telling the user, e.g. transitions removed because their clips moved apart.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>The project as it is (or would be, for a dry run) after the request.</summary>
    public Project? Project { get; init; }

    public string ErrorSummary => string.Join("; ", Errors.Select(e => $"{e.Code}: {e.Message}"));
}

public sealed record AuditEntry(DateTimeOffset Time, string Source, string Action, string Label, long Revision, IReadOnlyList<string> Commands);

/// <summary>
/// The single command engine. Thread-safe. Holds the current immutable project plus bounded undo/redo
/// stacks of whole-project snapshots (cheap thanks to structural sharing of immutable collections).
/// </summary>
public sealed class EditEngine
{
    public const int MaxHistory = 500;
    public const int MaxAudit = 2000;

    private readonly object _gate = new();
    private readonly LinkedList<(Project Before, string Label, string? MergeKey)> _undo = new();
    private readonly Stack<(Project After, string Label)> _redo = new();
    private readonly List<AuditEntry> _audit = [];
    private Project _project;

    public EditEngine(Project project)
    {
        var errors = ProjectValidator.Validate(project);
        if (errors.Count > 0) throw new EditException(InvalidProject, "Project is invalid: " + string.Join("; ", errors.Select(e => e.Message)));
        _project = project;
    }

    /// <summary>Raised after every successful change (edit, undo, redo), outside the lock.</summary>
    public event Action<Project>? Changed;

    public Project Project { get { lock (_gate) return _project; } }
    public long Revision => Project.Revision;
    public bool CanUndo { get { lock (_gate) return _undo.Count > 0; } }
    public bool CanRedo { get { lock (_gate) return _redo.Count > 0; } }
    public string? UndoLabel { get { lock (_gate) return _undo.Last?.Value.Label; } }
    public string? RedoLabel { get { lock (_gate) return _redo.TryPeek(out var r) ? r.Label : null; } }
    public IReadOnlyList<AuditEntry> AuditLog { get { lock (_gate) return _audit.ToList(); } }

    public EditResult Execute(EditRequest request)
    {
        EditResult result;
        Project? changed = null;
        lock (_gate)
        {
            result = ExecuteLocked(request);
            if (result.Success && !request.DryRun) changed = _project;
        }
        if (changed is not null) Changed?.Invoke(changed);
        return result;
    }

    public EditResult Execute(string label, params EditCommand[] commands) => Execute(EditRequest.Of(label, commands));

    private EditResult ExecuteLocked(EditRequest request)
    {
        var current = _project;
        EditResult Fail(params EditError[] errors) => new() { Success = false, Revision = current.Revision, DryRun = request.DryRun, Errors = errors };

        if (request.ExpectedRevision is { } expected && expected != current.Revision)
            return Fail(new EditError(StaleRevision, $"Project is at revision {current.Revision}, request expected {expected}. Re-read the project and retry."));
        if (request.Commands is null || request.Commands.Count == 0)
            return Fail(new EditError(EmptyTransaction, "A request needs at least one command."));

        var ctx = new ApplyContext();
        var next = current;
        for (var i = 0; i < request.Commands.Count; i++)
        {
            var command = request.Commands[i];
            if (command is null) return Fail(new EditError(InvalidArgument, "Command is null.", null, i));
            try
            {
                next = CommandApplier.Apply(next, command, ctx);
            }
            catch (EditException e)
            {
                return Fail(e.ToError(i));
            }
        }

        var notes = new List<string>();
        next = TransitionEdits.Prune(next, notes);
        var errors = ProjectValidator.Validate(next);
        if (errors.Count > 0) return Fail([.. errors]);

        var noChange = ReferenceEquals(next, current);
        if (!request.DryRun && !noChange)
        {
            next = next with { Revision = current.Revision + 1 };
            var merge = request.MergeKey is not null && _redo.Count == 0 && _undo.Last?.Value.MergeKey == request.MergeKey;
            if (!merge) _undo.AddLast((current, request.Label, request.MergeKey));
            if (_undo.Count > MaxHistory) _undo.RemoveFirst();
            _redo.Clear();
            _project = next;
            Audit(request.Source, "edit", request.Label, request.Commands.Select(c => c.Name).ToList());
        }

        return new EditResult
        {
            Success = true,
            DryRun = request.DryRun,
            Revision = request.DryRun || noChange ? current.Revision : next.Revision,
            CreatedIds = ctx.Created,
            ChangedIds = ctx.Changed.ToList(),
            Notes = notes,
            Project = next,
        };
    }

    public EditResult Undo(string source = "ui") => Step(undo: true, source);
    public EditResult Redo(string source = "ui") => Step(undo: false, source);

    private EditResult Step(bool undo, string source)
    {
        Project changed;
        EditResult result;
        lock (_gate)
        {
            var current = _project;
            Project target;
            string label;
            if (undo)
            {
                if (_undo.Last is null) return new EditResult { Revision = current.Revision, Errors = [new EditError(NothingToUndo, "Nothing to undo.")] };
                (target, label, _) = _undo.Last.Value;
                _undo.RemoveLast();
                _redo.Push((current, label));
            }
            else
            {
                if (!_redo.TryPop(out var r)) return new EditResult { Revision = current.Revision, Errors = [new EditError(NothingToRedo, "Nothing to redo.")] };
                (target, label) = r;
                _undo.AddLast((current, label, null));
            }
            _project = changed = target with { Revision = current.Revision + 1 };
            Audit(source, undo ? "undo" : "redo", label, []);
            result = new EditResult { Success = true, Revision = _project.Revision, Project = _project };
        }
        Changed?.Invoke(changed);
        return result;
    }

    private void Audit(string source, string action, string label, IReadOnlyList<string> commands)
    {
        _audit.Add(new AuditEntry(DateTimeOffset.UtcNow, source, action, label, _project.Revision, commands));
        if (_audit.Count > MaxAudit) _audit.RemoveRange(0, _audit.Count - MaxAudit);
    }
}
