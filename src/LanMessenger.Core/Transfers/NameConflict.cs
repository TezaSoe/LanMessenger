namespace LanMessenger.Core.Transfers;

/// <summary>What to do when a received file or folder already exists on disk.</summary>
public enum NameConflictAction
{
    /// <summary>Save next to it as <c>name (1).ext</c>, <c>name (2).ext</c>, ... The safe default.</summary>
    KeepBoth = 0,
    Replace = 1,
    Skip = 2
}

public sealed record NameConflictRequest(string Name, string FullPath, bool IsFolder);

public sealed record NameConflictDecision(NameConflictAction Action, bool ApplyToAll = false);
