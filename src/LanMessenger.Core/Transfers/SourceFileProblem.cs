namespace LanMessenger.Core.Transfers;

/// <summary>Why the sender could not serve a file it had offered: the file is gone, or it changed after the offer.</summary>
public enum SourceFileProblem
{
    Deleted,
    Changed
}

/// <summary>
/// The machine-readable reason the sender returns with a failed download, and the sentence each side
/// shows for it. Only this code travels in the HTTP response; the sender's local path never does.
/// </summary>
public static class SourceFileProblems
{
    /// <summary>Response header that carries <see cref="FromHeaderValue"/> instead of a bare status code.</summary>
    public const string HeaderName = "X-Transfer-Problem";

    public const string DeletedValue = "file-deleted";
    public const string ChangedValue = "file-changed";

    public const string DeletedText = "File was moved or deleted";
    public const string ChangedText = "File was changed after it was sent";

    public static string ToHeaderValue(SourceFileProblem problem) =>
        problem == SourceFileProblem.Changed ? ChangedValue : DeletedValue;

    /// <summary>Maps the header back; an unknown or missing value returns null and the old handling applies.</summary>
    public static SourceFileProblem? FromHeaderValue(string? value) => value switch
    {
        DeletedValue => SourceFileProblem.Deleted,
        ChangedValue => SourceFileProblem.Changed,
        _ => null
    };

    public static string Describe(SourceFileProblem problem) =>
        problem == SourceFileProblem.Changed ? ChangedText : DeletedText;

    /// <summary>
    /// The sentence for a transfer card: one loose file has no relative path worth showing, a folder or
    /// several files are named by the first affected file's relative path.
    /// </summary>
    public static string Describe(SourceFileProblem problem, string? relativePath, bool severalFiles) =>
        severalFiles && !string.IsNullOrWhiteSpace(relativePath)
            ? $"{relativePath}: {Describe(problem)}"
            : Describe(problem);
}

/// <summary>The sender answered that a source file is gone or changed; carries the sentence to report.</summary>
public sealed class SourceFileProblemException(SourceFileProblem problem, string relativePath)
    : IOException(SourceFileProblems.Describe(problem))
{
    public SourceFileProblem Problem { get; } = problem;

    /// <summary>The relative path the offer used, never a path on the sender's disk.</summary>
    public string RelativePath { get; } = relativePath;
}
