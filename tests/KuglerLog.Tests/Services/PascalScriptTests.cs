using System.Globalization;
using KuglerLog.Services;
using Xunit;

namespace KuglerLog.Tests.Services;

public class PascalScriptTests
{
    private const string Head = "function DataToString(i_Datatyp : Integer; Data : TIdBytes) : String;\n";

    private static PascalScript Compile(string body, string locals = "", string globals = "") =>
        PascalScript.Compile($"{globals}{Head}{locals}\nbegin\n{body}\nend;");

    /// <summary>Runs statements and returns the Result of the function.</summary>
    private static string Run(string body, string locals = "", string globals = "", params byte[] data) =>
        Compile(body, locals, globals).DataToString(3, data);

    private static string Eval(string expression, params byte[] data) => Run($"Result := {expression};", data: data);

    private static string EvalInt(string expression) => Eval($"IntToStr({expression})");

    private static string RunError(string body, string locals = "", params byte[] data) =>
        Assert.Throws<PascalScriptException>(() => Run(body, locals, "", data)).Message;

    private static string CompileError(string body, string locals = "", string globals = "") =>
        Assert.Throws<PascalScriptException>(() => Compile(body, locals, globals)).Message;

    private static string ScriptError(string script) =>
        Assert.Throws<PascalScriptException>(() => PascalScript.Compile(script)).Message;

    // ── Script ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("function DataToString", true)]
    [InlineData("// text\n  PROCEDURE x;", true)]
    [InlineData("return \"function\";", false)]
    public void Recognizes_pascal(string source, bool expected) => Assert.Equal(expected, PascalScript.IsPascal(source));

    [Fact]
    public void Script_may_have_a_program_head_and_a_main_program() =>
        Assert.Equal("ok", PascalScript.Compile($"program Test;\n{Head}begin Result := 'ok'; end;\nbegin DataToString(1, nothing); end."
            .Replace("nothing", "x").Insert(14, "var x : TIdBytes;")).DataToString(1, []));

    [Theory]
    [InlineData("")]
    [InlineData("function DataToString(a : Integer) : String; begin end;")]
    [InlineData("function DataToString(a : Integer; b : TIdBytes) : Integer; begin end;")]
    [InlineData("function DataToString(a : String; b : TIdBytes) : String; begin end;")]
    [InlineData("function DataToString(a : Integer; b : String) : String; begin end;")]
    [InlineData("function DataToString(var a : Integer; b : TIdBytes) : String; begin end;")]
    [InlineData("function DataToString(a : Integer; var b : TIdBytes) : String; begin end;")]
    public void Script_needs_the_right_function(string script) =>
        Assert.Contains("DataToString(i_Datatyp : Integer; Data : TIdBytes) : String fehlt", ScriptError(script));

    [Theory]
    [InlineData("xyz", "Zeile 1: Unerwartet: 'xyz'")]
    [InlineData("function a : Integer; forward;", "Zeile 1: Funktion a ist nicht ausprogrammiert")]
    [InlineData("function a : Integer; begin end; function a : Integer; begin end;", "Zeile 1: 'a' ist doppelt deklariert")]
    [InlineData("function a(x : Byte) : Byte; forward; function a(x, y : Byte) : Byte;", "Zeile 1: Parameter von 'a' passen nicht zur Vorwärtsdeklaration")]
    [InlineData("function a;", "Zeile 1: Rückgabetyp fehlt")]
    [InlineData("function if", "Zeile 1: Name erwartet, aber 'if' gefunden")]
    [InlineData("procedure a; type", "Zeile 1: 'begin' erwartet, aber 'type' gefunden")]
    [InlineData("var a, A : Byte;", "Zeile 1: 'A' ist doppelt deklariert")]
    [InlineData("var\n a : Foo;", "Zeile 2: Unbekannter Typ 'Foo'")]
    [InlineData("var a : record", "Zeile 1: Records werden nicht unterstützt")]
    [InlineData("var a : array[5..1] of Byte;", "Zeile 1: Ungültiger Arraybereich")]
    [InlineData("var a : array[0..2000000] of Byte;", "Zeile 1: Ungültiger Arraybereich")]
    [InlineData("var x : Integer; a : array[0..x] of Byte;", "Zeile 1: Konstanter Wert erwartet")]
    [InlineData("var x : Integer; const c = x;", "Zeile 1: Konstanter Wert erwartet")]
    [InlineData("const c : Integer = 'a';", "Zeile 1: Typ Integer erwartet, aber String gefunden")]
    [InlineData("{ offen", "Zeile 1: Kommentar ist nicht geschlossen")]
    [InlineData("\n(* offen", "Zeile 2: Kommentar ist nicht geschlossen")]
    [InlineData("const a = $;", "Zeile 1: Ungültige Hexadezimalzahl")]
    [InlineData("const a = 99999999999999999999;", "Zeile 1: Zahl 99999999999999999999 ist zu groß")]
    [InlineData("const a = #;", "Zeile 1: Ungültiges Zeichen nach '#'")]
    [InlineData("const a = 'offen", "Zeile 1: Text ist nicht geschlossen")]
    [InlineData("const a = 'offen\n';", "Zeile 1: Text ist nicht geschlossen")]
    [InlineData("const a = ?;", "Zeile 1: Ungültiges Zeichen '?'")]
    public void Errors_outside_of_the_function_have_a_line_number(string script, string expected) =>
        Assert.Equal(expected, ScriptError(script));

