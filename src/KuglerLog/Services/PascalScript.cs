using System.Globalization;

namespace KuglerLog.Services;

/// <summary>Error in a Pascal decoder script; the message is shown to the user.</summary>
public sealed class PascalScriptException(string message) : Exception(message);

/// <summary>
/// Runs decoder scripts written for the Delphi version, which used RemObjects Pascal Script.
///
/// Supported: functions and procedures (also with var parameters), global variables and
/// constants, integers, floats, strings, booleans, TDateTime, arrays, TStringList, and all
/// statements except "with". Not supported: records, enumerations and other classes. These are
/// reported as compile errors with a line number.
///
/// The script is compiled to delegates. Like in Delphi, TDateTime is a number (days since
/// 1899-12-30) and global variables keep their values between calls.
/// </summary>
public sealed class PascalScript
{
    private const int MaxLoopSteps = 5_000_000;
    private const int MaxCallDepth = 200;

    private readonly Runtime _runtime;
    private readonly Routine _entry;

    private PascalScript(Runtime runtime, Routine entry)
    {
        _runtime = runtime;
        _entry = entry;
    }

    /// <summary>True if the text looks like a Pascal script rather than a C# script.</summary>
    public static bool IsPascal(string source) =>
        System.Text.RegularExpressions.Regex.IsMatch(source, @"^\s*(function|procedure)\s+\w+",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>Compiles a script that defines DataToString(Integer, TIdBytes) : String.</summary>
    public static PascalScript Compile(string source) => new Compiler(source).CompileScript();

    /// <summary>Calls the script's DataToString function.</summary>
    public string DataToString(int dataType, byte[] data)
    {
        _runtime.LoopSteps = 0;
        _runtime.Depth = 0;
        try
        {
            return (string)_entry.Call(_runtime, [(long)dataType, data])!;
        }
        catch (PascalScriptException ex)
        {
            throw new PascalScriptException($"Zeile {_runtime.Line}: {ex.Message}");
        }
        catch (DivideByZeroException)
        {
            throw new PascalScriptException($"Zeile {_runtime.Line}: Division durch null");
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException)
        {
            throw new PascalScriptException($"Zeile {_runtime.Line}: Zugriff außerhalb der Daten");
        }
    }

    // ── Types ─────────────────────────────────────────────────────────────────

    internal enum Kind { None, Int, Float, Text, Bool, Array, StringList }

    /// <summary>Runtime values: long, double, string, bool, byte[] or object?[], ScriptStringList.</summary>
    internal sealed class PType(Kind kind, string name)
    {
        public Kind Kind { get; } = kind;
        public string Name { get; } = name;
        public Func<long, long>? Wrap { get; init; }   // Int: cut to the size of the type
        public PType? Element { get; init; }           // Array
        public long Low { get; init; }
        public long High { get; init; } = -1;
        public bool IsDynamic { get; init; }

        public object? Default() => Kind switch
        {
            Kind.Int   => 0L,
            Kind.Float => 0.0,
            Kind.Text  => "",
            Kind.Bool  => false,
            Kind.Array => NewArray(IsDynamic ? 0 : High - Low + 1),
            _          => null
        };

        public Array NewArray(long length)
        {
            if (length is < 0 or > 10_000_000) throw new PascalScriptException("Ungültige Arraygröße");
            if (Element == Byte) return new byte[length];
            var items = new object?[length];
            for (int i = 0; i < items.Length; i++) items[i] = Element!.Default();
            return items;
        }

        /// <summary>Converts a value of a compatible type for storage in a variable of this type.</summary>
        public object? Store(object? value) => Kind switch
        {
            Kind.Int                        => Wrap!((long)value!),
            Kind.Float when this == Single  => (double)(float)ToDouble(value),
            Kind.Float                      => ToDouble(value),
            Kind.Array when !IsDynamic      => CopyArray((Array)value!),
            _                               => value
        };

        private Array CopyArray(Array source)
        {
            var copy = (Array)source.Clone();
            if (Element!.Kind == Kind.Array && copy is object?[] items)
                for (int i = 0; i < items.Length; i++) items[i] = Element.Store(items[i]);
            return copy;
        }

        public bool Accepts(PType other) =>
            Kind == other.Kind
                ? Kind != Kind.Array
                  || (Element!.Accepts(other.Element!) && (Element == Byte) == (other.Element == Byte)
                      && IsDynamic == other.IsDynamic && (IsDynamic || High - Low == other.High - other.Low))
                : Kind == Kind.Float && other.Kind == Kind.Int;

        public static readonly PType None = new(Kind.None, "nichts");
        public static readonly PType Byte = new(Kind.Int, "Byte") { Wrap = v => (byte)v };
        public static readonly PType Integer = new(Kind.Int, "Integer") { Wrap = v => (int)v };
        public static readonly PType Cardinal = new(Kind.Int, "Cardinal") { Wrap = v => (uint)v };
        public static readonly PType Word = new(Kind.Int, "Word") { Wrap = v => (ushort)v };
        public static readonly PType SmallInt = new(Kind.Int, "SmallInt") { Wrap = v => (short)v };
        public static readonly PType ShortInt = new(Kind.Int, "ShortInt") { Wrap = v => (sbyte)v };
        public static readonly PType Int64 = new(Kind.Int, "Int64") { Wrap = v => v };
        public static readonly PType Float = new(Kind.Float, "Extended");
        public static readonly PType Single = new(Kind.Float, "Single");
        public static readonly PType Text = new(Kind.Text, "String");
        public static readonly PType Bool = new(Kind.Bool, "Boolean");
        public static readonly PType Bytes = new(Kind.Array, "TIdBytes") { Element = Byte, IsDynamic = true };
        public static readonly PType StringList = new(Kind.StringList, "TStringList");

        public static readonly Dictionary<string, PType> ByName = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Byte"] = Byte, ["Integer"] = Integer, ["LongInt"] = Integer, ["Int64"] = Int64,
            ["Cardinal"] = Cardinal, ["LongWord"] = Cardinal, ["DWord"] = Cardinal,
            ["Word"] = Word, ["SmallInt"] = SmallInt, ["ShortInt"] = ShortInt,
            ["Extended"] = Float, ["Double"] = Float, ["Real"] = Float, ["Currency"] = Float,
            ["Single"] = Single, ["TDateTime"] = Float, ["TDate"] = Float, ["TTime"] = Float,
            ["String"] = Text, ["AnsiString"] = Text, ["WideString"] = Text, ["UnicodeString"] = Text,
            ["Char"] = Text, ["AnsiChar"] = Text, ["WideChar"] = Text,
            ["Boolean"] = Bool, ["TIdBytes"] = Bytes, ["TBytes"] = Bytes,
            ["TStringList"] = StringList, ["TStrings"] = StringList
        };
    }

