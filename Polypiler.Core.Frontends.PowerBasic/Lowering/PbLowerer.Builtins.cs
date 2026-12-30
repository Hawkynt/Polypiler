using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

internal sealed partial class PbLowerer {

  /// <summary>The built-in functions the frontend does not import yet: a call of one is refused by name rather than taken for an array.</summary>
  private static readonly HashSet<string> _unimportedFunctions = new(StringComparer.OrdinalIgnoreCase) {
    "INP",
    "ERDEV", "ERDEV$", "STRPTR", "STRSEG", "CODESEG", "FILEATTR", "IOCTL$", "PEN", "PLAY", "POINT", "SCREEN",
    "STICK", "STRIG", "TAB", "SPC", "REPLACE$", "BITS%",
    "LEN.", "ATTRIB", "CURDIR$", "ROUND", "PBVSCREEN", "MKBCD$", "MKFIX$", "CVBCD", "CVFIX", "CVMS", "CVMD", "MKMS$", "MKMD$"
  };

  /// <summary>The functions of the run-time library's random numbers, clock, process and cursor.</summary>
  private static readonly HashSet<string> _runtimeFunctions = new(StringComparer.OrdinalIgnoreCase) {
    "RND", "TIMER", "DATE$", "TIME$", "COMMAND$", "CSRLIN", "POS", "INSTAT", "FRE", "REG"
  };

  /// <summary>The built-in functions the frontend imports, by name and suffix.</summary>
  private static readonly HashSet<string> _builtinNames = new(StringComparer.OrdinalIgnoreCase) {
    "LEN", "ASC", "CHR$", "SPACE$", "STRING$", "REPEAT$", "LEFT$", "RIGHT$", "MID$", "INSTR", "UCASE$", "LCASE$", "LTRIM$", "RTRIM$",
    "VAL", "STR$", "HEX$", "OCT$", "BIN$", "ABS", "SGN", "INT", "FIX", "CEIL", "FRAC", "CINT", "CLNG", "CQUD", "CBYT", "CWRD", "CDWD",
    "CSNG", "CDBL", "CEXT", "CFIX", "CBCD", "SQR", "SIN", "COS", "TAN", "ATN", "EXP", "LOG", "LBOUND", "UBOUND", "MAX", "MIN", "MAX$", "MIN$", "BIT", "SIZEOF"
  };

  /// <summary>The bytes a number of a type takes in memory, which <c>LEN</c> of it gives.</summary>
  private static int SizeOf(PbType type) => type.Kind switch {
    PbKind.Byte => 1,
    PbKind.Integer or PbKind.Word => 2,
    PbKind.Long or PbKind.Dword or PbKind.Single => 4,
    PbKind.Ext or PbKind.Bcd => 10,
    _ => 8
  };

  /// <summary>Whether a name with its suffix is a built-in function, which never writes its arguments.</summary>
  private static bool IsBuiltinName(string name) => _builtinNames.Contains(name) || name.Equals("USING$", StringComparison.OrdinalIgnoreCase) || _fileFunctions.Contains(name) || _errorFunctions.Contains(name) || _runtimeFunctions.Contains(name) || _stringFunctions.Contains(name) || _memoryFunctions.Contains(name) || _addressFunctions.Contains(name) || _codeFunctions.Contains(name) || _unimportedFunctions.Contains(name);