    [Fact]
    public void Comments_are_skipped() =>
        Assert.Equal("a", Run("{ x } (* y\n z *) Result := 'a'; // Ende"));

    // ── Values and operators ──────────────────────────────────────────────────

    [Theory]
    [InlineData("1 + 2 * 3 - 4", "3")]
    [InlineData("(1 + 2) * 3", "9")]
    [InlineData("+5", "5")]
    [InlineData("-5 + 2", "-3")]
    [InlineData("2 * -3", "-6")]
    [InlineData("10 / 4", "2")]
    [InlineData("10 div 4", "2")]
    [InlineData("10 mod 4", "2")]
    [InlineData("1 shl 4", "16")]
    [InlineData("(-1) shr 28", "15")]
    [InlineData("256 shr 4", "16")]
    [InlineData("12 and 10", "8")]
    [InlineData("12 or 3", "15")]
    [InlineData("12 xor 10", "6")]
    [InlineData("not 0", "-1")]
    [InlineData("$FF", "255")]
    [InlineData("3000000000", "3000000000")]
    [InlineData("5000000000", "5000000000")]
    [InlineData("-5000000000", "-5000000000")]
    [InlineData("2147483647 + 1", "-2147483648")]
    public void Whole_numbers(string expression, string expected) => Assert.Equal(expected, EvalInt(expression));

    [Theory]
    [InlineData("1.5 + 1", "2.500000000000")]
    [InlineData("1 - 0.5", "0.500000000000")]
    [InlineData("2 * 1.5e1", "30.000000000000")]
    [InlineData("1 / 4.0", "0.250000000000")]
    [InlineData("-1.25E-1", "-0.125000000000")]
    [InlineData("1e+2", "100.000000000000")]
    [InlineData("Pi", "3.141592653590")]
    [InlineData("1e30", "1000000000000000019884624838656.000000000000")]
    public void Floating_point_numbers(string expression, string expected) =>
        Assert.Equal(expected, Eval($"FloatToStr({expression})"));

    [Theory]
    [InlineData("1 = 1", true)]
    [InlineData("1 <> 1", false)]
    [InlineData("1 < 2", true)]
    [InlineData("2 <= 1", false)]
    [InlineData("2 > 1.5", true)]
    [InlineData("1.5 >= 2", false)]
    [InlineData("'a' < 'b'", true)]
    [InlineData("True > False", true)]
    [InlineData("3 in [1, 3..5]", true)]
    [InlineData("2 in [1, 3..5]", false)]
    [InlineData("'b' in ['a'..'c']", true)]
    [InlineData("1 in []", false)]
    [InlineData("True and not False", true)]
    [InlineData("False or False", false)]
    [InlineData("True xor True", false)]
    public void Conditions(string condition, bool expected) =>
        Assert.Equal(expected ? "ja" : "nein", Run($"if {condition} then Result := 'ja' else Result := 'nein';"));

    [Fact]
    public void Right_side_of_and_and_or_is_evaluated_only_if_needed() =>
        Assert.Equal("ok", Run("if (Length(Data) > 0) and (Data[0] = 1) then Result := 'falsch';"
                               + "if (Length(Data) = 0) or (Data[0] = 1) then Result := 'ok';"));

