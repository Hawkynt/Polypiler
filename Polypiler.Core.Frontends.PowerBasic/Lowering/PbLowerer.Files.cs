using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The files: the statements of <c>OPEN</c> to <c>NAME</c> and the functions of <c>EOF</c> to <c>CVD</c>,
/// each a call of a helper of <see cref="PbFileHelpers"/>, and the operations of the host those name. A
/// program that opens a file closes them all where it ends, at <c>END</c> and at the end of its main
/// program, as PowerBASIC's runtime closes them.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>Whether the program opens a file, so that <c>END</c> and the end of the main program close them all.</summary>
  private bool _usesFiles;

  /// <summary>The arrays of the helpers' file table, by name and suffix.</summary>
  private readonly Dictionary<string, PbArray> _fileTable = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The functions that reach the host's files, by name, made on their first use.</summary>
  private readonly Dictionary<string, IrFunction> _hostFunctions = new(StringComparer.Ordinal);

  /// <summary>The error number of the host operation that failed last, 0 when it did not; set by the host functions, read and cleared by the helpers.</summary>
  private PbSlot IoStatus => this._ioStatus ??= this.NewGlobal("PlyIoStatus", PbType.Long, Int32(0));

  private PbSlot? _ioStatus;

  /// <summary>The position of a <c>GET</c> or <c>PUT</c> that names none: the file stays where it is (PlyRecord).</summary>
  private static PbValue NoPosition() => new(Int32(int.MinValue), PbType.Long);

  /// <summary>An array of the file table: a slot for each file number and for the two of the keyboard.</summary>
  private PbArray FileTable(string name, string suffix) {
    var key = name + suffix;
    if (this._fileTable.TryGetValue(key, out var array))
      return array;
    var element = PbType.OfSuffix(suffix)!;
    // the string manager's 256 handles (PLYTH...), or the files: 0 is standard input, 1 to 15 the program's
    // files, 16 the line a keyboard INPUT reads (PlyKeyLine)
    var size = name.StartsWith("PLYTH", StringComparison.Ordinal) ? 256 : 17;
    var global = new IrGlobal(this.ModuleName(name), IrType.Array(element.Ir), this.NewStorage(element, Int32(size)));
    this._globals.Add(global);
    array = new PbArray(new PbSlot(element, null, global), element, 1, [(Int32(0), Int32(size - 1))], null);
    this._fileTable[key] = array;
    return array;
  }

  /// <summary>Whether a statement opens a file.</summary>
  private static bool OpensFiles(IReadOnlyList<PbStatement> statements)
    => statements.SelectMany(statement => statement is PbProcedure procedure ? Walk(procedure.Body) : Walk([statement])).Any(statement => statement is PbOpen);

  /// <summary>The statements that close every file, where the program ends: none for a program that opens none.</summary>
  private List<IrStmt> CloseAll() => this._usesFiles ? [new IrExprStmt(this.CallHelper("PlyCloseAll").Expr)] : [];

  #region Statements

  /// <summary>A statement of the files.</summary>
  private void FileStatement(PbStatement statement, List<IrStmt> into) {
    switch (statement) {
      case PbOpen open:
        this.Helper(into, "PlyOpen", this.FileNumber(open.Number), this.String(open.Path), new(Int32((int)open.Mode), PbType.Long),
          open.Length is { } length ? new(this.Index(length), PbType.Long) : new(Int32(0), PbType.Long));
        return;
      case PbClose { Numbers.Count: 0 }:
        this.Helper(into, "PlyCloseAll");
        return;
      case PbClose close:
        foreach (var number in close.Numbers)
          this.Helper(into, "PlyClose", this.FileNumber(number));
        return;
      case PbWrite write:
        this.Write(write, into);
        return;
      case PbInputFile input:
        // the console's INPUT prompts once: its prompt, with PowerBASIC's question mark after a semicolon or without a prompt
        var named = input.File is null ? input.Line ? "LINE INPUT" : "INPUT" : input.Line ? "LINE INPUT #" : "INPUT #";
        if (input.File is null && (input.Prompt ?? "") + ((input.Prompt is null && !input.Line) || input.Question ? "? " : "") is { Length: > 0 } prompt)
          this.Print(new PbPrint([new PbPrintValue(new PbString(prompt, input.At)), new PbPrintSeparator(false)], input.At), into);
        // INPUT of the keyboard reads one line and takes its variables from it (#4107)
        var keys = input.File is null && !input.Line;
        if (keys)
          this.Helper(into, "PlyKeyLine");
        foreach (var target in input.Targets) {
          var place = this.Target(target);
          if (place.Fields is not null)
            throw this.Unresolved(target.At, $"{named} reads no record");
          // standard input is the file 0 of the helpers, the line of a keyboard INPUT the file 16
          var file = input.File is not null ? this.FileNumber(input.File) : new PbValue(Int32(keys ? 16 : 0), PbType.Long);
          PbValue value;
          if (place.Type.IsString) {
            // A line or a field past the longest string is error 15, read but not stored (#3993).
            value = this.Limited(this.CallHelper("PlyFField", file, new(Int32(input.Line ? 1 : 0), PbType.Long)).Expr);
          } else if (input.Line) {
            throw this.Unresolved(target.At, $"type mismatch: {named} reads a string");
          } else {
            // A number is converted as a C cast converts it: truncated.
            var read = this.CallHelper("PlyFNumber", file);
            value = place.Type.IsInteger ? new(Intrinsic(IrIntrinsicOp.Truncate, IrType.F64, read.Expr), PbType.Double) : read;
          }

          this.Store(place, value, input.At, into);
        }

        return;
      case PbRecordIo record:
        this.RecordIo(record, into);
        return;
      case PbGetBytes get: {
        var place = this.Target(get.Target);
        if (!place.Type.IsString || place.Fields is not null)
          throw this.Unresolved(get.Target.At, "type mismatch: GET$ reads into a string");
        // GET$ past the longest string is error 15 before the variable is stored (#3993).
        this.Store(place, this.Limited(this.CallHelper("PlyBytes", this.FileNumber(get.File), new(this.Index(get.Count), PbType.Long)).Expr), get.At, into);
        return;
      }

      case PbPutBytes put:
        this.Helper(into, "PlyPut", this.FileNumber(put.File), NoPosition(), this.String(put.Value));
        return;
      case PbSeek seek:
        this.Helper(into, "PlySeek", this.FileNumber(seek.File), new(this.Index(seek.Position), PbType.Long));
        return;
      case PbSetEof end:
        this.Helper(into, "PlySetEof", this.FileNumber(end.File));
        return;
      case PbKill kill:
        this.Helper(into, "PlyKill", this.String(kill.Path));
        return;
      default:
        var rename = (PbRename)statement;
        this.Helper(into, "PlyName", this.String(rename.From), this.String(rename.To));
        return;
    }
  }

  /// <summary>A call of a helper as a statement, after the statements its arguments need.</summary>
  private void Helper(List<IrStmt> into, string name, params PbValue[] arguments) {
    var call = this.CallHelper(name, arguments);
    into.AddRange(this.TakePending());
    into.Add(new IrExprStmt(call.Expr));
  }

  private PbValue FileNumber(PbExpr number) => new(this.Index(number), PbType.Long);

  private PbValue String(PbExpr expression) => this.Text(expression);

  /// <summary><c>WRITE</c>: a string in quotes, a number as it is without blanks - a real at fifteen digits, whatever its type - with commas between, and the end of the line.</summary>
  private void Write(PbWrite write, List<IrStmt> into) {
    var pieces = new List<IrExpr>();
    foreach (var item in write.Items) {
      if (pieces.Count > 0)
        pieces.Add(new IrStrConst(","));
      var value = this.Expression(item);
      if (value.Type.IsString) {
        pieces.Add(Concat(Concat(new IrStrConst("\""), value.Expr), new IrStrConst("\"")));
        continue;
      }

      var text = value.Type.IsInteger && (value.Type.Kind != PbKind.Quad || this.ExactText) ? this.NumberText(value) : this.CallHelper("PlyStrDouble", value);
      pieces.Add(this.CallHelper("PlyLtrim", text).Expr);
    }

    // a file's line ends in a carriage return and a line feed, as PowerBASIC 3.50 writes it (#4080)
    pieces.Add(new IrStrConst(write.File is null ? "\n" : FileLineEnd));
    var line = new PbValue(pieces.Aggregate(Concat), PbType.String);
    if (write.File is { } file) {
      this.Helper(into, "PlyFOut", this.FileNumber(file), line);
      return;
    }

    if (this._tracksColumn) {
      this.Helper(into, "PlyOut", line);
      into.Add(this.Column.Store(Int32(0)));
      return;
    }

    into.AddRange(this.TakePending());
    into.Add(new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, line.Expr)));
  }

  /// <summary><c>GET</c> and <c>PUT</c> of a variable: its bytes as PowerBASIC lays it out in memory, a record field by field.</summary>
  private void RecordIo(PbRecordIo io, List<IrStmt> into) {
    var file = this.FileNumber(io.File);
    var record = io.Record is { } number ? new PbValue(this.Index(number), PbType.Long) : NoPosition();
    if (io.Variable is null) {
      this.FieldIo(io, file, record, into);
      return;
    }

    var place = this.Target(io.Variable);
    var leaves = Leaves(place).ToList();
    // An EXT is ten bytes of the 8087's format, which no type of the IR holds; PowerBASIC writes a FIX and a
    // BCD as packed decimal digits, which PB-Compiler's build does not either.
    if (leaves.Any(leaf => leaf.Type.Kind is PbKind.Ext or PbKind.Fix or PbKind.Bcd))
      throw this.Unsupported(io.At, "GET or PUT of an EXT, a FIX or a BCD");
    if (io.Put) {
      var bytes = leaves.Select(leaf => this.Bytes(leaf)).Aggregate(Concat);
      this.Helper(into, "PlyPut", file, record, new(bytes, PbType.String));
      return;
    }

    // A string of its own is read as long as it is; a record, a fixed string and a number as long as their type.
    var size = place.Fields is null && place.Type.Kind == PbKind.String
      ? (IrExpr)Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, place.Load())
      : Int32(leaves.Sum(leaf => SizeOfStored(leaf.Type)));
    var read = this.CallHelper("PlyGet", file, record, new(size, PbType.Long));
    var buffer = this._scope.Temporary(IrType.String);
    into.AddRange(this.TakePending());
    into.Add(new IrAssign(buffer, read.Expr));
    var offset = 0;
    foreach (var leaf in leaves) {
      var value = this.FromBytes(new IrLocalRef(buffer), offset, leaf.Type);
      this.Store(leaf, value, io.At, into);
      offset += SizeOfStored(leaf.Type);
    }
  }

  /// <summary>The bytes a value of a type takes in a record.</summary>
  private static int SizeOfStored(PbType type) => type.IsSized ? type.Length : SizeOf(type);

  /// <summary>The bytes of a value as a record holds them, as a string of one character per byte.</summary>
  private IrExpr Bytes(PbPlace leaf) => this.Bytes(new PbValue(leaf.Load(), leaf.Type));

  /// <summary>The bytes of a value of its type as a record holds them.</summary>
  private IrExpr Bytes(PbValue value) {
    return value.Type.Kind switch {
      PbKind.String or PbKind.Fixed => value.Expr,
      PbKind.Asciiz => this.CallHelper("PlyFixNul", value, new(Int32(value.Type.Length), PbType.Long)).Expr,
      PbKind.Single => this.CallHelper("PlyMk", new(new IrConvert(IrType.I64, Intrinsic(IrIntrinsicOp.FloatBits, IrType.I32, value.Expr)), PbType.Quad), new(Int32(4), PbType.Long)).Expr,
      PbKind.Double => this.CallHelper("PlyMk", new(Intrinsic(IrIntrinsicOp.FloatBits, IrType.I64, value.Expr), PbType.Quad), new(Int32(8), PbType.Long)).Expr,
      PbKind.Fix => this.CallHelper("PlyMk", value with { Type = PbType.Quad }, new(Int32(8), PbType.Long)).Expr,
      _ => this.CallHelper("PlyMk", value, new(Int32(SizeOf(value.Type)), PbType.Long)).Expr
    };
  }

  /// <summary>The value of a type whose bytes stand at an offset of a string.</summary>
  private PbValue FromBytes(IrExpr bytes, int offset, PbType type) {
    var text = new PbValue(bytes, PbType.String);
    PbValue Integer(int size, bool signed) => this.CallHelper("PlyCv", text, new(Int32(offset), PbType.Long), new(Int32(size), PbType.Long), new(Int32(signed ? -1 : 0), PbType.Long));
    return type.Kind switch {
      PbKind.String => text,
      PbKind.Fixed => new(Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, bytes, Int32(offset), Int32(type.Length)), type),
      // PB-Compiler's build reads all n bytes of a field that holds no NUL
      PbKind.Asciiz => new(this.CallHelper("PlyAsciiz", new(Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, bytes, Int32(offset), Int32(type.Length)), PbType.String), new(Int32(type.Length + 1), PbType.Long)).Expr, type),
      PbKind.Byte => Integer(1, false),
      PbKind.Integer => Integer(2, true),
      PbKind.Word => Integer(2, false),
      PbKind.Long => Integer(4, true),
      PbKind.Dword => Integer(4, false),
      PbKind.Quad => this.CallHelper("PlyCvq", text, new(Int32(offset), PbType.Long)),
      PbKind.Fix => this.CallHelper("PlyCvq", text, new(Int32(offset), PbType.Long)) with { Type = PbType.Fix },
      PbKind.Single => new(Intrinsic(IrIntrinsicOp.BitsFloat, IrType.F32, new IrConvert(IrType.I32, Integer(4, true).Expr)), PbType.Single),
      _ => new(Intrinsic(IrIntrinsicOp.BitsFloat, IrType.F64, this.CallHelper("PlyCvq", text, new(Int32(offset), PbType.Long)).Expr), PbType.Double)
    };
  }

  #endregion

  #region Functions

  /// <summary>A built-in function of the files, or <see langword="null"/> for a name that is none.</summary>
  private PbValue? FileFunction(string full, IReadOnlyList<PbExpr> arguments, PbAt at) {
    void Arity(params int[] counts) {
      if (!counts.Contains(arguments.Count))
        throw this.Unresolved(at, $"{full} takes {string.Join(" or ", counts)} argument(s), not {arguments.Count}");
    }

    PbValue Number(PbType type) {
      Arity(1);
      var value = this.Expression(arguments[0]);
      return value.Type.IsNumeric ? new(this.Converted(value, type, at), type) : throw this.Unresolved(arguments[0].At, $"type mismatch: {full} takes a number, not a {value.Type}");
    }

    PbValue Mk(PbType type) => this.CallHelper("PlyMk", Number(type), new(Int32(SizeOf(type)), PbType.Long));
    // CVI(s, n) and the rest read from byte n, a position before the string being its first.
    PbValue Bytes() {
      Arity(1, 2);
      return this.Text(arguments[0]);
    }

    PbValue Zero() => arguments.Count == 2 ? this.CallHelper("PlyOffset", new PbValue(this.Index(arguments[1]), PbType.Long)) : new(Int32(0), PbType.Long);
    PbValue Cv(PbType type, bool signed) => new(this.Converted(this.CallHelper("PlyCv", Bytes(), Zero(), new(Int32(SizeOf(type)), PbType.Long), new(Int32(signed ? -1 : 0), PbType.Long)), type, at), type);
    switch (full) {
      case "EOF":
        Arity(1);
        return this.CallHelper("PlyEof", this.FileNumber(arguments[0]));
      case "LOF":
        Arity(1);
        return this.CallHelper("PlyLof", this.FileNumber(arguments[0]));
      case "LOC":
        Arity(1);
        return this.CallHelper("PlyLoc", this.FileNumber(arguments[0]));
      case "SEEK":
        Arity(1);
        return this.CallHelper("PlySeekAt", this.FileNumber(arguments[0]));
      case "FREEFILE":
        Arity(0);
        return this.CallHelper("PlyFreeFile");
      case "INPUT$" when arguments.Count == 2:
        return this.CallHelper("PlyFInput", this.FileNumber(arguments[1]), new(this.Index(arguments[0]), PbType.Long), new(Int32(this._stringLimit), PbType.Long));
      case "INPUT$":
        Arity(1);
        return this.CallHelper("PlyKeys", new PbValue(this.Index(arguments[0]), PbType.Long));
      case "INKEY$":
        Arity(0);
        return this.CallHelper("PlyKeys", new PbValue(Int32(1), PbType.Long));
      case "MKI$":
        return Mk(PbType.Integer);
      case "MKL$":
        return Mk(PbType.Long);
      case "MKQ$":
        return Mk(PbType.Quad);
      case "MKBYT$":
        return Mk(PbType.Byte);
      case "MKWRD$":
        return Mk(PbType.Word);
      case "MKDWD$":
        return Mk(PbType.Dword);
      case "MKS$":
        return this.CallHelper("PlyMk", new(new IrConvert(IrType.I64, Intrinsic(IrIntrinsicOp.FloatBits, IrType.I32, Number(PbType.Single).Expr)), PbType.Quad), new(Int32(4), PbType.Long));
      case "MKD$":
        return this.CallHelper("PlyMk", new(Intrinsic(IrIntrinsicOp.FloatBits, IrType.I64, Number(PbType.Double).Expr), PbType.Quad), new(Int32(8), PbType.Long));
      case "MKE$":
        // the ten bytes of the x87 extended real the double widens to exactly (#4088)
        return this.CallHelper("PlyMkE", new PbValue(Intrinsic(IrIntrinsicOp.FloatBits, IrType.I64, Number(PbType.Double).Expr), PbType.Quad));
      case "CVI":
        return Cv(PbType.Integer, true);
      case "CVL":
        return Cv(PbType.Long, true);
      case "CVBYT":
        return Cv(PbType.Byte, false);
      case "CVWRD":
        return Cv(PbType.Word, false);
      case "CVDWD":
        return Cv(PbType.Dword, false);
      case "CVQ":
        return this.CallHelper("PlyCvq", Bytes(), Zero());
      case "CVS":
        return new(Intrinsic(IrIntrinsicOp.BitsFloat, IrType.F32, new IrConvert(IrType.I32, this.CallHelper("PlyCv", Bytes(), Zero(), new(Int32(4), PbType.Long), new(Int32(-1), PbType.Long)).Expr)), PbType.Single);
      case "CVD":
        return new(Intrinsic(IrIntrinsicOp.BitsFloat, IrType.F64, this.CallHelper("PlyCvq", Bytes(), Zero()).Expr), PbType.Double);
      case "CVE":
        return new(Intrinsic(IrIntrinsicOp.BitsFloat, IrType.F64, this.CallHelper("PlyCvE", Bytes(), Zero()).Expr), PbType.Double);
      default:
        return null;
    }
  }

  /// <summary>The names of <see cref="FileFunction"/>.</summary>
  private static readonly HashSet<string> _fileFunctions = new(StringComparer.OrdinalIgnoreCase) {
    "EOF", "LOF", "LOC", "SEEK", "FREEFILE", "INPUT$", "INKEY$", "MKI$", "MKL$", "MKQ$", "MKBYT$", "MKWRD$", "MKDWD$", "MKS$", "MKD$", "MKE$", "CVI", "CVL",
    "CVBYT", "CVWRD", "CVDWD", "CVQ", "CVS", "CVD", "CVE"
  };

  #endregion

  #region The host

  /// <summary>An operation of the host's files as the helpers name it, or <see langword="null"/>.</summary>
  private PbValue? FilePrimitive(string name, IReadOnlyList<PbExpr> arguments) {
    IrExpr Argument(int index) => this.Expression(arguments[index]).Expr;
    return name switch {
      "PLYEXISTS" => new(new IrConditional(IrHost.Of(IrHostOp.Exists, Argument(0)), Int32(-1), Int32(0)), PbType.Long),
      "PLYLOAD$" => new(new IrCall(this.HostFunction("PlyHostLoad"), IrType.String, [Argument(0)]), PbType.String),
      "PLYINPUT$" => new(IrHost.Of(IrHostOp.Read, IrHost.Of(IrHostOp.Input)), PbType.String),
      "PLYPROGRAM$" => new(IrHost.Of(IrHostOp.Program), PbType.String),
      "PLYREPLACE$" => new(Intrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, Argument(0), Argument(1), Argument(2)), PbType.String),
      "PLYLAST" => new(Intrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, Argument(0), Argument(1)), PbType.Long),
      _ => null
    };
  }

  /// <summary>A statement of the host as the helpers name it, or <see langword="false"/>.</summary>
  private bool HostStatement(PbCallStatement call, List<IrStmt> into) {
    IrExpr Argument(int index) => this.Expression(call.Arguments[index]).Expr;
    switch (call.Name.ToUpperInvariant()) {
      case "PLYSAVE" or "PLYAPPEND":
        into.Add(new IrExprStmt(new IrCall(this.HostFunction("PlyHostSave"), IrType.Void, [Argument(0), Argument(1), Truth(call.Name.Equals("PLYAPPEND", StringComparison.OrdinalIgnoreCase))])));
        return true;
      case "PLYREMOVE":
        into.Add(new IrExprStmt(new IrCall(this.HostFunction("PlyHostRemove"), IrType.Void, [Argument(0)])));
        return true;
      case "PLYSLEEP":
        into.Add(new IrExprStmt(IrHost.Of(IrHostOp.Sleep, this.Converted(this.Expression(call.Arguments[0]), PbType.Quad, call.At))));
        return true;
      case "PLYMAKEDIR" or "PLYREMOVEDIR":
        into.Add(new IrExprStmt(new IrCall(this.HostFunction(call.Name.Equals("PLYMAKEDIR", StringComparison.OrdinalIgnoreCase) ? "PlyHostMkdir" : "PlyHostRmdir"), IrType.Void, [Argument(0)])));
        return true;
      case "PLYEXIT":
        into.Add(new IrExprStmt(IrHost.Of(IrHostOp.Exit, this.Index(call.Arguments[0]))));
        return true;
      default:
        return false;
    }
  }

  /// <summary>The name of a function of the host, made on its first use.</summary>
  private string HostFunction(string wanted) {
    if (this._hostFunctions.TryGetValue(wanted, out var made))
      return made.Name;
    var name = this.ModuleName(wanted);
    var function = wanted switch {
      "PlyHostLoad" => this.HostLoad(name),
      "PlyHostSave" => this.HostSave(name),
      "PlyHostMkdir" => this.HostRemove(name, IrHostOp.MakeDirectory),
      "PlyHostRmdir" => this.HostRemove(name, IrHostOp.RemoveDirectory),
      _ => this.HostRemove(name, IrHostOp.Remove)
    };
    this._hostFunctions[wanted] = function;
    return name;
  }

  /// <summary>How a file is read and written: as text of one character per byte, with nothing translated.</summary>
  private static readonly IrFileOpen _read = IrFileOpen.Text(IrHostMode.Read, IrTextEncoding.Latin1, IrNewline.Untranslated);

  private static IrFileOpen Writing(bool append) => IrFileOpen.Text(append ? IrHostMode.Append : IrHostMode.Write, IrTextEncoding.Latin1, IrNewline.Untranslated);

  /// <summary><c>PlyHostLoad(path)</c>: the whole file, or an empty string and the error in <see cref="IoStatus"/>.</summary>
  private IrFunction HostLoad(string name) {
    var path = new IrLocal("path", IrType.String);
    var file = new IrLocal("file", IrHostFiles.TextFileType);
    var text = new IrLocal("text", IrType.String);
    var error = new IrLocal("error", IrType.Object(IrExceptionClass.IoError));
    return new IrFunction(name, false, IrType.String, [path], [file, text, error], new IrBlock([
      new IrTry(new IrBlock([
        new IrDeclare(file, IrHost.Open(new IrLocalRef(path), _read)),
        new IrDeclare(text, IrHost.Of(IrHostOp.Read, new IrLocalRef(file))),
        new IrExprStmt(IrHost.Of(IrHostOp.Close, new IrLocalRef(file))),
        new IrReturn(new IrLocalRef(text))
      ]), [this.Failed(error)], null),
      new IrReturn(new IrStrConst(""))
    ]));
  }

  /// <summary><c>PlyHostSave(path, text, append)</c>: the file written, or appended to, with the text; a failure's error in <see cref="IoStatus"/>.</summary>
  private IrFunction HostSave(string name) {
    var path = new IrLocal("path", IrType.String);
    var text = new IrLocal("text", IrType.String);
    var append = new IrLocal("append", IrType.Bool);
    var appended = new IrLocal("appended", IrHostFiles.TextFileType);
    var written = new IrLocal("written", IrHostFiles.TextFileType);
    var error = new IrLocal("error", IrType.Object(IrExceptionClass.IoError));
    IrBlock Body(IrLocal file, bool appending) => new([
      new IrDeclare(file, IrHost.Open(new IrLocalRef(path), Writing(appending))),
      new IrExprStmt(IrHost.Of(IrHostOp.WriteFile, new IrLocalRef(file), new IrLocalRef(text))),
      new IrExprStmt(IrHost.Of(IrHostOp.Close, new IrLocalRef(file)))
    ]);
    return new IrFunction(name, false, IrType.Void, [path, text, append], [appended, written, error], new IrBlock([
      new IrTry(new IrBlock([new IrIf(new IrLocalRef(append), Body(appended, true), Body(written, false))]), [this.Failed(error)], null)
    ]));
  }

  /// <summary><c>PlyHostRemove(path)</c> and the directories' <c>PlyHostMkdir</c> and <c>PlyHostRmdir</c>: the operation of the host on a path, or the error in <see cref="IoStatus"/>.</summary>
  private IrFunction HostRemove(string name, IrHostOp op) {
    var path = new IrLocal("path", IrType.String);
    var error = new IrLocal("error", IrType.Object(IrExceptionClass.IoError));
    return new IrFunction(name, false, IrType.Void, [path], [error], new IrBlock([
      new IrTry(new IrBlock([new IrExprStmt(IrHost.Of(op, new IrLocalRef(path)))]), [this.Failed(error)], null)
    ]));
  }

  /// <summary>The handler of a host operation that failed: its kind as PowerBASIC's error number in <see cref="IoStatus"/>.</summary>
  private IrCatch Failed(IrLocal error) {
    var kind = new IrFieldLoad(new IrLocalRef(error), IrExceptionClass.Kind);
    IrExpr Is(IrIoErrorKind expected) => new IrBinary(IrBinaryOp.Equal, kind, Int32((int)expected));
    IrExpr number = Int32(57);
    foreach (var (expected, code) in new[] {
      (IrIoErrorKind.NotADirectory, 76), (IrIoErrorKind.PermissionDenied, 75), (IrIoErrorKind.AlreadyExists, 75), (IrIoErrorKind.IsADirectory, 75), (IrIoErrorKind.NotFound, 53)
    })
      number = new IrConditional(Is(expected), Int32(code), number);
    return new IrCatch(IrExceptionClass.IoError, error, null, new IrBlock([this.IoStatus.Store(number)]));
  }

  #endregion

}
