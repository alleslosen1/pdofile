using Pdofile.Ink;
using Pdofile.Pdf;
using Pdofile.View;
using Microsoft.UI.Xaml.Controls;

namespace Pdofile;

/// <summary>One open document: a PDF, or a blackboard (which has no engine). Each has its own view and undo.</summary>
internal sealed class DocumentTab
{
    public required DocumentView View { get; init; }
    public required InkStore Store { get; init; }
    public PdfEngine? Engine { get; init; }
    /// <summary>Null for a blackboard that hasn't been saved yet.</summary>
    public string? Path { get; set; }
    /// <summary>Shown until a blackboard has a file, e.g. "Blackboard 2".</summary>
    public string UntitledName { get; init; } = "";
    public string UntitledKey { get; init; } = "";
    public int SavedVersion { get; set; }
    /// <summary>A save or export is running; the tab can't be saved again or closed meanwhile.</summary>
    public bool Busy { get; set; }
    /// <summary>Edited since the crash-recovery journal was last written.</summary>
    public bool JournalPending { get; set; }

    public Border Header { get; set; } = null!;
    public TextBlock HeaderTitle { get; set; } = null!;

    public bool IsBoard => Engine == null;
    public bool IsDirty => Store.Version != SavedVersion;
    public string Title => Path == null ? UntitledName : System.IO.Path.GetFileName(Path);
    public string JournalKey => Path ?? UntitledKey;
}