    [Theory]
    [InlineData("'a' + 'b'", "ab")]
    [InlineData("'it''s'", "it's")]
    [InlineData("'a'#13#10'b'", "a\r\nb")]
    [InlineData("'abc'[2]", "b")]
    public void Texts(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Theory]
    [InlineData("Byte(300)", "44")]
    [InlineData("Byte('A')", "65")]
    [InlineData("Byte('')", "0")]
    [InlineData("Integer(True)", "1")]
    [InlineData("ShortInt(200)", "-56")]
    [InlineData("SmallInt(40000)", "-25536")]
    [InlineData("Word(-1)", "65535")]
    [InlineData("Cardinal(-1)", "4294967295")]
    [InlineData("Int64(5)", "5")]
    [InlineData("Ord('A')", "65")]
    [InlineData("Ord(False)", "0")]
    [InlineData("Pred(5)", "4")]
    [InlineData("Succ(5)", "6")]
    [InlineData("Abs(-5)", "5")]
    [InlineData("Sqr(-5)", "25")]
    [InlineData("Length('abc')", "3")]
    public void Conversions(string expression, string expected) => Assert.Equal(expected, EvalInt(expression));

    [Fact]
    public void Conversions_to_other_types()
    {
        Assert.Equal("AB", Eval("Char(65) + Chr(66)"));
        Assert.Equal("a", Eval("String('a')"));
        Assert.Equal("ja", Run("if Boolean(2) then Result := 'ja';"));
        Assert.Equal("0.100000001490", Eval("FloatToStr(Single(0.1))"));
        Assert.Equal("1.500000000000", Eval("FloatToStr(Abs(-1.5))"));
        Assert.Equal("2.250000000000", Eval("FloatToStr(Sqr(-1.5))"));
    }

    [Theory]
    [InlineData("Result := 1;", "Typ String erwartet, aber Integer gefunden")]
    [InlineData("Result := 'a' + 1;", "Typ String erwartet, aber Integer gefunden")]
    [InlineData("Result := 1 + 'a';", "Typ String ist hier nicht erlaubt")]
    [InlineData("if 1 then", "Typ Boolean erwartet, aber Integer gefunden")]
    [InlineData("if 1 = 'a' then", "Typ String erwartet, aber Integer gefunden")]
    [InlineData("foo := 1;", "Unbekannter Bezeichner 'foo'")]
    [InlineData("for foo := 1 to 2 do", "Unbekannter Bezeichner 'foo'")]
    [InlineData("i_Datatyp;", "':=' erwartet, aber ';' gefunden")]
    [InlineData("Length('a') := 1;", "Zuweisung ist hier nicht möglich")]
    [InlineData("(i_Datatyp) := 1;", "Zuweisung ist hier nicht möglich")]
    [InlineData("break;", "'break' außerhalb einer Schleife")]
    [InlineData("with Data do", "'with' wird nicht unterstützt")]
    [InlineData("i_Datatyp := 1", null)]
    [InlineData("i_Datatyp := 1 Result", "';' erwartet, aber 'Result' gefunden")]
    [InlineData("case 1 of 1: Exit 2: end", "';' erwartet, aber '2' gefunden")]
    [InlineData("IntToStr(1, 2);", "Falsche Anzahl Parameter für IntToStr")]
    [InlineData("Inc(5);", "Für Inc ist eine Variable nötig")]
    [InlineData("SetLength(i_Datatyp, 2);", "SetLength ist hier nicht möglich")]
    [InlineData("DecodeDate(Now, 1, 2, 3);", "Für DecodeDate sind Variablen nötig")]
    [InlineData("TStringList.Create.Sort;", "TStringList.Sort wird nicht unterstützt")]
    public void Errors_in_the_function(string body, string? expected)
    {
        if (expected is null) Compile(body);
        else Assert.Equal($"Zeile 4: {expected}", CompileError(body));
    }