  /// <summary>A call of a built-in function, or <see langword="null"/> for a name that is none.</summary>
  private PbValue? Builtin(string name, string suffix, IReadOnlyList<PbExpr> arguments, PbAt at) {
    var full = name.ToUpperInvariant() + suffix;
    if (this._helper && this.Primitive(full, arguments, at) is { } primitive)
      return primitive;

    PbValue Argument(int index) => this.Expression(arguments[index]);
    PbValue Text(int index) {
      var value = Argument(index);
      return value.Type.IsString ? value : throw this.Unresolved(arguments[index].At, $"type mismatch: {full} takes a string, not a {value.Type}");
    }

    PbValue Number(int index) {
      var value = Argument(index);
      return value.Type.IsNumeric ? value : throw this.Unresolved(arguments[index].At, $"type mismatch: {full} takes a number, not a {value.Type}");
    }

    PbValue Count(int index) => new(this.Index(arguments[index]), PbType.Long);
    void Arity(params int[] counts) {
      if (!counts.Contains(arguments.Count))
        throw this.Unresolved(at, $"{full} takes {string.Join(" or ", counts)} argument(s), not {arguments.Count}");
    }

    switch (full) {
      case "SIZEOF":
        Arity(1);
        return this.SizeOfValue(arguments[0]);
      case "LEN":
        Arity(1);
        // a pb36 nullable (#4208) measures its value
        if (this.PlaceOf(arguments[0]) is { Fields: not null } record && !IsNullable(record.Type.Record))
          return new(Int32(Leaves(record).Sum(leaf => SizeOfStored(leaf.Type))), PbType.Long);
        if (this.IsFix(arguments[0]))
          return new(Int32(SizeOf(PbType.Fix)), PbType.Long);
        var measured = Argument(0);
        if (measured.Type.Kind == PbKind.Fixed)
          return new(Int32(measured.Type.Length), PbType.Long);
        if (!measured.Type.IsString)
          return new(Int32(SizeOf(measured.Type)), PbType.Long);
        return new(Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, measured.Expr), PbType.Long);
      case "ASC":
        Arity(1, 2);
        return arguments.Count == 1 ? this.CallHelper("PlyAsc", Text(0)) : this.CallHelper("PlyAscAt", Text(0), Count(1));
      case "CHR$":
        // CHR$(a, b, ...) is the characters of the codes one after the other.
        if (arguments.Count == 0)
          Arity(1);
        return new(arguments.Select(code => (IrExpr)Intrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, new IrConvert(IrType.U16, this.Index(code)))).Aggregate(Concat), PbType.String);
      case "SPACE$":
        Arity(1);
        return this.Limited(Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, new IrStrConst(" "), Clamped(Count(0).Expr)));
      case "STRING$": {
        Arity(2);
        var count = Clamped(Count(0).Expr);
        var filler = Argument(1);
        IrExpr unit = filler.Type.IsString
          ? filler.Expr is IrStrConst { Value.Length: 1 } single ? single : Intrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, Intrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, filler.Expr, Int32(0)))
          : Intrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, new IrConvert(IrType.U16, this.Converted(filler, PbType.Long, at)));
        return this.Limited(Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, unit, count));
      }

      case "REPEAT$":
        Arity(2);
        return this.Limited(Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, Text(1).Expr, Clamped(Count(0).Expr)));
      case "LEFT$":
        Arity(2);
        return this.CallHelper("PlyLeft", Text(0), Count(1));
      case "RIGHT$":
        Arity(2);
        return this.CallHelper("PlyRight", Text(0), Count(1));
      case "MID$":
        Arity(2, 3);
        return this.CallHelper("PlyMid", Text(0), Count(1), arguments.Count == 3 ? Count(2) : new(Int32(-1), PbType.Long));
      case "INSTR":
        Arity(2, 3);
        if (arguments[^1] is PbAny any)
          return this.CallHelper("PlyScan", arguments.Count == 2 ? new(Int32(1), PbType.Long) : Count(0), Text(arguments.Count - 2), this.Text(any.Value), new(Int32(-1), PbType.Long));
        return arguments.Count == 2 ? this.CallHelper("PlyInstr", new(Int32(1), PbType.Long), Text(0), Text(1)) : this.CallHelper("PlyInstr", Count(0), Text(1), Text(2));
      case "UCASE$":
        Arity(1);
        return this.CallHelper("PlyUcase", Text(0));
      case "LCASE$":
        Arity(1);
        return this.CallHelper("PlyLcase", Text(0));
      case "LTRIM$":
        Arity(1);
        return this.CallHelper("PlyLtrim", Text(0));
      case "RTRIM$":
        Arity(1);
        return this.CallHelper("PlyRtrim", Text(0));
      case "VAL":
        Arity(1);
        return this.CallHelper("PlyVal", Text(0));
      case "STR$":
        Arity(1);
        return this.NumberText(Number(0));
      case "HEX$" or "OCT$" or "BIN$": {
        Arity(1, 2);
        // The low 32 bits of the number, and a value from -32768 to -1 at sixteen bits, as PB-Compiler's
        // runtime renders it (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e,
        // Runtime/Portable/PortableRuntime.Numbers.cs, Radix; LGPL-3.0-or-later): HEX$(-1&) is FFFF.
        var low = this._scope.Temporary(IrType.I32);
        this._pending.Add(new IrAssign(low, new IrConvert(IrType.I32, Widen(AsInteger(Number(0)), IrType.I64), IrConversion.Wrap)));
        var word = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(low), Int32(-32768)), new IrBinary(IrBinaryOp.Less, new IrLocalRef(low), Int32(0)));
        var value = new IrConditional(word, new IrBinary(IrBinaryOp.And, new IrLocalRef(low), Int32(0xFFFF)), new IrLocalRef(low));
        var digits = arguments.Count == 2 ? this.Index(arguments[1]) : Int32(0);
        if (digits is not IrConst constant)
          throw this.Unsupported(at, $"{full} with a number of digits that is no constant");
        var radix = full switch { "HEX$" => 16, "OCT$" => 8, _ => 2 };
        return new(Intrinsic(IrIntrinsicOp.FormatRadix, IrType.String, value, Int32(radix), Int32(Math.Clamp(constant.Value, 0, 64)), Truth(true), Int32((int)RadixMode.TwoComplement)), PbType.String);
      }

      case "ABS": {
        Arity(1);
        var value = Number(0);
        if (value.Type.IsFloat) {
          var real = AsFloat(value);
          return new(Intrinsic(IrIntrinsicOp.Abs, IrType.F64, real.Expr), real.Type);
        }

        var wide = IsNarrow(value.Type) ? PbType.Long : PbType.Quad;
        var widened = Widen(value, wide.Ir);
        return new(new IrConditional(new IrBinary(IrBinaryOp.Less, widened, new IrConst(wide.Ir, 0)), new IrUnary(IrUnaryOp.Negate, widened), widened), wide);
      }

      case "MAX" or "MIN" or "MAX$" or "MIN$": {
        if (arguments.Count < 2)
          throw this.Unresolved(at, $"{full} takes 2 or more arguments, not {arguments.Count}");
        // Each argument is evaluated once, in order, into a temporary; the kept one is the first of the greatest or the least.
        var greater = full.StartsWith("MAX", StringComparison.Ordinal) ? ">" : "<";
        var isText = full.EndsWith('$');
        var values = arguments.Select((_, index) => isText ? Text(index) : Number(index)).ToList();
        var type = isText ? PbType.String : values.Skip(1).Aggregate(values[0].Type, (common, next) => this.Operate("+", new(Int32(0), common), new(Int32(0), next.Type), at).Type).Stored;
        IrExpr Kept(PbValue value) {
          var temporary = this._scope.Temporary(type.Ir);
          this._pending.Add(new IrAssign(temporary, this.Converted(value, type, at)));
          return new IrLocalRef(temporary);
        }

        var kept = Kept(values[0]);
        foreach (var value in values.Skip(1)) {
          var next = Kept(value);
          kept = new IrConditional(Truth(this.Operate(greater, new(next, type), new(kept, type), at), this), next, kept);
        }

        return new(kept, type);
      }

      case "BIT": {
        Arity(2);
        var value = Number(0);
        if (!value.Type.IsInteger)
          throw this.Unresolved(arguments[0].At, $"type mismatch: BIT takes an integer, not a {value.Type}");
        var shifted = new IrBinary(IrBinaryOp.ShiftRightLogical, Widen(value, IrType.I64), new IrBinary(IrBinaryOp.And, this.Index(arguments[1]), Int32(63)));
        return new(new IrConvert(IrType.I16, new IrBinary(IrBinaryOp.And, shifted, new IrConst(IrType.I64, 1))), PbType.Integer);
      }

      case "SGN": {
        Arity(1);
        var value = Number(0);
        if (value.Type.IsFloat)
          return new(new IrConvert(IrType.I16, Intrinsic(IrIntrinsicOp.Sign, IrType.I32, AsFloat(value).Expr)), PbType.Integer);
        var wide = IsNarrow(value.Type) ? PbType.Long : PbType.Quad;
        var widened = Widen(value, wide.Ir);
        return new(new IrConditional(new IrBinary(IrBinaryOp.Greater, widened, new IrConst(wide.Ir, 0)), new IrConst(IrType.I16, 1),
          new IrConditional(new IrBinary(IrBinaryOp.Less, widened, new IrConst(wide.Ir, 0)), new IrConst(IrType.I16, -1), new IrConst(IrType.I16, 0))), PbType.Integer);
      }

      case "INT" or "FIX" or "CEIL": {
        Arity(1);
        var value = Number(0);
        if (value.Type.IsInteger)
          return value;
        var real = AsFloat(value);
        var op = full switch { "INT" => IrIntrinsicOp.Floor, "FIX" => IrIntrinsicOp.Truncate, _ => IrIntrinsicOp.Ceiling };
        return new(Intrinsic(op, IrType.F64, real.Expr), real.Type);
      }

      case "FRAC": {
        Arity(1);
        var real = AsFloat(Number(0));
        return new(new IrBinary(IrBinaryOp.Subtract, real.Expr, Intrinsic(IrIntrinsicOp.Truncate, IrType.F64, real.Expr)), real.Type);
      }

      case "CINT" or "CLNG" or "CQUD" or "CBYT" or "CWRD" or "CDWD" or "CSNG" or "CDBL" or "CEXT" or "CFIX" or "CBCD": {
        Arity(1);
        var target = full switch {
          "CINT" => PbType.Integer,
          "CLNG" => PbType.Long,
          "CQUD" => PbType.Quad,
          "CBYT" => PbType.Byte,
          "CWRD" => PbType.Word,
          "CDWD" => PbType.Dword,
          "CSNG" => PbType.Single,
          "CDBL" => PbType.Double,
          "CFIX" => PbType.Fix,
          "CBCD" => PbType.Bcd,
          _ => PbType.Ext
        };
        return Decoded(new(this.Converted(Number(0), target, at), target), this);
      }

      case "SQR" or "SIN" or "COS" or "TAN" or "ATN" or "EXP" or "LOG": {
        Arity(1);
        var real = AsFloat(Number(0));
        var op = full switch {
          "SQR" => IrIntrinsicOp.Sqrt,
          "SIN" => IrIntrinsicOp.Sin,
          "COS" => IrIntrinsicOp.Cos,
          "TAN" => IrIntrinsicOp.Tan,
          "ATN" => IrIntrinsicOp.Atan,
          "EXP" => IrIntrinsicOp.Exp,
          _ => IrIntrinsicOp.Log
        };
        // The x87's functions give an EXT whatever their argument, as PowerBASIC types them (PB-Compiler's
        // Semantics/Intrinsics.cs, IntrinsicReturn.Ext).
        return new(Intrinsic(op, IrType.F64, real.Expr), PbType.Ext);
      }

      case "LBOUND" or "UBOUND": {
        Arity(1, 2);
        var array = arguments[0] is PbName named ? this.ArrayOf(named.Name, named.Suffix)
          : arguments[0] is PbCall { Target: PbName whole, Arguments.Count: 0 } ? this.ArrayOf(whole.Name, whole.Suffix) : null;
        if (array is null)
          throw this.Unresolved(arguments[0].At, $"{full} takes an array");
        var dimension = arguments.Count == 2 ? this.Index(arguments[1]) : Int32(1);
        if (dimension is not IrConst { Value: var number } || number < 1 || number > array.Rank)
          throw this.Unresolved(at, $"{full} names no dimension of the array");
        var (lower, upper) = array.Bounds[(int)number - 1];
        return new(full == "LBOUND" ? lower : upper, PbType.Long);
      }
    }

    if (this.FileFunction(full, arguments, at) is { } file)
      return file;
    if (this.ErrorFunction(full, arguments, at) is { } error)
      return error;
    if (full == "USING$")
      return this.UsingFunction(arguments, at);
    if (this.MemoryFunction(full, arguments, at) is { } memory)
      return memory;
    if (this.AddressFunction(full, arguments, at) is { } address)
      return address;
    if (this.CodePointer(full, arguments, at) is { } code)
      return code;
    if (this.RuntimeFunction(full, arguments, at) is { } runtime)
      return runtime;
    if (this.StringFunction(full, arguments, at) is { } text)
      return text;
    if (_unimportedFunctions.Contains(full) || _unimportedFunctions.Contains(name))
      throw this.Unsupported(at, $"the function {full}");
    return null;
  }

  /// <summary>A constant count below zero as zero; one computed below zero traps, as PowerBASIC's illegal function call does.</summary>
  private static IrExpr Clamped(IrExpr count) => count is IrConst constant ? Int32(Math.Max(constant.Value, 0)) : count;

  /// <summary><c>STR$</c>: the sign slot and the digits of an integer, the significant digits of a real.</summary>
  private PbValue NumberText(PbValue value) {
    // A QUAD and the full value of an integer sum print through the formatter of the reals, as the x87
    // holds them (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, docs/QUIRKS.md); pb36 writes
    // every digit of a QUAD (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e, docs/PB36-LANGUAGE.md,
    // ExactIntegerText).
    if (value.Type.Shown == PbKind.Single || value.Type.Kind == PbKind.Single && value.Expr.Type == IrType.F64)
      return this.CallHelper("PlyStrWide", value);
    if (value.Type.IsInteger && (value.Type.Kind == PbKind.Quad && !this.ExactText || value.Type.Shown is not null))
      return this.CallHelper("PlyStrDouble", value);
    if (value.Type.IsInteger) {
      if (value.Expr is IrConst constant && value.Type.Kind != PbKind.Dword)
        return new(new IrStrConst((constant.Value < 0 ? "" : " ") + constant.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)), PbType.String);
      return this.CallHelper("PlyStrInt", value);
    }

    return value.Type.Kind == PbKind.Single ? this.CallHelper("PlyStrSingle", value) : this.CallHelper("PlyStrDouble", value);
  }

  /// <summary>An operation of the IR as the helpers name it.</summary>
  private PbValue? Primitive(string name, IReadOnlyList<PbExpr> arguments, PbAt at) {
    IrExpr Argument(int index) => this.Expression(arguments[index]).Expr;
    return name switch {
      "PLYSUB$" => new(Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, Argument(0), this.Index(arguments[1]), this.Index(arguments[2])), PbType.String),
      "PLYCODE" => new(new IrConvert(IrType.I32, Intrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, Argument(0), this.Index(arguments[1]))), PbType.Long),
      "PLYCHAR$" => new(Intrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, new IrConvert(IrType.U16, this.Index(arguments[0]))), PbType.String),
      "PLYFIND" => new(Intrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, Argument(0), Argument(1), this.Index(arguments[2])), PbType.Long),
      "PLYPARSE#" => new(Intrinsic(IrIntrinsicOp.ParseDotNet, IrType.F64, Argument(0)), PbType.Double),
      "PLYVBTEXT$" => new(Intrinsic(IrIntrinsicOp.FormatVisualBasic, IrType.String, Argument(0), Int32('.')), PbType.String),
      "PLYINTTEXT$" => new(Intrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, this.Converted(this.Expression(arguments[0]), PbType.Quad, at)), PbType.String),
      "PLYCLOCK&&" => new(IrHost.Of(IrHostOp.WallClock), PbType.Quad),
      "PLYUTCOFFSET&&" => new(IrHost.Of(IrHostOp.LocalOffset, this.Converted(this.Expression(arguments[0]), PbType.Quad, at)), PbType.Quad),
      "PLYARGC" => new(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [IrHost.Of(IrHostOp.Arguments)]), PbType.Long),
      "PLYARG$" => new(new IrCollection(IrCollectionOp.ListGet, IrType.String, [IrHost.Of(IrHostOp.Arguments), this.Index(arguments[0])]), PbType.String),
      "PLYENVSET" => new(new IrConditional(new IrIsNull(IrHost.Of(IrHostOp.Environment, Argument(0))), Int32(0), Int32(-1)), PbType.Long),
      "PLYENV$" => new(IrHost.Of(IrHostOp.Environment, Argument(0)), PbType.String),
      "PLYDIRCOUNT" => new(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [IrHost.Of(IrHostOp.List, Argument(0))]), PbType.Long),
      "PLYDIRNAME$" => new(new IrCollection(IrCollectionOp.ListGet, IrType.String, [IrHost.Of(IrHostOp.List, Argument(0)), this.Index(arguments[1])]), PbType.String),
      _ => this.FilePrimitive(name, arguments)
    };
  }

  #region Helpers

  private static PbProgram? _helperProgram;

  /// <summary>The helpers' procedures by name, parsed once.</summary>
  private static Dictionary<string, PbProcedure> HelperProcedures {
    get {
      _helperProgram ??= PbParser.Parse(PbLexer.Tokenize("<helpers>", PbHelpers.Source + PbMemoryHelpers.Source + PbFileHelpers.Source + PbUsingHelpers.Source + PbRuntimeHelpers.Source + PbStringHelpers.Source + PbAsmHelpers.Source, _ => null));
      return _helperProgram.Statements.OfType<PbProcedure>().ToDictionary(procedure => procedure.Name, StringComparer.OrdinalIgnoreCase);
    }
  }

  private readonly HashSet<PbSignature> _helpers = [];
  private readonly HashSet<PbSignature> _requested = [];
  private readonly Queue<PbSignature> _pendingHelpers = new();

  /// <summary>The signature of a helper, declared the first time it is named.</summary>
  private PbSignature Helper(string name) {
    if (this._procedures.TryGetValue(name, out var signature) && this._helpers.Contains(signature))
      return signature;
    var procedure = HelperProcedures[name];
    var saved = this._defaults.ToArray();
    try {
      // The helpers type every name themselves; the program's DEFtypes do not reach them.
      Array.Fill(this._defaults, PbType.Single);
      signature = this.Signature(procedure);
    } finally {
      saved.CopyTo(this._defaults, 0);
    }

    this._helpers.Add(signature);
    this._procedures[procedure.Name] = signature;
    return signature;
  }

  /// <summary>Records that a helper is called, so that it is lowered with the module.</summary>
  private void Request(PbSignature procedure) {
    if (this._helpers.Contains(procedure) && this._requested.Add(procedure))
      this._pendingHelpers.Enqueue(procedure);
  }

  /// <summary>The helpers the program calls, and those they call in turn.</summary>
  private List<IrFunction> Helpers() {
    var functions = new List<IrFunction>();
    var saved = (this._scope, this._helper, this._defaults.ToArray());
    this._helper = true;
    Array.Fill(this._defaults, PbType.Single);
    try {
      while (this._pendingHelpers.TryDequeue(out var helper))
        functions.Add(this.LowerProcedure(helper));
    } finally {
      (this._scope, this._helper, _) = saved;
      saved.Item3.CopyTo(this._defaults, 0);
    }

    return functions;
  }

  /// <summary>The column <c>PRINT</c> writes at, of the helpers that track it.</summary>
  private PbSlot Column => this._column ??= this.NewGlobal("PlyColumn", PbType.Long, Int32(0));

  private PbSlot? _column;

  /// <summary>A global of the helpers, named <c>PLYG…</c> with its suffix, made on its first use.</summary>
  private PbSlot HelperGlobal(string name, string suffix) {
    var key = name.ToUpperInvariant() + suffix;
    if (this._helperGlobals.TryGetValue(key, out var slot))
      return slot;
    var type = PbType.OfSuffix(suffix)!;
    slot = this.NewGlobal("Ply" + name[4..], type, Zero(type.Ir));
    this._helperGlobals[key] = slot;
    return slot;
  }

  private readonly Dictionary<string, PbSlot> _helperGlobals = new(StringComparer.Ordinal);

  private PbSlot NewGlobal(string name, PbType type, IrExpr initializer) {
    var global = new IrGlobal(this.ModuleName(name), type.Ir, initializer);
    this._globals.Add(global);
    return new PbSlot(type, null, global);
  }

  #endregion

}
