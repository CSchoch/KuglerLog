namespace PLCScribe.Models;

/// <summary>Script in the decoder editor. It is kept while the editor is closed.</summary>
/// <param name="Path">File of the script, or empty if it has none yet.</param>
/// <param name="SavedText">Text as it is in the file, or the example that the editor starts with.</param>
public sealed record DecoderDraft(string Text, string Path, string SavedText)
{
    public bool IsChanged => Text != SavedText;
}