    // ── Statements ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("for i := 1 to 3 do Result := Result + IntToStr(i);", "123")]
    [InlineData("for i := 3 downto 1 do Result := Result + IntToStr(i);", "321")]
    [InlineData("for i := 1 to 5 do begin if i = 2 then continue; if i = 4 then break; Result := Result + IntToStr(i); end;", "13")]
    [InlineData("for i := 1 to 5 do begin Result := Result + 'x'; exit; end;", "x")]
    [InlineData("while i < 3 do begin i := i + 1; if i = 2 then continue; Result := Result + IntToStr(i); end;", "13")]
    [InlineData("while True do begin Result := 'x'; break; end; Result := Result + 'y';", "xy")]
    [InlineData("while True do begin Result := 'x'; exit; end;", "x")]
    [InlineData("repeat Inc(i); Result := Result + IntToStr(i); until i >= 3;", "123")]
    [InlineData("repeat Result := 'x'; break; until False; Result := Result + 'y';", "xy")]
    [InlineData("repeat Result := 'x'; exit; until False;", "x")]
    [InlineData("case i_Datatyp of 1, 2: Result := 'a'; 3..5: Result := 'b' end;", "b")]
    [InlineData("case i_Datatyp of 1: Result := 'a'; else Result := 'c'; end;", "c")]
    [InlineData("case i_Datatyp of 1: Result := 'a' else Result := 'c' end;", "c")]
    [InlineData("case i_Datatyp of 1: Result := 'a'; end;", "")]
    [InlineData("case 'x' of 'x': Result := 'text'; end;", "text")]
    [InlineData("if False then Result := 'a';;", "")]
    [InlineData("if True then else Result := 'a';", "")]
    [InlineData("begin DataToString := 'a'; end", "a")]
    public void Statements(string body, string expected) => Assert.Equal(expected, Run(body, "var i : Integer;"));

    [Theory]
    [InlineData("try Result := 'a'; finally Result := Result + 'b'; end;", "ab")]
    [InlineData("try Result := 'a'; exit; finally Result := Result + 'b'; end; Result := 'c';", "ab")]
    [InlineData("try Result := 'a'; finally exit; end; Result := 'c';", "a")]
    [InlineData("try Result := 'a'; except Result := 'b'; end;", "a")]
    [InlineData("try Result := 'a'; i := 1 div i; Result := 'b'; except Result := Result + 'c'; end;", "ac")]
    [InlineData("try except end; try finally end;", "")]
    public void Exceptions(string body, string expected) => Assert.Equal(expected, Run(body, "var i : Integer;"));

    [Fact]
    public void Finally_runs_after_an_error_too() =>
        Assert.Equal("ab", Run("try try Result := 'a'; i := 1 div i; finally Result := Result + 'b'; end; except end;", "var i : Integer;"));

    [Theory]
    [InlineData("i := 1 div i;", "Zeile 4: Division durch null")]
    [InlineData("Result := FloatToStr(1 / 0.0);", "Zeile 4: Division durch null")]
    [InlineData("i := Data[5];", "Zeile 4: Index 5 liegt außerhalb von [0..0]")]
    [InlineData("i := GetInt(Data, 5);", "Zeile 4: Zugriff außerhalb der Daten")]
    [InlineData("i := GetInt(Data, -1);", "Zeile 4: Ungültige Position -1 in den Daten")]
    [InlineData("Result := 'abc'[4];", "Zeile 4: Zeichen 4 liegt außerhalb des Textes (Länge 3)")]
    [InlineData("while True do;", "Zeile 4: Endlosschleife abgebrochen")]
    [InlineData("try while True do; except end;", "Zeile 4: Endlosschleife abgebrochen")]
    [InlineData("DataToString(1, Data);", "Zeile 4: Zu viele verschachtelte Aufrufe")]
    [InlineData("l.Clear;", "Zeile 4: TStringList wurde nicht erzeugt (Create fehlt)")]
    [InlineData("SetLength(Data, -1);", "Zeile 4: Ungültige Arraygröße")]
    [InlineData("\ni := StrToInt64('x');", "Zeile 5: 'x' ist keine ganze Zahl")]
    [InlineData("Result := FloatToStr(StrToFloat('x'));", "Zeile 4: 'x' ist keine Zahl")]
    [InlineData("i := Round(1e30);", "Zeile 4: Zahl ist zu groß")]
    [InlineData("EncodeDate(2026, 13, 1);", "Zeile 4: Ungültiges Datum")]
    public void Runtime_errors_have_a_line_number(string body, string expected) =>
        Assert.Equal(expected, RunError(body, "var i : Integer; l : TStringList;", 0));

