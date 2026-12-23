using System.Windows.Media;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;

namespace KuglerLog.Views;

/// <summary>One line of the function list that Ctrl+Space opens in the decoder editor.</summary>
public sealed class DecoderCompletion(string signature) : ICompletionData
{
    /// <summary>The functions that the Delphi version listed. C# scripts have the "Get…" ones too.</summary>
    public static readonly string[] Signatures =
    [
        "IntToStr(i: Integer)",
        "FloatToStr(F: Extended)",
        "BytesToLongInt(AValue: TIdBytes; AIndex: Integer)",
        "BytesToShort(AValue: TIdBytes; AIndex: Integer)",
        "BytesToInt64(AValue: TIdBytes; AIndex: Integer)",
        "BytesToWord(AValue: TIdBytes; AIndex: Integer)",
        "BytesToLongWord(AValue: TIdBytes; AIndex: Integer)",
        "GetBool(AValue: TIdBytes; AIndex: Integer)",
        "GetWord(AValue: TIdBytes; AIndex: Integer)",
        "GetDWord(AValue: TIdBytes; AIndex: Integer)",
        "GetSint(AValue: TIdBytes; AIndex: Integer)",
        "GetUSint(AValue: TIdBytes; AIndex: Integer)",
        "GetInt(AValue: TIdBytes; AIndex: Integer)",
        "GetUInt(AValue: TIdBytes; AIndex: Integer)",
        "GetDInt(AValue: TIdBytes; AIndex: Integer)",
        "GetUDInt(AValue: TIdBytes; AIndex: Integer)",
        "GetReal(AValue: TIdBytes; AIndex: Integer)",
        "GetLReal(AValue: TIdBytes; AIndex: Integer)",
        "GetDateTime(AValue: TIdBytes; AIndex: Integer)",
        "GetDate(AValue: TIdBytes; AIndex: Integer)",
        "GetTimeOfDay(AValue: TIdBytes; AIndex: Integer)",
        "GetString(AValue: TIdBytes; AIndex: Integer; ALength: Integer)",
        "GetTime(AValue: TIdBytes; AIndex: Integer)",
        "DateTimeToStr(DateTime: TDateTime)",
        "TimeToStr(DateTime: TDateTime)",
        "SimotionTimeToString(ATime: Cardinal)",
    ];

    /// <summary>Name of the function; the list is filtered by it.</summary>
    public string Text { get; } = signature[..signature.IndexOf('(')];

    public object Content => signature;
    public object? Description => null;
    public ImageSource? Image => null;
    public double Priority => 0;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
        textArea.Document.Replace(completionSegment, Text + "(");
}
