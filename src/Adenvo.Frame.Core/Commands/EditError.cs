namespace Adenvo.Frame.Core.Commands;

/// <summary>A machine-readable failure. Codes are stable and documented for MCP clients.</summary>
public sealed record EditError(string Code, string Message, string? ObjectId = null, int? CommandIndex = null);

public sealed class EditException(string code, string message, string? objectId = null) : Exception(message)
{
    public string Code { get; } = code;
    public string? ObjectId { get; } = objectId;
    public EditError ToError(int? commandIndex = null) => new(Code, Message, ObjectId, commandIndex);
}

public static class ErrorCodes
{
    public const string StaleRevision = "stale_revision";
    public const string NotFound = "not_found";
    public const string InvalidArgument = "invalid_argument";
    public const string TrackLocked = "track_locked";
    public const string Overlap = "overlap";
    public const string OutOfSourceRange = "out_of_source_range";
    public const string KindMismatch = "kind_mismatch";
    public const string MediaInUse = "media_in_use";
    public const string DuplicateId = "duplicate_id";
    public const string InvalidProject = "invalid_project";
    public const string NothingToUndo = "nothing_to_undo";
    public const string NothingToRedo = "nothing_to_redo";
    public const string EmptyTransaction = "empty_transaction";
}