    // ── Variables, routines, arrays ───────────────────────────────────────────

    [Fact]
    public void Global_variables_keep_their_values()
    {
        var script = Compile("Inc(n, 2); Result := IntToStr(n);", globals: "var n : Integer;\n");
        Assert.Equal("2", script.DataToString(1, []));
        Assert.Equal("4", script.DataToString(1, []));
    }

    [Fact]
    public void Constants_and_types() =>
        Assert.Equal("7 0.500000000000 x", Run("a := c; Result := IntToStr(a) + ' ' + FloatToStr(f) + ' ' + t;",
            "const t = 'x'; var a : TNumber;", "const c = 3 + 4; f : Single = 0.5; type TNumber = Byte; TOther = Word;\n"));

    [Fact]
    public void Routines_with_parameters() =>
        Assert.Equal("6 3 9", Run(
            "a := 1; Twice(a, 5); Result := IntToStr(a) + ' ' + IntToStr(Add(1, 2)); Reset(a); Result := Result + ' ' + IntToStr(a);",
            "var a : Integer;", """
            function Add(const a, b : Integer) : Integer; forward;
            procedure Twice(var x : Integer; by : Integer);
            begin x := x + by; end;
            procedure Reset(out x : Integer;);
            begin x := 9; end;
            function Add;
            begin Result := a + b; end;

            """));

    [Theory]
    [InlineData("P(5);", "Zeile 6: Für x ist eine Variable nötig")]
    [InlineData("P(b);", "Zeile 6: Typ Integer erwartet, aber Byte gefunden")]
    [InlineData("P;", "Zeile 6: Falsche Anzahl Parameter für P")]
    public void Var_parameters_need_a_matching_variable(string body, string expected) =>
        Assert.Equal(expected, CompileError(body, "var b : Byte;", "procedure P(var x : Integer);\nbegin end;\n"));

    [Fact]
    public void Arrays() => Assert.Equal("5 8 1 1 3 0 5", Run("""
        a[1, 2] := 5;
        b := a;                      // a copy
        a[1][2] := 8;
        Result := IntToStr(b[1, 2]) + ' ' + IntToStr(a[1, 2]) + ' ' + IntToStr(Low(a)) + ' ';
        yes[True] := 1;
        Result := Result + IntToStr(yes[1]) + ' ' + IntToStr(High(a)) + ' ' + IntToStr(all[255]);
        SetArrayLength(d, 2);
        d[1] := 5;
        SetLength(d, 3);
        Result := Result + ' ' + IntToStr(d[1]);
        """, "var a, b : array[1..3, 0..2] of Integer; yes : array[Boolean] of Byte; all : array[Byte] of Byte; d : array of Integer;"));

    [Fact]
    public void Byte_arrays_and_text_characters() => Assert.Equal("2 7 aXc ab", Run("""
        SetLength(d, 2);
        d[1] := 7;
        s := 'abc';
        s[2] := 'X';
        Result := IntToStr(GetArrayLength(d)) + ' ' + IntToStr(d[1]) + ' ' + s;
        s := 'abc';
        SetLength(s, 2);
        Result := Result + ' ' + s;
        SetLength(s, 4);
        if Length(s) <> 4 then Result := 'falsch';
        """, "var d : array of Byte; s : String;"));

    [Fact]
    public void Arrays_must_have_the_same_shape()
    {
        const string types = "var a : array[0..2] of Integer; b : array[0..3] of Integer; c : array of Integer;";
        Assert.Contains("erwartet", CompileError("a := b;", types));
        Assert.Contains("erwartet", CompileError("a := c;", types));
        Assert.Equal("", Run("c := c;", types));
    }