    internal static double ToDouble(object? value) => value is long l ? l : (double)value!;

    // ── Runtime ───────────────────────────────────────────────────────────────

    private enum Flow { Next, Break, Continue, Exit }

    private sealed class Runtime
    {
        public object?[] Globals = [];
        public int Line;
        public int LoopSteps;
        public int Depth;

        public void CountLoopStep()
        {
            if (++LoopSteps > MaxLoopSteps) throw new PascalScriptException("Endlosschleife abgebrochen");
        }
    }

    private sealed class Frame(Runtime runtime, int slots)
    {
        public readonly Runtime Runtime = runtime;
        public readonly object?[] Slots = new object?[slots];
    }

    /// <summary>Points to the caller's variable for a var parameter.</summary>
    private sealed record Reference(Func<object?> Get, Action<object?> Set);

    private delegate Flow Statement(Frame frame);

    /// <summary>A compiled expression. Set is null if it cannot be assigned to.</summary>
    private sealed record Expr(PType Type, Func<Frame, object?> Get, Action<Frame, object?>? Set = null)
    {
        public bool IsConstant { get; init; }
    }

    private sealed record Variable(string Name, PType Type, int Slot, bool IsGlobal, bool IsReference);

    private sealed class Routine
    {
        public required string Name;
        public required List<Variable> Parameters;
        public required PType Result;
        public readonly List<Variable> Locals = [];
        public int ResultSlot;
        public Statement? Body;

        /// <summary>Arguments are values, or Reference objects for var parameters.</summary>
        public object? Call(Runtime runtime, object?[] arguments)
        {
            if (++runtime.Depth > MaxCallDepth) throw new PascalScriptException("Zu viele verschachtelte Aufrufe");
            var frame = new Frame(runtime, Locals.Count);
            for (int i = 0; i < Locals.Count; i++)
                frame.Slots[i] = i < arguments.Length
                    ? (Parameters[i].IsReference ? arguments[i] : Parameters[i].Type.Store(arguments[i]))
                    : Locals[i].Type.Default();
            Body!(frame);
            runtime.Depth--;
            return Result == PType.None ? null : frame.Slots[ResultSlot];
        }
    }

    // ── Lexer ─────────────────────────────────────────────────────────────────

    private enum Tok { End, Name, Int, Float, Text, Symbol }

    private readonly record struct Token(Tok Kind, string Text, object? Value, int Line);

    private static List<Token> Tokenize(string s)
    {
        var tokens = new List<Token>();
        int i = 0, line = 1;

        void SkipTo(string end)
        {
            int close = s.IndexOf(end, i, StringComparison.Ordinal);
            if (close < 0) throw Error(line, "Kommentar ist nicht geschlossen");
            line += s.AsSpan(i, close - i).Count('\n');
            i = close + end.Length;
        }

        while (i < s.Length)
        {
            char c = s[i];
            if (c == '\n') { line++; i++; }
            else if (char.IsWhiteSpace(c) || c == '\uFEFF') i++;
            else if (c == '{') SkipTo("}");
            else if (c == '(' && Next(1) == '*') SkipTo("*)");
            else if (c == '/' && Next(1) == '/') { while (i < s.Length && s[i] != '\n') i++; }
            else if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                tokens.Add(new(Tok.Name, s[start..i], null, line));
            }
            else if (char.IsAsciiDigit(c)) ReadNumber();
            else if (c == '$')
            {
                int start = ++i;
                while (i < s.Length && char.IsAsciiHexDigit(s[i])) i++;
                if (!long.TryParse(s.AsSpan(start, i - start), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex))
                    throw Error(line, "Ungültige Hexadezimalzahl");
                tokens.Add(new(Tok.Int, s[(start - 1)..i], hex, line));
            }
            else if (c is '\'' or '#') ReadText();
            else
            {
                string two = i + 1 < s.Length ? s.Substring(i, 2) : "";
                string symbol = two is ":=" or "<>" or "<=" or ">=" or ".." ? two : c.ToString();
                if (symbol.Length == 1 && !"+-*/=<>()[],;:.@^".Contains(c)) throw Error(line, $"Ungültiges Zeichen '{c}'");
                tokens.Add(new(Tok.Symbol, symbol, null, line));
                i += symbol.Length;
            }
        }
        tokens.Add(new(Tok.End, "Ende des Skripts", null, line));
        return tokens;

        char Next(int offset) => i + offset < s.Length ? s[i + offset] : '\0';

        void ReadNumber()
        {
            int start = i;
            bool isFloat = false;
            while (char.IsAsciiDigit(Next(0))) i++;
            if (Next(0) == '.' && char.IsAsciiDigit(Next(1))) // not the ".." of a range
            {
                isFloat = true;
                i++;
                while (char.IsAsciiDigit(Next(0))) i++;
            }
            if (Next(0) is 'e' or 'E' && (char.IsAsciiDigit(Next(1)) || (Next(1) is '+' or '-' && char.IsAsciiDigit(Next(2)))))
            {
                isFloat = true;
                i += 2;
                while (char.IsAsciiDigit(Next(0))) i++;
            }
            string text = s[start..i];
            if (isFloat)
                tokens.Add(new(Tok.Float, text, double.Parse(text, CultureInfo.InvariantCulture), line));
            else if (long.TryParse(text, CultureInfo.InvariantCulture, out long number))
                tokens.Add(new(Tok.Int, text, number, line));
            else
                throw Error(line, $"Zahl {text} ist zu groß");
        }