    [Theory]
    [InlineData("Dec(i); Result := IntToStr(i);", "-1")]
    [InlineData("if not b then Result := 'aus';", "aus")]
    [InlineData("s := 'abcdef'; Delete(s, 2, 3); Result := s;", "aef")]
    [InlineData("s := 'abc'; Delete(s, 9, 3); Delete(s, 0, 1); Delete(s, 1, 0); Result := s;", "abc")]
    [InlineData("s := 'ac'; Insert('b', s, 2); Insert('d', s, 99); Result := s;", "abcd")]
    [InlineData("DecodeDate(EncodeDate(2026, 12, 24), y, m, d); Result := IntToStr(y) + IntToStr(m) + IntToStr(d);", "20261224")]
    [InlineData("DecodeTime(EncodeTime(10, 20, 30, 500), h, m, d, i); Result := IntToStr(h) + IntToStr(m) + IntToStr(d);", "102030")]
    public void Variables_start_empty_and_can_be_changed(string body, string expected) =>
        Assert.Equal(expected, Run(body, "var i : Integer; s : String; b : Boolean; y, m, d, h : Word;"));

    // ── TStringList ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("l.Add('a'); l.Add('b'); Result := l.Text;", "a\r\nb\r\n")]
    [InlineData("l.Text := 'a'#13#10'b'; Result := IntToStr(l.Count) + l[1];", "2b")]
    [InlineData("l.Text := 'a'#13#10; Result := IntToStr(l.Count);", "1")]
    [InlineData("l.CommaText := 'a,b c,\"d \"\"e\"\"\",'; Result := IntToStr(l.Count) + l[3];", "5d \"e\"")]
    [InlineData("l.CommaText := ' \"offen'; Result := l[0];", "offen")]
    [InlineData("l.Add('a b'); l.Add('c'); l.Add('d\"'); Result := l.CommaText;", "\"a b\",c,\"d\"\"\"")]
    [InlineData("l.Add(''); Result := l.CommaText;", "\"\"")]
    [InlineData("l.Delimiter := ';'; l.DelimitedText := 'a;b'; Result := l.Strings[1] + l.Delimiter + l.DelimitedText;", "b;a;b")]
    [InlineData("l.Delimiter := ''; Result := IntToStr(Ord(l.Delimiter));", "0")]
    [InlineData("l.Add('a'); l.Insert(0, 'b'); l.Insert(2, 'c'); l.Delete(1); l[1] := 'd'; Result := l.CommaText;", "b,d")]
    [InlineData("l.Add('Abc'); Result := IntToStr(l.IndexOf('ABC')) + IntToStr(l.IndexOf('x'));", "0-1")]
    [InlineData("l.Add('a'); l.Clear; Result := IntToStr(l.Count); l.Free;", "0")]
    public void String_lists(string body, string expected) =>
        Assert.Equal(expected, Run("l := TStringList.Create; " + body, "var l : TStringList;"));

    [Fact]
    public void Index_outside_of_a_string_list_is_reported() =>
        Assert.Equal("Zeile 4: Index 0 liegt außerhalb der Liste (0 Einträge)",
                     RunError("l := TStringList.Create; Result := l[0];", "var l : TStringList;"));

    // ── Functions ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("IntToHex(255, 4)", "00FF")]
    [InlineData("Int64ToStr(5)", "5")]
    [InlineData("IntToStr(StrToInt(' 12 '))", "12")]
    [InlineData("IntToStr(StrToInt('$1F'))", "31")]
    [InlineData("IntToStr(StrToInt('$x'))", "-1")]
    [InlineData("IntToStr(StrToInt('x'))", "-1")]
    [InlineData("IntToStr(StrToInt('9999999999'))", "-1")]
    [InlineData("IntToStr(StrToIntDef('x', 7))", "7")]
    [InlineData("IntToStr(StrToInt64('9999999999'))", "9999999999")]
    [InlineData("IntToStr(StrToInt64Def('x', 8))", "8")]
    [InlineData("FloatToStr(StrToFloat('1.5'))", "1.500000000000")]
    [InlineData("IntToStr(Round(2.5)) + IntToStr(Round(3.5))", "24")]
    [InlineData("IntToStr(Trunc(-2.9))", "-2")]
    [InlineData("FloatToStr(Int(2.75) + Frac(3.25))", "2.250000000000")]
    [InlineData("FloatToStr(Sqrt(16) + Sin(0) + Cos(0))", "5.000000000000")]
    [InlineData("Copy('abcdef', 2, 3) + Copy('ab', 0, 1) + Copy('ab', 3, 1) + Copy('ab', 1, 0)", "bcda")]
    [InlineData("IntToStr(Pos('c', 'abc')) + IntToStr(Pos('x', 'abc')) + IntToStr(Pos('', 'abc'))", "300")]
    [InlineData("UpperCase('aü') + AnsiUpperCase('b') + LowerCase('C') + AnsiLowerCase('D')", "AÜBcd")]
    [InlineData("Trim(' a ') + TrimLeft(' b ') + TrimRight(' c ')", "ab  c")]
    [InlineData("StringOfChar('x', 3) + Replicate('y', 2) + Replicate('', 2)", "xxxyy")]
    [InlineData("PadL('a', 3) + PadR('b', 3) + PadZ('7', 3)", "  ab  007")]
    [InlineData("IntToStr(DayOfWeek(EncodeDate(2026, 12, 24)))", "5")]
    [InlineData("SimotionTimeToString(1000)", "T#1s")]
    public void Library(string expression, string expected) => Assert.Equal(expected, Eval(expression));