        // 'text', '' inside a text, and #13#10 join to a single literal
        void ReadText()
        {
            var text = new System.Text.StringBuilder();
            while (Next(0) is '\'' or '#')
            {
                if (s[i] == '#')
                {
                    int start = ++i;
                    while (char.IsAsciiDigit(Next(0))) i++;
                    if (!ushort.TryParse(s.AsSpan(start, i - start), CultureInfo.InvariantCulture, out ushort code))
                        throw Error(line, "Ungültiges Zeichen nach '#'");
                    text.Append((char)code);
                    continue;
                }
                for (i++; ; i++)
                {
                    if (Next(0) is '\0' or '\n' or '\r') throw Error(line, "Text ist nicht geschlossen");
                    if (s[i] == '\'')
                    {
                        i++;
                        if (Next(0) != '\'') break;
                    }
                    text.Append(s[i]);
                }
            }
            tokens.Add(new(Tok.Text, "Text", text.ToString(), line));
        }
    }

    private static PascalScriptException Error(int line, string message) => new($"Zeile {line}: {message}");

    // ── Compiler ──────────────────────────────────────────────────────────────

    private sealed class Compiler
    {
        private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        {
            "and", "array", "begin", "case", "const", "div", "do", "downto", "else", "end", "except",
            "finally", "for", "function", "if", "in", "mod", "not", "of", "or", "procedure", "record",
            "repeat", "shl", "shr", "then", "to", "try", "type", "until", "var", "while", "with", "xor"
        };

        private readonly List<Token> _tokens;
        private int _pos;

        private readonly Dictionary<string, Expr> _constants = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PType> _types = new(PType.ByName, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Routine> _routines = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Variable> _globals = [];
        private Routine? _current;
        private int _loopDepth;

        public Compiler(string source)
        {
            _tokens = Tokenize(source);
            _constants["True"] = Constant(PType.Bool, true);
            _constants["False"] = Constant(PType.Bool, false);
            _constants["Pi"] = Constant(PType.Float, Math.PI);
        }

        // ── Token helpers ─────────────────────────────────────────────────────

        private Token Current => _tokens[_pos];

        private bool Is(string text) =>
            Current.Kind is Tok.Name or Tok.Symbol && Current.Text.Equals(text, StringComparison.OrdinalIgnoreCase);

        private bool Take(string text)
        {
            if (!Is(text)) return false;
            _pos++;
            return true;
        }

        private void Expect(string text)
        {
            if (!Take(text)) throw Fail($"'{text}' erwartet, aber '{Current.Text}' gefunden");
        }

        private string TakeName()
        {
            if (Current.Kind != Tok.Name || Reserved.Contains(Current.Text))
                throw Fail($"Name erwartet, aber '{Current.Text}' gefunden");
            return _tokens[_pos++].Text;
        }

        private PascalScriptException Fail(string message) => Error(Current.Line, message);

        private static Expr Constant(PType type, object? value) => new(type, _ => value) { IsConstant = true };

        private object? ConstantValue(PType? type = null)
        {
            var e = Expression();
            if (!e.IsConstant) throw Fail("Konstanter Wert erwartet");
            if (type is not null) Require(type, e);
            return e.Get(null!);
        }

        private void Require(PType target, Expr e)
        {
            if (!target.Accepts(e.Type)) throw Fail($"Typ {target.Name} erwartet, aber {e.Type.Name} gefunden");
        }

        private void RequireKind(Expr e, params ReadOnlySpan<Kind> kinds)
        {
            if (!kinds.Contains(e.Type.Kind)) throw Fail($"Typ {e.Type.Name} ist hier nicht erlaubt");
        }

        // ── Declarations ──────────────────────────────────────────────────────

        public PascalScript CompileScript()
        {
            if (Take("program")) { TakeName(); Expect(";"); }

            while (Current.Kind != Tok.End)
            {
                if (Take("const")) ConstSection();
                else if (Take("var")) VarSection(_globals, isGlobal: true);
                else if (Take("type")) TypeSection();
                else if (Is("function") || Is("procedure")) RoutineDeclaration();
                else if (Is("begin"))
                {
                    // Main program: checked, but never run, because only DataToString is called
                    _current = new Routine { Name = "", Parameters = [], Result = PType.None };
                    ParseStatement();
                    Expect(".");
                    break;
                }
                else throw Fail($"Unerwartet: '{Current.Text}'");
            }

            foreach (var routine in _routines.Values)
                if (routine.Body is null) throw Fail($"Funktion {routine.Name} ist nicht ausprogrammiert");

            if (!_routines.TryGetValue("DataToString", out var entry)
                || entry.Result != PType.Text || entry.Parameters is not [var first, var second]
                || first.Type.Kind != Kind.Int || second.Type != PType.Bytes
                || first.IsReference || second.IsReference)
                throw new PascalScriptException(
                    "Die Funktion DataToString(i_Datatyp : Integer; Data : TIdBytes) : String fehlt");

            var runtime = new Runtime { Globals = _globals.Select(g => g.Type.Default()).ToArray() };
            return new PascalScript(runtime, entry);
        }

        private bool AtDeclaration => Current.Kind == Tok.Name && !Reserved.Contains(Current.Text);

        private void ConstSection()
        {
            do
            {
                string name = TakeName();
                var type = Take(":") ? ParseType() : null;
                Expect("=");
                var e = Expression();
                if (!e.IsConstant) throw Fail("Konstanter Wert erwartet");
                if (type is not null) Require(type, e);
                var value = e.Get(null!);
                _constants[name] = Constant(type ?? e.Type, type is null ? value : type.Store(value));
                Expect(";");
            } while (AtDeclaration);
        }

        private void TypeSection()
        {
            do
            {
                string name = TakeName();
                Expect("=");
                _types[name] = ParseType();
                Expect(";");
            } while (AtDeclaration);
        }

        private void VarSection(List<Variable> scope, bool isGlobal)
        {
            do
            {
                var names = NameList();
                Expect(":");
                var type = ParseType();
                Expect(";");
                foreach (string name in names) Declare(scope, name, type, isGlobal, isReference: false);
            } while (AtDeclaration);
        }

        private List<string> NameList()
        {
            var names = new List<string> { TakeName() };
            while (Take(",")) names.Add(TakeName());
            return names;
        }

        private Variable Declare(List<Variable> scope, string name, PType type, bool isGlobal, bool isReference)
        {
            if (Find(scope, name) is not null) throw Fail($"'{name}' ist doppelt deklariert");
            var variable = new Variable(name, type, scope.Count, isGlobal, isReference);
            scope.Add(variable);
            return variable;
        }

        private static Variable? Find(List<Variable> scope, string name) =>
            scope.Find(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        private PType ParseType()
        {
            if (Take("array"))
            {
                if (!Take("["))
                {
                    Expect("of");
                    var element = ParseType();
                    return element == PType.Byte ? PType.Bytes
                        : new PType(Kind.Array, $"array of {element.Name}") { Element = element, IsDynamic = true };
                }
                var ranges = new List<(long Low, long High)>();
                do ranges.Add(IndexRange()); while (Take(","));
                Expect("]");
                Expect("of");
                var type = ParseType();
                for (int i = ranges.Count - 1; i >= 0; i--)
                {
                    var (low, high) = ranges[i];
                    if (high < low || high - low > 1_000_000) throw Fail("Ungültiger Arraybereich");
                    type = new PType(Kind.Array, $"array[{low}..{high}] of {type.Name}")
                        { Element = type, Low = low, High = high };
                }
                return type;
            }
            if (Is("record")) throw Fail("Records werden nicht unterstützt");

            string name = TakeName();
            if (_types.TryGetValue(name, out var known)) return known;
            _pos--;
            throw Fail($"Unbekannter Typ '{name}'");
        }

        private (long, long) IndexRange()
        {
            if (Take("Boolean")) return (0, 1);
            if (Take("Byte")) return (0, 255);
            long low = (long)ConstantValue(PType.Int64)!;
            Expect("..");
            return (low, (long)ConstantValue(PType.Int64)!);
        }

        private void RoutineDeclaration()
        {
            bool isFunction = Take("function");
            if (!isFunction) Expect("procedure");
            string name = TakeName();

            var locals = new List<Variable>();
            if (Take("("))
            {
                while (!Is(")"))
                {
                    bool isReference = Take("var") || Take("out");
                    if (!isReference) Take("const");
                    var names = NameList();
                    Expect(":");
                    var type = ParseType();
                    foreach (string p in names) Declare(locals, p, type, isGlobal: false, isReference);
                    if (!Take(";")) break;
                }
                Expect(")");
            }

            var result = PType.None;
            if (isFunction && Take(":")) result = ParseType();

            if (_routines.TryGetValue(name, out var routine))
            {
                // Body of a routine that was announced with "forward"
                if (routine.Body is not null) throw Fail($"'{name}' ist doppelt deklariert");
                if (locals.Count > 0 && locals.Count != routine.Parameters.Count)
                    throw Fail($"Parameter von '{name}' passen nicht zur Vorwärtsdeklaration");
            }
            else
            {
                if (isFunction && result == PType.None) throw Fail("Rückgabetyp fehlt");
                routine = new Routine { Name = name, Parameters = locals, Result = result };
                routine.Locals.AddRange(locals);
                _routines[name] = routine;
            }
            Expect(";");
            if (Take("forward")) { Expect(";"); return; }

            _current = routine;
            if (routine.Result != PType.None)
                routine.ResultSlot = Declare(routine.Locals, "Result", routine.Result, false, false).Slot;
            while (!Is("begin"))
            {
                if (Take("var")) VarSection(routine.Locals, isGlobal: false);
                else if (Take("const")) ConstSection();
                else throw Fail($"'begin' erwartet, aber '{Current.Text}' gefunden");
            }
            routine.Body = ParseStatement();
            Expect(";");
            _current = null;
        }

        // ── Statements ────────────────────────────────────────────────────────

        private Statement ParseStatement()
        {
            int line = Current.Line;
            var inner = StatementBody();
            return f =>
            {
                f.Runtime.Line = line;
                return inner(f);
            };
        }

        private Statement StatementBody()
        {
            if (Take("begin"))
            {
                var block = StatementList("end");
                Expect("end");
                return block;
            }
            if (Take("if")) return IfStatement();
            if (Take("case")) return CaseStatement();
            if (Take("for")) return ForStatement();
            if (Take("while"))
            {
                var condition = Condition();
                Expect("do");
                var body = LoopBody(ParseStatement);
                return f =>
                {
                    while ((bool)condition.Get(f)!)
                    {
                        f.Runtime.CountLoopStep();
                        var flow = body(f);
                        if (flow == Flow.Break) break;
                        if (flow == Flow.Exit) return flow;
                    }
                    return Flow.Next;
                };
            }
            if (Take("repeat"))
            {
                var body = LoopBody(() => StatementList("until"));
                Expect("until");
                var condition = Condition();
                return f =>
                {
                    do
                    {
                        f.Runtime.CountLoopStep();
                        var flow = body(f);
                        if (flow == Flow.Break) break;
                        if (flow == Flow.Exit) return flow;
                    } while (!(bool)condition.Get(f)!);
                    return Flow.Next;
                };
            }
            if (Take("try")) return TryStatement();
            if (Is("with")) throw Fail("'with' wird nicht unterstützt");
            if (Is(";") || Is("end") || Is("until") || Is("else") || Is("finally") || Is("except"))
                return _ => Flow.Next;

            if (_current is not null && Find(_current.Locals, Current.Text) is null)
            {
                if (Is("exit")) { _pos++; return _ => Flow.Exit; }
                if (Is("break") || Is("continue"))
                {
                    if (_loopDepth == 0) throw Fail($"'{Current.Text}' außerhalb einer Schleife");
                    var flow = Is("break") ? Flow.Break : Flow.Continue;
                    _pos++;
                    return _ => flow;
                }
            }
            return AssignmentOrCall();
        }

        private Statement LoopBody(Func<Statement> parse)
        {
            _loopDepth++;
            var body = parse();
            _loopDepth--;
            return body;
        }

        private Statement StatementList(params ReadOnlySpan<string> ends)
        {
            var list = new List<Statement>();
            while (true)
            {
                while (Take(";")) { }
                foreach (string end in ends)
                    if (Is(end)) return Sequence([.. list]);
                list.Add(ParseStatement());
                bool atEnd = false;
                foreach (string end in ends) atEnd |= Is(end);
                if (!atEnd) Expect(";");
            }
        }

        private static Statement Sequence(Statement[] statements) => f =>
        {
            foreach (var statement in statements)
            {
                var flow = statement(f);
                if (flow != Flow.Next) return flow;
            }
            return Flow.Next;
        };

        private Expr Condition()
        {
            var e = Expression();
            Require(PType.Bool, e);
            return e;
        }

        private Statement IfStatement()
        {
            var condition = Condition();
            Expect("then");
            var then = ParseStatement();
            var otherwise = Take("else") ? ParseStatement() : null;
            return f => (bool)condition.Get(f)! ? then(f) : otherwise?.Invoke(f) ?? Flow.Next;
        }

        private Statement CaseStatement()
        {
            var selector = Expression();
            RequireKind(selector, Kind.Int, Kind.Text, Kind.Bool);
            Expect("of");
            var branches = new List<(Func<Frame, object?, bool> Matches, Statement Body)>();
            Statement? otherwise = null;
            while (!Is("end"))
            {
                if (Take("else"))
                {
                    otherwise = StatementList("end");
                    break;
                }
                var matches = SetItems(selector.Type, ":");
                Expect(":");
                branches.Add((matches, ParseStatement()));
                if (!Take(";") && !Is("else") && !Is("end")) Expect(";");
            }
            Expect("end");
            return f =>
            {
                var value = selector.Get(f);
                foreach (var (matches, body) in branches)
                    if (matches(f, value)) return body(f);
                return otherwise?.Invoke(f) ?? Flow.Next;
            };
        }

        /// <summary>Parses "1, 3..5, 9" up to (not including) the end symbol.</summary>
        private Func<Frame, object?, bool> SetItems(PType type, string end)
        {
            var items = new List<(Expr Low, Expr High)>();
            while (!Is(end))
            {
                var low = Expression();
                Require(type, low);
                var high = low;
                if (Take(".."))
                {
                    high = Expression();
                    Require(type, high);
                }
                items.Add((low, high));
                if (!Take(",")) break;
            }
            return (f, value) => items.Exists(i =>
                Compare(value, i.Low.Get(f)) >= 0 && Compare(value, i.High.Get(f)) <= 0);
        }

        private Statement ForStatement()
        {
            string name = TakeName();
            var variable = VariableExpr(name) ?? throw Fail($"Unbekannter Bezeichner '{name}'");
            RequireKind(variable, Kind.Int);
            Expect(":=");
            var from = Expression();
            Require(variable.Type, from);
            bool down = Take("downto");
            if (!down) Expect("to");
            var to = Expression();
            Require(variable.Type, to);
            Expect("do");
            var body = LoopBody(ParseStatement);
            int step = down ? -1 : 1;
            return f =>
            {
                long first = (long)from.Get(f)!, last = (long)to.Get(f)!;
                for (long i = first; down ? i >= last : i <= last; i += step)
                {
                    f.Runtime.CountLoopStep();
                    variable.Set!(f, i);
                    var flow = body(f);
                    if (flow == Flow.Break) break;
                    if (flow == Flow.Exit) return flow;
                }
                return Flow.Next;
            };
        }

        private Statement TryStatement()
        {
            var body = StatementList("finally", "except");
            bool isFinally = Take("finally");
            if (!isFinally) Expect("except");
            var handler = StatementList("end");
            Expect("end");
            if (isFinally)
                return f =>
                {
                    Flow flow, handlerFlow = Flow.Next;
                    try { flow = body(f); }
                    finally { handlerFlow = handler(f); }
                    return handlerFlow == Flow.Next ? flow : handlerFlow;
                };
            return f =>
            {
                int depth = f.Runtime.Depth;
                try { return body(f); }
                catch (Exception) when (f.Runtime.LoopSteps <= MaxLoopSteps)
                {
                    f.Runtime.Depth = depth;
                    return handler(f);
                }
            };
        }

        private Statement AssignmentOrCall()
        {
            // "FunctionName := value" sets the result
            if (_current is { Result.Kind: not Kind.None } && Is(_current.Name) && _tokens[_pos + 1].Text == ":=")
            {
                _pos++;
                return Assign(VariableExpr("Result")!);
            }
            var target = Postfix(Primary(isStatement: true));
            if (Is(":=")) return Assign(target);
            if (_tokens[_pos - 1].Text == "]" || (target.Set is not null && target.Type != PType.None))
                throw Fail($"':=' erwartet, aber '{Current.Text}' gefunden");
            return f => { target.Get(f); return Flow.Next; };
        }

        private Statement Assign(Expr target)
        {
            if (target.Set is null) throw Fail("Zuweisung ist hier nicht möglich");
            Expect(":=");
            var value = Expression();
            Require(target.Type, value);
            return f => { target.Set(f, target.Type.Store(value.Get(f))); return Flow.Next; };
        }

        // ── Expressions ───────────────────────────────────────────────────────

        private Expr Expression()
        {
            var left = Sum();
            while (true)
            {
                if (Take("in"))
                {
                    Expect("[");
                    var contains = SetItems(left.Type, "]");
                    Expect("]");
                    var value = left;
                    left = new Expr(PType.Bool, f => contains(f, value.Get(f)));
                    continue;
                }
                Func<int, bool>? test =
                    Take("=") ? c => c == 0 : Take("<>") ? c => c != 0 :
                    Take("<=") ? c => c <= 0 : Take(">=") ? c => c >= 0 :
                    Take("<") ? c => c < 0 : Take(">") ? c => c > 0 : null;
                if (test is null) return left;
                var right = Sum();
                if (!left.Type.Accepts(right.Type)) Require(right.Type, left);
                RequireKind(left, Kind.Int, Kind.Float, Kind.Text, Kind.Bool);
                left = Binary(PType.Bool, left, right, (a, b) => test(Compare(a, b)));
            }
        }

        private Expr Sum()
        {
            bool negative = Take("-");
            if (!negative) Take("+");
            var left = Term();
            if (negative)
            {
                RequireKind(left, Kind.Int, Kind.Float);
                left = Negate(left);
            }
            while (true)
            {
                if (Take("+"))
                {
                    var right = Term();
                    if (left.Type.Kind == Kind.Text)
                    {
                        Require(PType.Text, right);
                        left = Binary(PType.Text, left, right, (a, b) => (string)a! + (string)b!);
                    }
                    else left = Arithmetic(left, right, (a, b) => a + b, (a, b) => a + b);
                }
                else if (Take("-")) left = Arithmetic(left, Term(), (a, b) => a - b, (a, b) => a - b);
                else if (Take("or")) left = Logic(left, Term(), stopOn: true, (a, b) => a | b);
                else if (Take("xor"))
                {
                    var right = Term();
                    Require(left.Type, right);
                    RequireKind(left, Kind.Int, Kind.Bool);
                    left = left.Type.Kind == Kind.Bool
                        ? Binary(PType.Bool, left, right, (a, b) => (bool)a! ^ (bool)b!)
                        : Integers(left, right, (a, b) => a ^ b);
                }
                else return left;
            }
        }

        private Expr Term()
        {
            var left = Factor();
            while (true)
            {
                if (Take("*")) left = Arithmetic(left, Factor(), (a, b) => a * b, (a, b) => a * b);
                else if (Take("/"))
                {
                    var right = Factor();
                    RequireKind(left, Kind.Int, Kind.Float);
                    RequireKind(right, Kind.Int, Kind.Float);
                    // Pascal Script truncates if both sides are integers: 10 / 4 = 2
                    left = left.Type.Kind == Kind.Int && right.Type.Kind == Kind.Int
                        ? Integers(left, right, (a, b) => a / b)
                        : Floats(left, right, (a, b) => b == 0 ? throw new DivideByZeroException() : a / b);
                }
                else if (Take("div")) left = Integers(left, Factor(), (a, b) => a / b);
                else if (Take("mod")) left = Integers(left, Factor(), (a, b) => a % b);
                else if (Take("shl")) left = Integers(left, Factor(), (a, b) => a << (int)b);
                // shr fills with zeros, so a negative value counts as 32-bit unsigned
                else if (Take("shr")) left = Integers(left, Factor(), (a, b) => (a is < 0 and >= int.MinValue ? (uint)a : a) >>> (int)b);
                else if (Take("and")) left = Logic(left, Factor(), stopOn: false, (a, b) => a & b);
                else return left;
            }
        }

        private Expr Factor()
        {
            if (Take("not"))
            {
                var e = Factor();
                RequireKind(e, Kind.Int, Kind.Bool);
                var type = e.Type;
                return Unary(e, v => v is bool b ? !b : type.Wrap!(~(long)v!));
            }
            if (Take("-"))
            {
                var e = Factor();
                RequireKind(e, Kind.Int, Kind.Float);
                return Negate(e);
            }
            return Postfix(Primary(isStatement: false));
        }

        private static Expr Negate(Expr e)
        {
            // Smaller types would not hold the negative value
            var type = e.Type.Kind == Kind.Float || e.Type == PType.Int64 || e.Type == PType.Cardinal ? e.Type : PType.Integer;
            return Unary(e, v => v is long l ? type.Wrap!(-l) : (object)-(double)v!) with { Type = type };
        }

        private static Expr Unary(Expr e, Func<object?, object?> apply) =>
            new(e.Type, f => apply(e.Get(f))) { IsConstant = e.IsConstant };

        private static Expr Binary(PType type, Expr left, Expr right, Func<object?, object?, object?> apply) =>
            new(type, f => apply(left.Get(f), right.Get(f))) { IsConstant = left.IsConstant && right.IsConstant };

        /// <summary>Calculates in the type of the left operand, or of the right one if only that is a float.</summary>
        private static Expr Floats(Expr left, Expr right, Func<double, double, double> apply)
        {
            var type = left.Type.Kind == Kind.Float ? left.Type : right.Type;
            return Binary(type, left, right, (a, b) => type.Store(apply(ToDouble(a), ToDouble(b))));
        }

        private Expr Arithmetic(Expr left, Expr right, Func<long, long, long> ints, Func<double, double, double> floats)
        {
            RequireKind(left, Kind.Int, Kind.Float);
            RequireKind(right, Kind.Int, Kind.Float);
            return left.Type.Kind == Kind.Int && right.Type.Kind == Kind.Int
                ? Integers(left, right, ints)
                : Floats(left, right, floats);
        }

        /// <summary>As in Pascal Script, the result has the type of the left operand.</summary>
        private Expr Integers(Expr left, Expr right, Func<long, long, long> apply)
        {
            RequireKind(left, Kind.Int);
            RequireKind(right, Kind.Int);
            var wrap = left.Type.Wrap!;
            return Binary(left.Type, left, right, (a, b) => wrap(apply((long)a!, (long)b!)));
        }

        private Expr Logic(Expr left, Expr right, bool stopOn, Func<long, long, long> bits)
        {
            if (left.Type.Kind != Kind.Bool) return Integers(left, right, bits);
            Require(PType.Bool, right);
            return new Expr(PType.Bool, f => (bool)left.Get(f)! == stopOn ? stopOn : right.Get(f))
                { IsConstant = left.IsConstant && right.IsConstant };
        }

        private static int Compare(object? a, object? b) => (a, b) switch
        {
            (long x, long y)     => x.CompareTo(y),
            (string x, string y) => string.CompareOrdinal(x, y),
            (bool x, bool y)     => x.CompareTo(y),
            _                    => ToDouble(a).CompareTo(ToDouble(b))
        };

        private Expr Primary(bool isStatement)
        {
            var token = Current;
            switch (token.Kind)
            {
                case Tok.Int:
                    _pos++;
                    long number = (long)token.Value!;
                    return Constant(number <= int.MaxValue ? PType.Integer
                        : number <= uint.MaxValue ? PType.Cardinal : PType.Int64, number);
                case Tok.Float: _pos++; return Constant(PType.Float, token.Value);
                case Tok.Text:  _pos++; return Constant(PType.Text, token.Value);
            }
            if (Take("("))
            {
                var e = Expression();
                Expect(")");
                return e with { Set = null };
            }

            string name = TakeName();
            if (VariableExpr(name) is { } variable) return variable;
            if (_constants.TryGetValue(name, out var constant)) return constant;
            if (_routines.TryGetValue(name, out var routine)) return CallRoutine(routine);
            if (_types.TryGetValue(name, out var type)) return CastOrCreate(type);
            if (CallSpecial(name) is { } special) return special;
            if (PascalLibrary.Functions.TryGetValue(name, out var function)) return CallLibrary(name, function);
            _pos--;
            throw Fail($"Unbekannter Bezeichner '{name}'");
        }

        private Expr? VariableExpr(string name)
        {
            var v = (_current is null ? null : Find(_current.Locals, name)) ?? Find(_globals, name);
            if (v is null) return null;
            int slot = v.Slot;
            if (v.IsGlobal)
                return new Expr(v.Type, f => f.Runtime.Globals[slot], (f, value) => f.Runtime.Globals[slot] = value);
            if (v.IsReference)
                return new Expr(v.Type, f => ((Reference)f.Slots[slot]!).Get(),
                                (f, value) => ((Reference)f.Slots[slot]!).Set(value));
            return new Expr(v.Type, f => f.Slots[slot], (f, value) => f.Slots[slot] = value);
        }

        /// <summary>Handles [index] and .member after a value.</summary>
        private Expr Postfix(Expr e)
        {
            while (true)
            {
                if (Take("["))
                {
                    do e = Index(e, Expression()); while (Take(","));
                    Expect("]");
                }
                else if (Is(".") && e.Type.Kind == Kind.StringList)
                {
                    _pos++;
                    e = Member(e, TakeName());
                }
                else return e;
            }
        }

        private Expr Index(Expr e, Expr index)
        {
            var type = e.Type;
            RequireKind(e, Kind.Array, Kind.Text, Kind.StringList);
            if (index.Type.Kind == Kind.Bool && type is { Kind: Kind.Array, Low: 0, High: 1 })
                index = new Expr(PType.Int64, WithOrdinal(index));
            RequireKind(index, Kind.Int);

            if (type.Kind == Kind.StringList)
                return new Expr(PType.Text, f => List(e, f)[(long)index.Get(f)!],
                                (f, v) => List(e, f)[(long)index.Get(f)!] = (string)v!);

            if (type.Kind == Kind.Text)
            {
                static int Position(string s, long i) => i >= 1 && i <= s.Length ? (int)i - 1
                    : throw new PascalScriptException($"Zeichen {i} liegt außerhalb des Textes (Länge {s.Length})");
                return new Expr(PType.Text,
                    f => { var s = (string)e.Get(f)!; return s[Position(s, (long)index.Get(f)!)].ToString(); },
                    e.Set is null ? null : (f, v) =>
                    {
                        var s = (string)e.Get(f)!;
                        int at = Position(s, (long)index.Get(f)!);
                        e.Set(f, s[..at] + (string)v! + s[(at + 1)..]);
                    });
            }

            long low = type.Low;
            long Offset(Array array, long i) => i >= low && i - low < array.Length ? i - low
                : throw new PascalScriptException($"Index {i} liegt außerhalb von [{low}..{low + array.Length - 1}]");
            if (type.Element == PType.Byte)
                return new Expr(PType.Byte,
                    f => { var a = (byte[])e.Get(f)!; return (long)a[Offset(a, (long)index.Get(f)!)]; },
                    (f, v) => { var a = (byte[])e.Get(f)!; a[Offset(a, (long)index.Get(f)!)] = (byte)(long)v!; });
            return new Expr(type.Element!,
                f => { var a = (object?[])e.Get(f)!; return a[Offset(a, (long)index.Get(f)!)]; },
                (f, v) => { var a = (object?[])e.Get(f)!; a[Offset(a, (long)index.Get(f)!)] = v; });
        }

        private static Func<Frame, object?> WithOrdinal(Expr e) => f => e.Get(f) switch
        {
            bool b   => b ? 1L : 0L,
            string s => s.Length > 0 ? s[0] : 0L,
            var v    => v
        };

        // ── Calls ─────────────────────────────────────────────────────────────

        private List<Expr> Arguments()
        {
            var arguments = new List<Expr>();
            if (!Take("(")) return arguments;
            while (!Is(")"))
            {
                arguments.Add(Expression());
                if (!Take(",")) break;
            }
            Expect(")");
            return arguments;
        }

        private void RequireCount(string name, int actual, int min, int max)
        {
            if (actual < min || actual > max) throw Fail($"Falsche Anzahl Parameter für {name}");
        }

        private Expr CallRoutine(Routine routine)
        {
            var arguments = Arguments();
            RequireCount(routine.Name, arguments.Count, routine.Parameters.Count, routine.Parameters.Count);
            var getters = new Func<Frame, object?>[arguments.Count];
            for (int i = 0; i < getters.Length; i++)
            {
                var argument = arguments[i];
                var parameter = routine.Parameters[i];
                if (parameter.IsReference)
                {
                    if (argument.Set is null) throw Fail($"Für {parameter.Name} ist eine Variable nötig");
                    if (argument.Type != parameter.Type)
                        throw Fail($"Typ {parameter.Type.Name} erwartet, aber {argument.Type.Name} gefunden");
                    getters[i] = f => new Reference(() => argument.Get(f), v => argument.Set(f, v));
                }
                else
                {
                    Require(parameter.Type, argument);
                    getters[i] = argument.Get;
                }
            }
            return new Expr(routine.Result, f =>
            {
                var values = new object?[getters.Length];
                for (int i = 0; i < values.Length; i++) values[i] = getters[i](f);
                int line = f.Runtime.Line;
                var result = routine.Call(f.Runtime, values);
                f.Runtime.Line = line;
                return result;
            });
        }

        private Expr CallLibrary(string name, PascalLibrary.Function function)
        {
            var arguments = Arguments();
            RequireCount(name, arguments.Count, function.Required, function.Parameters.Length);
            for (int i = 0; i < arguments.Count; i++) Require(function.Parameters[i], arguments[i]);
            var types = function.Parameters;
            return new Expr(function.Result, f =>
            {
                var values = new object?[arguments.Count];
                for (int i = 0; i < values.Length; i++)
                {
                    var value = arguments[i].Get(f);
                    values[i] = types[i].Kind == Kind.Float ? ToDouble(value) : value;
                }
                return function.Run(values);
            });
        }

        private Expr CastOrCreate(PType type)
        {
            if (type.Kind == Kind.StringList)
            {
                Expect(".");
                Expect("Create");
                RequireCount("Create", Arguments().Count, 0, 0);
                return new Expr(type, _ => new ScriptStringList());
            }
            Expect("(");
            var e = Expression();
            Expect(")");
            switch (type.Kind)
            {
                case Kind.Int when e.Type.Kind is Kind.Int or Kind.Bool or Kind.Text:
                    var ordinal = WithOrdinal(e);
                    return new Expr(type, f => type.Wrap!((long)ordinal(f)!));
                case Kind.Text when e.Type.Kind == Kind.Int:
                    return new Expr(type, f => ((char)(long)e.Get(f)!).ToString());
                case Kind.Bool when e.Type.Kind == Kind.Int:
                    return new Expr(type, f => (long)e.Get(f)! != 0);
                default:
                    Require(type, e);
                    return new Expr(type, f => type.Store(e.Get(f)));
            }
        }

        /// <summary>Functions that change a variable or accept several types.</summary>
        private Expr? CallSpecial(string name)
        {
            string key = name.ToLowerInvariant();
            if (key is "setarraylength") key = "setlength";
            if (key is "getarraylength") key = "length";
            if (key is "decodedate" or "decodetime") return DecodeDateOrTime(name, key == "decodedate");
            if (key is not ("length" or "high" or "low" or "setlength" or "inc" or "dec" or "delete" or "insert"
                            or "ord" or "chr" or "pred" or "succ" or "abs" or "sqr"))
                return null;

            var a = Arguments();
            int max = key is "delete" or "insert" ? 3 : key is "inc" or "dec" or "setlength" ? 2 : 1;
            int min = key is "inc" or "dec" ? 1 : max;
            RequireCount(name, a.Count, min, max);

            var target = key == "insert" ? a[1] : a[0];
            if (key is "setlength" or "inc" or "dec" or "delete" or "insert" && target.Set is null)
                throw Fail($"Für {name} ist eine Variable nötig");

            switch (key)
            {
                case "length":
                    RequireKind(target, Kind.Array, Kind.Text);
                    return new Expr(PType.Integer, f => target.Get(f) is Array x ? (long)x.Length : ((string)target.Get(f)!).Length);
                case "high":
                    RequireKind(target, Kind.Array);
                    return new Expr(PType.Integer, f => target.Type.Low + ((Array)target.Get(f)!).Length - 1);
                case "low":
                    RequireKind(target, Kind.Array);
                    return new Expr(PType.Integer, _ => target.Type.Low);
                case "ord":
                    RequireKind(target, Kind.Text, Kind.Bool, Kind.Int);
                    return new Expr(PType.Integer, WithOrdinal(target));
                case "chr":
                    RequireKind(target, Kind.Int);
                    return new Expr(PType.Text, f => ((char)(long)target.Get(f)!).ToString());
                case "pred":
                case "succ":
                    RequireKind(target, Kind.Int);
                    int step = key == "succ" ? 1 : -1;
                    return new Expr(target.Type, f => (long)target.Get(f)! + step);
                case "abs":
                    RequireKind(target, Kind.Int, Kind.Float);
                    return Unary(target, v => v is long l ? (object)Math.Abs(l) : Math.Abs((double)v!));
                case "sqr":
                    RequireKind(target, Kind.Int, Kind.Float);
                    return Unary(target, v => v is long l ? (object)(l * l) : (double)v! * (double)v!);
                case "inc":
                case "dec":
                    RequireKind(target, Kind.Int);
                    if (a.Count > 1) RequireKind(a[1], Kind.Int);
                    int sign = key == "inc" ? 1 : -1;
                    return Procedure(f =>
                    {
                        long by = a.Count > 1 ? (long)a[1].Get(f)! : 1;
                        target.Set!(f, target.Type.Store((long)target.Get(f)! + sign * by));
                    });
                case "setlength":
                    RequireKind(a[1], Kind.Int);
                    if (target.Type.Kind == Kind.Text)
                        return Procedure(f =>
                        {
                            var s = (string)target.Get(f)!;
                            int length = (int)Math.Clamp((long)a[1].Get(f)!, 0, 10_000_000);
                            target.Set!(f, length <= s.Length ? s[..length] : s.PadRight(length, '\0'));
                        });
                    if (target.Type is not { Kind: Kind.Array, IsDynamic: true }) throw Fail("SetLength ist hier nicht möglich");
                    return Procedure(f =>
                    {
                        var old = (Array)target.Get(f)!;
                        var resized = target.Type.NewArray((long)a[1].Get(f)!);
                        Array.Copy(old, resized, Math.Min(old.Length, resized.Length));
                        target.Set!(f, resized);
                    });
                case "delete":
                    Require(PType.Text, target);
                    RequireKind(a[1], Kind.Int);
                    RequireKind(a[2], Kind.Int);
                    return Procedure(f =>
                    {
                        var s = (string)target.Get(f)!;
                        long start = (long)a[1].Get(f)! - 1, count = (long)a[2].Get(f)!;
                        if (start < 0 || start >= s.Length || count <= 0) return;
                        target.Set!(f, s.Remove((int)start, (int)Math.Min(count, s.Length - start)));
                    });
                default: // insert
                    Require(PType.Text, a[0]);
                    Require(PType.Text, target);
                    RequireKind(a[2], Kind.Int);
                    return Procedure(f =>
                    {
                        var s = (string)target.Get(f)!;
                        int at = (int)Math.Clamp((long)a[2].Get(f)! - 1, 0, s.Length);
                        target.Set!(f, s.Insert(at, (string)a[0].Get(f)!));
                    });
            }
        }

        private Expr DecodeDateOrTime(string name, bool isDate)
        {
            var a = Arguments();
            int count = isDate ? 4 : 5;
            RequireCount(name, a.Count, count, count);
            Require(PType.Float, a[0]);
            foreach (var part in a[1..])
            {
                RequireKind(part, Kind.Int);
                if (part.Set is null) throw Fail($"Für {name} sind Variablen nötig");
            }
            return Procedure(f =>
            {
                var d = DateTime.FromOADate(ToDouble(a[0].Get(f)));
                long[] parts = isDate ? [d.Year, d.Month, d.Day] : [d.Hour, d.Minute, d.Second, d.Millisecond];
                for (int i = 0; i < parts.Length; i++) a[i + 1].Set!(f, a[i + 1].Type.Store(parts[i]));
            });
        }

        private static Expr Procedure(Action<Frame> run) => new(PType.None, f => { run(f); return null; });

        // ── TStringList ───────────────────────────────────────────────────────

        private static ScriptStringList List(Expr e, Frame f) =>
            (ScriptStringList?)e.Get(f) ?? throw new PascalScriptException("TStringList wurde nicht erzeugt (Create fehlt)");

        private Expr Member(Expr list, string member)
        {
            Expr Text(Func<ScriptStringList, string> get, Action<ScriptStringList, string> set) =>
                new(PType.Text, f => get(List(list, f)), (f, v) => set(List(list, f), (string)v!));

            switch (member.ToLowerInvariant())
            {
                case "count":         return new Expr(PType.Integer, f => (long)List(list, f).Count);
                case "strings":       return list with { Set = null };
                case "text":          return Text(l => l.Text, (l, v) => l.Text = v);
                case "commatext":     return Text(l => l.GetDelimited(','), (l, v) => l.SetDelimited(v, ','));
                case "delimitedtext": return Text(l => l.GetDelimited(l.Delimiter), (l, v) => l.SetDelimited(v, l.Delimiter));
                case "delimiter":     return Text(l => l.Delimiter.ToString(), (l, v) => l.Delimiter = v.Length > 0 ? v[0] : '\0');
                case "free":
                    RequireCount(member, Arguments().Count, 0, 0);
                    return Procedure(_ => { });
                case "clear":
                    RequireCount(member, Arguments().Count, 0, 0);
                    return Procedure(f => List(list, f).Clear());
                case "add":
                {
                    var a = ListArguments(member, PType.Text);
                    return new Expr(PType.Integer, f => List(list, f).Add((string)a[0].Get(f)!));
                }
                case "indexof":
                {
                    var a = ListArguments(member, PType.Text);
                    return new Expr(PType.Integer, f => List(list, f).IndexOf((string)a[0].Get(f)!));
                }
                case "delete":
                {
                    var a = ListArguments(member, PType.Int64);
                    return Procedure(f => List(list, f).Delete((long)a[0].Get(f)!));
                }
                case "insert":
                {
                    var a = ListArguments(member, PType.Int64, PType.Text);
                    return Procedure(f => List(list, f).Insert((long)a[0].Get(f)!, (string)a[1].Get(f)!));
                }
                default:
                    _pos--;
                    throw Fail($"TStringList.{member} wird nicht unterstützt");
            }
        }

        private List<Expr> ListArguments(string member, params PType[] types)
        {
            var arguments = Arguments();
            RequireCount(member, arguments.Count, types.Length, types.Length);
            for (int i = 0; i < types.Length; i++) Require(types[i], arguments[i]);
            return arguments;
        }
    }
}