    [Theory]
    [InlineData("dd.mm.yyyy hh:nn:ss.zzz", "24.12.2026 09:05:07.008")]
    [InlineData("d/m/yy h:mm:s z", "24/12/26 9:05:7 8")]
    [InlineData("\"Zeit:\" hh 'Uhr' x", "Zeit: 09 Uhr x")]
    [InlineData("hh \"offen", "09 offen")]
    public void Date_format(string format, string expected)
    {
        var old = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(expected, Eval($"FormatDateTime('{format.Replace("'", "''")}', EncodeDate(2026, 12, 24) + EncodeTime(9, 5, 7, 8))"));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void Dates_use_the_format_of_the_computer()
    {
        var time = new DateTime(2026, 12, 24, 9, 5, 7);
        const string value = "EncodeDate(2026, 12, 24) + EncodeTime(9, 5, 7, 0)";
        Assert.Equal($"{time:d} {time:T}", Eval($"DateTimeToStr({value})"));
        Assert.Equal($"{time:d}", Eval("DateTimeToStr(EncodeDate(2026, 12, 24))"));
        Assert.Equal($"{time:d}", Eval($"DateToStr({value})"));
        Assert.Equal($"{time:T}", Eval($"TimeToStr({value})"));
        Assert.Equal("(ungültiges Datum)", Eval("DateToStr(1e10)"));
    }

    [Fact]
    public void Clock_functions_give_the_current_time() =>
        Assert.Equal("ok", Run("if (Now >= Date) and (Now < Date + 1.1) and (Time < 1) then Result := 'ok';"));

    [Fact]
    public void Functions_for_plc_data()
    {
        byte[] data = [0xFE, 0xFF, 0xFF, 0xFF, 1, 0, 0, 0];
        string[] calls = ["BytesToLongInt", "BytesToShort", "BytesToInt64", "BytesToWord", "BytesToLongWord", "GetWord", "GetDWord",
                          "GetSint", "GetUSint", "GetInt", "GetUInt", "GetDInt", "GetUDInt", "GetTime"];
        Assert.Equal("-2 -2 8589934590 65534 4294967294 65534 4294967294 -2 254 -2 65534 -2 4294967294 4294967294",
                     string.Join(" ", calls.Select(c => Eval($"IntToStr({c}(Data, 0))", data))));
        Assert.Equal("ja", Run("if GetBool(Data, 4) and not GetBool(Data, 0) then Result := 'ja';", "", "", data));
        Assert.Equal("1.500000000000", Eval("FloatToStr(GetReal(Data, 0))", BitConverter.GetBytes(1.5f)));
        Assert.Equal("1.500000000000", Eval("FloatToStr(GetLReal(Data, 0))", BitConverter.GetBytes(1.5)));
        Assert.Equal("ab", Eval("GetString(Data, 0, 5)", [5, 2, (byte)'a', (byte)'b', 0]));

        byte[] time = [.. BitConverter.GetBytes(43_200_000), .. BitConverter.GetBytes(1)]; // noon, 1992-01-01
        Assert.Equal("33604.500000000000", Eval("FloatToStr(GetDateTime(Data, 0))", time));
        Assert.Equal("33604.000000000000", Eval("FloatToStr(GetDate(Data, 4))", time));
        Assert.Equal("33603.500000000000", Eval("FloatToStr(GetTimeOfDay(Data, 0))", time));
        Assert.Equal("0.000000000000", Eval("FloatToStr(GetDateTime(Data, 0))", new byte[8]));
    }
}
