using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

internal sealed partial class VbaLowerer {

  /// <summary>
  /// The functions of the frontend's own that the built-in functions are lowered to, written in the
  /// subset itself: their floating-point arithmetic is the IR's, and they name the IR's operations
  /// through <c>PlyIr…</c>. A module carries those it calls.
  /// </summary>
  private const string HelperSource = """
    Private Function PlyCheckD(ByVal x As Double) As Double
        If x <> x Then Error 5
        If x - x <> 0 Then Error 6
        PlyCheckD = x
    End Function

    Private Function PlyCheckS(ByVal x As Single) As Single
        If x <> x Then Error 5
        If x - x <> 0 Then Error 6
        PlyCheckS = x
    End Function

    Private Function PlyDivD(ByVal a As Double, ByVal b As Double) As Double
        If b = 0 Then
            If a = 0 Or a <> a Then Error 6
            Error 11
        End If
        PlyDivD = PlyCheckD(a / b)
    End Function

    Private Function PlyDivS(ByVal a As Single, ByVal b As Single) As Single
        If b = 0 Then
            If a = 0 Or a <> a Then Error 6
            Error 11
        End If
        PlyDivS = PlyCheckS(a / b)
    End Function

    Private Function PlyPow(ByVal a As Double, ByVal b As Double) As Double
        PlyPow = PlyCheckD(PlyIrPow(a, b))
    End Function

    Private Function PlySqr(ByVal x As Double) As Double
        If x < 0 Then Error 5
        PlySqr = PlyIrSqrt(x)
    End Function

    Private Function PlyLog(ByVal x As Double) As Double
        If x <= 0 Then Error 5
        PlyLog = PlyIrLog(x)
    End Function

    Private Function PlyExp(ByVal x As Double) As Double
        PlyExp = PlyCheckD(PlyIrExp(x))
    End Function

    Private Function PlyLeft(ByVal s As String, ByVal n As Long) As String
        If n < 0 Then Error 5
        If n > Len(s) Then n = Len(s)
        PlyLeft = PlyIrSubstring(s, 0, n)
    End Function

    Private Function PlyRight(ByVal s As String, ByVal n As Long) As String
        If n < 0 Then Error 5
        If n > Len(s) Then n = Len(s)
        PlyRight = PlyIrSubstring(s, Len(s) - n, n)
    End Function

    Private Function PlyMid(ByVal s As String, ByVal start As Long, ByVal count As Long) As String
        If start <= 0 Or count < 0 Then Error 5
        If start > Len(s) Then
            PlyMid = ""
        Else
            If count > Len(s) - start + 1 Then count = Len(s) - start + 1
            PlyMid = PlyIrSubstring(s, start - 1, count)
        End If
    End Function

    Private Function PlyFileName(ByVal p As String) As String
        Dim i As Long
        i = Len(p)
        Do While i > 0
            If PlyIrCodeUnit(p, i - 1) = 92 Or PlyIrCodeUnit(p, i - 1) = 47 Then Exit Do
            i = i - 1
        Loop
        PlyFileName = PlyIrSubstring(p, i, Len(p) - i)
    End Function

    Private Function PlyInStr(ByVal start As Long, ByVal s As String, ByVal find As String) As Long
        If start <= 0 Then Error 5
        If Len(s) = 0 Then
            PlyInStr = 0
        ElseIf Len(find) = 0 Then
            PlyInStr = start
        ElseIf start > Len(s) Then
            PlyInStr = 0
        Else
            PlyInStr = PlyIrIndexOf(s, find, start - 1) + 1
        End If
    End Function

    Private Function PlyInStrRev(ByVal s As String, ByVal find As String, ByVal start As Long) As Long
        If start = 0 Or start < -1 Then Error 5
        If start = -1 Then start = Len(s)
        If Len(s) = 0 Or start > Len(s) Then
            PlyInStrRev = 0
        ElseIf Len(find) = 0 Then
            PlyInStrRev = start
        ElseIf start < Len(find) Then
            PlyInStrRev = 0
        Else
            PlyInStrRev = PlyIrLastIndexOf(s, find, start - Len(find)) + 1
        End If
    End Function

    Private Function PlyStrReverse(ByVal s As String) As String
        Dim i As Long
        i = Len(s)
        Do While i > 0
            PlyStrReverse = PlyStrReverse & PlyIrSubstring(s, i - 1, 1)
            i = i - 1
        Loop
    End Function

    Private Function PlyAscW(ByVal s As String) As Long
        If Len(s) = 0 Then Error 5
        PlyAscW = PlyIrCodeUnit(s, 0)
    End Function

    Private Function PlyChr(ByVal n As Long) As String
        If n < 0 Or n > 255 Then Error 5
        PlyChr = PlyIrFromCodeUnit(n)
    End Function

    Private Function PlyChrW(ByVal n As Long) As String
        If n < -32768 Or n > 65535 Then Error 5
        PlyChrW = PlyIrFromCodeUnit(n)
    End Function

    Private Function PlyRepeat(ByVal n As Long, ByVal c As String) As String
        If n < 0 Or Len(c) = 0 Then Error 5
        PlyRepeat = PlyIrRepeat(PlyIrCodeUnit(c, 0), n)
    End Function

    Private Function PlyLTrim(ByVal s As String) As String
        Dim i As Long
        i = 0
        Do While i < Len(s)
            If PlyIrCodeUnit(s, i) <> 32 Then Exit Do
            i = i + 1
        Loop
        PlyLTrim = PlyIrSubstring(s, i, Len(s) - i)
    End Function

    Private Function PlyRTrim(ByVal s As String) As String
        Dim n As Long
        n = Len(s)
        Do While n > 0
            If PlyIrCodeUnit(s, n - 1) <> 32 Then Exit Do
            n = n - 1
        Loop
        PlyRTrim = PlyIrSubstring(s, 0, n)
    End Function

    Private Function PlyCase(ByVal s As String, ByVal upper As Boolean) As String
        Dim r As String
        Dim i As Long
        Dim c As Long
        r = ""
        i = 0
        Do While i < Len(s)
            c = PlyIrCodeUnit(s, i)
            If upper Then
                If (c >= 97 And c <= 122) Or (c >= 224 And c <= 254 And c <> 247) Then c = c - 32
            Else
                If (c >= 65 And c <= 90) Or (c >= 192 And c <= 222 And c <> 215) Then c = c + 32
            End If
            r = r & PlyIrFromCodeUnit(c)
            i = i + 1
        Loop
        PlyCase = r
    End Function

    Private Function PlyPlaces(ByVal n As Long) As Long
        If n < 0 Or n > 15 Then Error 5
        PlyPlaces = n
    End Function

    Private Function PlyR8Text(ByVal d As Double) As String
        PlyR8Text = PlyIrFormat(d)
    End Function

    Private Function PlyR4Text(ByVal d As Single) As String
        PlyR4Text = PlyIrFormat(d)
    End Function

    Private Function PlyReplace(ByVal s As String, ByVal find As String, ByVal replacement As String) As String
        If Len(find) = 0 Then
            PlyReplace = s
        Else
            PlyReplace = PlyIrReplace(s, find, replacement)
        End If
    End Function
    """;

  private readonly Dictionary<string, Signature> _helperSignatures = new(StringComparer.Ordinal);
  private IReadOnlyDictionary<string, VbaProcedure>? _helperProcedures;

  /// <summary>
  /// The helpers by name, parsed once per process: their source is a constant and their syntax immutable, and
  /// what a lowering learns about them it keeps in tables of its own.
  /// </summary>
  private static readonly Lazy<IReadOnlyDictionary<string, VbaProcedure>> _parsedHelpers = new(() =>
    VbaParser.Parse(HelperSource + "\n" + VariantHelperSource + "\n" + LocaleHelperSource + "\n" + CurrencyDateHelperSource + "\n" + DateTextHelperSource + "\n" + PrintHelperSource)
      .Declarations.Cast<VbaProcedure>().ToDictionary(procedure => procedure.Name, StringComparer.Ordinal));

  /// <summary>Reads the helpers once, so that their signatures are known to the calls that name them.</summary>
  private void ReadHelpers() {
    if (this._helperProcedures is not null)
      return;

    this._helperProcedures = _parsedHelpers.Value;
    foreach (var procedure in this._helperProcedures.Values)
      // A helper's result holds no array of the script's (#1822).
      this._helperSignatures[procedure.Name] = this.SignatureOf(procedure) is var helper ? helper with { IsPublic = false, ResultTags = helper.ResultTags & ~VbaTags.ArrayFrom0 } : null!;
  }

  /// <summary>The call of a helper by name, which the module then carries.</summary>
  private IrExpr HelperCall(string name, params IrExpr[] arguments) {
    this.ReadHelpers();
    var signature = this._helperSignatures[name];
    this._usedHelpers.Add(name);
    // A Date the helper declares takes the days of an f64, which the operators compute (ADR 0011).
    var retagged = arguments.Select((argument, index) => index < signature.Parameters.Count ? Retag(argument, signature.Parameters[index].Type.Ir) : argument).ToArray();
    return new IrCall(name, signature.Returns!.Ir, retagged);
  }

  private VbaValue Helper(string name, params VbaValue[] arguments) {
    this.ReadHelpers();
    var signature = this._helperSignatures[name];
    var values = arguments.Select((argument, index) => this.Coerce(argument, signature.Parameters[index].Type, 0)).ToArray();
    return new(this.HelperCall(name, values), signature.Returns!);
  }

  /// <summary>The helpers the module calls, lowered as procedures of their own, and the helpers those call.</summary>
  private IEnumerable<IrFunction> Helpers() {
    var written = new HashSet<string>(StringComparer.Ordinal);
    var functions = new List<IrFunction>();
    this._raw = true;
    try {
      while (this._usedHelpers.Except(written).OrderBy(name => name, StringComparer.Ordinal).FirstOrDefault() is { } next) {
        written.Add(next);
        this._procedures[next] = this._helperSignatures[next];
        functions.Add(this.Procedure(this._helperProcedures![next], this._helperSignatures[next], null));
        this._procedures.Remove(next);
      }
    } catch (VbaRefusal refusal) {
      this.Report(refusal);
    } finally {
      this._raw = false;
    }

    return functions;
  }

  /// <summary>
  /// The call of a function the script does not have, a built-in of the classic dialect such as
  /// <c>Val</c>: its arguments are evaluated, then error 13, which Microsoft's cscript raises where the
  /// call runs ("Type mismatch: 'Val'", #1813).
  /// </summary>
  private VbaValue NoSuchFunction(IReadOnlyList<VbaExpr> arguments) {
    foreach (var argument in arguments) {
      var evaluated = this.Expression(argument);
      if (!Pure(evaluated.Expr))
        this._pending.Add(new IrExprStmt(evaluated.Expr));
    }

    this._pending.Add(Throw(IrExceptionClass.InvalidCastException));
    return new(new IrVariantOf(IrVariantTag.Empty, null), VbaType.Variant) { Tags = VbaTags.Empty };
  }

  /// <summary>
  /// A built-in function of the subset, or <see langword="null"/> where the name is none: the
  /// conversions, the numeric functions, the string functions by code unit, <c>LBound</c> and
  /// <c>UBound</c>, <c>IIf</c> and <c>Hex</c>.
  /// </summary>
  private VbaValue? Builtin(string name, IReadOnlyList<VbaExpr> arguments, int line) {
    var key = name.TrimEnd('$').ToLowerInvariant();
    // cscript passes an omitted argument as a value of the subtype Error, which Replace, InStr and Split
    // reject with 13 in Microsoft's cscript; the form is refused (#1923). FormatNumber takes one after its
    // number as the regional setting (#1937).
    if (arguments.Select((argument, index) => argument is VbaOmitted && (key != "formatnumber" || index == 0)).Any(omitted => omitted))
      throw this.Unsupported(line, $"an omitted argument of the built-in function '{name}'");
    // VBScript has no Val, which Microsoft's cscript confirms (#1813): the name is the script's own.
    if (this.Script && key == "val")
      return null;
    // An array of more dimensions is an array of Variants to the functions that look at one (#1871).
    if (key is "isarray" or "vartype" or "typename" && arguments is [VbaName inspected] && this.Multidimensional(inspected) is { Type.Element.IsVariant: true })
      return key switch {
        "isarray" => new(new IrConst(IrType.Bool, 1), VbaType.Boolean),
        "vartype" => new(I16(8204), VbaType.Integer),
        _ => new(new IrStrConst("Variant()"), VbaType.String)
      };
    // A Variant takes part only in the built-in functions that convert or look at one.
    var aware = key is "cbool" or "cbyte" or "cint" or "clng" or "clnglng" or "csng" or "cdbl" or "cstr" or "formatnumber" or "iif" or "isempty" or "isnull" or "vartype" or "typename" or "isnumeric" or "cvar" or "isobject"
        or "ccur" or "cdate" or "dateserial" or "timeserial" or "year" or "month" or "day" or "weekday" or "hour" or "minute" or "second" or "datediff"
      || key.StartsWith("plyir", StringComparison.Ordinal);
    // A built-in that does not look at what a Variant holds takes an object's default member, as
    // Microsoft's cscript does: 438 where the class has none, 91 for Nothing.
    var inspects = key is "isempty" or "isnull" or "vartype" or "typename" or "isnumeric" or "cvar" or "isobject" or "isarray";
    // A built-in that converts a Variant of no proven kind as cscript does: as CDbl, CStr or CLng (#1806).
    var converts = key is "sqr" or "log" or "exp" or "sin" or "cos" or "tan" or "atn" or "sgn" or "int" or "fix" or "abs" or "hex"
      or "len" or "left" or "right" or "mid" or "instr" or "instrrev" or "strreverse" or "ucase" or "lcase" or "trim" or "ltrim" or "rtrim" or "replace" or "split"
      or "asc" or "ascw" or "chr" or "chrw" or "space" or "val" or "strcomp" or "string" or "round";
    // The ones that give Null for a Null string, as Microsoft's reference states; the others raise error 94.
    // VBScript's InStrRev raises 94 for Null in Microsoft's cscript, whatever the reference says.
    var passesNull = key is "len" or "left" or "right" or "mid" or "instr" or "ucase" or "lcase" or "trim" or "ltrim" or "rtrim" or "strcomp"
      || key == "instrrev" && !this.Script;
    var nulls = new List<IrExpr>();
    VbaValue Argument(int index) {
      var value = index < arguments.Count ? this.Expression(arguments[index]) : throw this.Unresolved(line, $"{name} needs {index + 1} arguments");
      // The built-in holds what it was given: a call is kept in a temporary where an argument to its right may add side work.
      if (Calls(value.Expr) && arguments.Skip(index + 1).Any(this.MayAddWork) || arguments.Take(index).Any(this.IsVariable))
        value = this.AfterVariable(value);
      if (!inspects)
        value = this.LetValue(value);
      // The bounds of the array a Variant may hold are its own (#1755).
      if (!value.Type.IsVariant || aware || (HoldsArray(value) && key is "ubound" or "lbound" or "join"))
        return value;
      // A script's array operation on a Variant that holds no array raises error 13 where it runs (#1822).
      if (this.Script && key is "ubound" or "lbound" or "join")
        return value;
      // Any other built-in of a value that may hold an array works on it as an operator does.
      if (HoldsArray(value) && this._hasSequences)
        value = this.Operand(value);
      // While the module is analysed, a Variant of one kind stands for that kind: the typing found may give it.
      if (this._phase == Phase.Analysing && TypeOf(value.Tags) is { IsArray: false } kind)
        return new(this.Unbox(value, kind, line), kind);
      if (converts && (value.Tags & (VbaTags.ArrayFrom0 | VbaTags.ArrayFrom1 | VbaTags.LongLong)) == VbaTags.None)
        return value;
      throw this.Unsupported(line, $"{name} of a Variant");
    }
    void Arity(params int[] counts) {
      if (!counts.Contains(arguments.Count))
        throw this.Unresolved(line, $"{name} takes {string.Join(" or ", counts)} arguments, not {arguments.Count}");
    }

    VbaValue Convert(VbaType type) {
      Arity(1);
      var value = Argument(0);
      return new(this.Coerce(value, type, line), type);
    }

    VbaValue Float(string helper, IrIntrinsicOp op) {
      Arity(1);
      var value = Argument(0);
      if (!value.Type.IsNumeric && !value.Type.IsVariant && !((this.Script || value.IsVariant) && value.Type.Kind == VbaKind.String))
        throw this.Mismatch(line, name, value.Type);
      var number = value.Type.IsVariant || (this.Script || value.IsVariant) && value.Type.Kind == VbaKind.String ? this.Coerce(value, VbaType.Double, line) : this.ToFloat(value, IrType.F64);
      return helper.Length > 0 ? new(this.HelperCall(helper, number), VbaType.Double) : new(new IrIntrinsic(op, IrType.F64, [number]), VbaType.Double);
    }

    VbaValue Text(int index) {
      var value = Argument(index);
      if (value.Type.IsVariant)
        return new(this.Coerce(passesNull ? this.WithoutNull(value, nulls) : value, VbaType.String, line), VbaType.String);
      // A value of a script, where every value is a Variant, or a clone's parameter of a kind its Variant held: the text cscript makes of it.
      if ((this.Script || value.IsVariant) && value.Type.Kind != VbaKind.String)
        return new(this.Text(value, line), VbaType.String);
      return value.Type.Kind == VbaKind.String ? value : throw this.Mismatch(line, name, value.Type);
    }

    VbaValue Long(int index) => new(this.Coerce(Argument(index), VbaType.Long, line), VbaType.Long);

    // DateDiff(interval, date1, date2 [, firstdayofweek [, firstweekofyear]]) (#1968): a Null date gives
    // Null; the week of the year is evaluated and plays no part, as Microsoft's reference states.
    VbaValue DateDiff() {
      Arity(3, 4, 5);
      var interval = Text(0);
      IrExpr Dated(int index) {
        var date = Argument(index);
        return this.Coerce(date.Type.IsVariant ? this.WithoutNull(date, nulls) : date, VbaType.Date, line);
      }
      var from = Dated(1);
      var to = Dated(2);
      var first = arguments.Count >= 4 ? this.Coerce(Argument(3), VbaType.Integer, line) : I16(1);
      if (arguments.Count == 5)
        this.Temporary(IrType.Variant, this.Box(Argument(4), line));
      return new(this.HelperCall("PlyDateDiff", interval.Expr, from, to, first), VbaType.Long);
    }

    if (this._raw && key.StartsWith("plyir", StringComparison.Ordinal))
      return this.Primitive(key, arguments, line);
    if (key.StartsWith("plyirdict", StringComparison.Ordinal) && this.InDictionary)
      return this.DictionaryValue(key, arguments, line);
    if (key == "plyirregexexec" && this.InRegExp)
      return this.RegexExec(arguments, line);
    if (key.StartsWith("plyirfile", StringComparison.Ordinal) && this.InFileSystem)
      return this.FileValue(key, arguments, line);
    if (this.Script && key == "createobject")
      return this.CreateObject(arguments, line);

    // The Err object itself is an object: of the class ErrObject in a standard module, Object in a script, as TypeName gives it (#1935).
    if (key is "typename" or "isobject" or "vartype" && arguments is [var bare] && this.IsErrObject(bare))
      return key switch {
        "typename" => new(new IrStrConst(this.Script ? "Object" : "ErrObject"), VbaType.String),
        "isobject" => new(new IrConst(IrType.Bool, 1), VbaType.Boolean),
        // VarType of an object with a default member is the type of its value: Microsoft's cscript gives 3,
        // the Long of Err.Number.
        _ => new(new IrConst(IrType.I16, this.Script ? 3 : 9), VbaType.Integer)
      };
    // IsObject is VBScript's: a standard module has no objects to ask about.
    if (key is "isempty" or "isnull" or "vartype" or "typename" or "isnumeric" or "cvar" || key == "isobject" && this.Script) {
      Arity(1);
      return this.VariantBuiltin(key, Argument, line);
    }

    var result = Typed();
    return result is { } given && nulls.Count > 0 ? this.NullThrough(given, nulls, line) : result;

    VbaValue? Typed() {
      switch (key) {
        case "cbool":
          return Convert(VbaType.Boolean);
        case "cbyte":
          return Convert(VbaType.Byte);
        case "cint":
          return Convert(VbaType.Integer);
        case "clng":
          return Convert(VbaType.Long);
        case "clnglng":
          return Convert(VbaType.LongLong);
        case "csng":
          return Convert(VbaType.Single);
        case "ccur":
          return Convert(VbaType.Currency);
        case "cdate":
          return Convert(VbaType.Date);
        case "dateserial" or "timeserial":
          Arity(3);
          return new(this.HelperCall(key == "dateserial" ? "PlyDateSerial" : "PlyTimeSerial", Long(0).Expr, Long(1).Expr, Long(2).Expr), VbaType.Date);
        case "year" or "month" or "day" or "hour" or "minute" or "second":
          Arity(1);
          var part = Array.IndexOf<string>(["year", "month", "day", "hour", "minute", "second"], key) + 1;
          return new(this.HelperCall("PlyDatePart", this.Coerce(Argument(0), VbaType.Date, line), I16(part)), VbaType.Integer);
        case "datediff":
          return DateDiff();
        case "weekday":
          Arity(1, 2);
          var dated = this.Coerce(Argument(0), VbaType.Date, line);
          return new(this.HelperCall("PlyWeekday", dated, arguments.Count == 2 ? this.Coerce(Argument(1), VbaType.Integer, line) : I16(1)), VbaType.Integer);
        case "cdbl":
          return Convert(VbaType.Double);
        case "formatnumber":
          Arity(1, 2, 3, 4, 5);
          // The number as CDbl reads it; an omitted digits or tristate is -1 or -2, the regional setting.
          var formatted = this.Coerce(Argument(0), VbaType.Double, line);
          var settings = Enumerable.Range(1, 4).Select(index => index < arguments.Count && arguments[index] is not VbaOmitted
            ? this.Coerce(Argument(index), VbaType.Long, line) : I32(index == 1 ? -1 : -2));
          return new(this.HelperCall("PlyFmtNum", [formatted, .. settings]), VbaType.String);
        case "cstr":
          Arity(1);
          return new(this.Text(Argument(0), line), VbaType.String);
        case "int" or "fix":
          Arity(1);
          var whole = Argument(0);
          // A Currency or a Date keeps its kind, as the helper of a Variant that holds one keeps it.
          if (KeepsKind(whole))
            return this.VariantWhole(this.Boxed(whole, line), key == "fix");
          if (whole.Type.IsInteger)
            return whole;
          if (!whole.Type.IsFloat)
            throw this.Mismatch(line, name, whole.Type);
          return new(new IrIntrinsic(key == "int" ? IrIntrinsicOp.Floor : IrIntrinsicOp.Truncate, whole.Type.Ir, [whole.Expr]), whole.Type);
        case "round":
          Arity(1, 2);
          var rounded = Argument(0);
          var places = arguments.Count == 2 ? Long(1) : (VbaValue?)null;
          // A Variant is rounded by what it holds when it runs (#1967).
          if (rounded.Type.IsVariant && this.Script)
            return this.VariantRound(rounded, places);
          if (rounded.Type.IsVariant)
            throw this.Unsupported(line, $"{name} of a Variant");
          if (rounded.Type.IsInteger)
            return rounded;
          if (!rounded.Type.IsFloat)
            throw this.Mismatch(line, name, rounded.Type);
          // Round to places as Visual Basic's does, a tie to the even digit; places outside 0 to 15 are error 5.
          return places is { } rounding
            ? new(new IrIntrinsic(IrIntrinsicOp.RoundDigits, rounded.Type.Ir, [rounded.Expr, this.HelperCall("PlyPlaces", rounding.Expr), I32(0)]), rounded.Type)
            : new(new IrIntrinsic(IrIntrinsicOp.RoundEven, rounded.Type.Ir, [rounded.Expr]), rounded.Type);
        case "abs":
          Arity(1);
          var magnitude = Argument(0);
          // A Variant's Integer or Long promotes as its negation does, where the typed one overflows; a
          // literal never needs to, since one of the least Integer or Long is already of the wider kind.
          if (KeepsKind(magnitude) || (this.Script || magnitude.IsVariant) && magnitude.Type.Kind is VbaKind.Integer or VbaKind.Long
            && arguments[0] is not (VbaInteger or VbaUnary { Operator: "-", Operand: VbaInteger }))
            return this.VariantAbs(this.Boxed(magnitude, line));
          if (magnitude.Type.IsFloat)
            return new(new IrIntrinsic(IrIntrinsicOp.Abs, magnitude.Type.Ir, [magnitude.Expr]), magnitude.Type);
          if (!magnitude.Type.IsInteger)
            throw this.Mismatch(line, name, magnitude.Type);
          var held = this.Temporary(magnitude.Type.Ir, magnitude.Expr);
          var heldValue = new VbaValue(new IrLocalRef(held), magnitude.Type);
          var negative = this.Compare("<", heldValue, new(I32(0), VbaType.Long), line);
          var negated = this.Arithmetic("-", magnitude.Type == VbaType.Byte ? VbaType.Byte : magnitude.Type, new(new IrConst(magnitude.Type.Ir, 0), magnitude.Type), heldValue);
          return new(new IrConditional(negative, negated.Expr, heldValue.Expr), magnitude.Type);
        case "sgn":
          Arity(1);
          var signed = Argument(0);
          if (signed.Type.IsVariant || (this.Script || signed.IsVariant) && signed.Type.Kind == VbaKind.String)
            signed = new(this.Coerce(signed, VbaType.Double, line), VbaType.Double);
          if (!signed.Type.IsNumeric)
            throw this.Mismatch(line, name, signed.Type);
          var subject = this.Temporary(signed.Type.Ir, signed.Expr);
          var value = new VbaValue(new IrLocalRef(subject), signed.Type);
          var zero = new VbaValue(I32(0), VbaType.Long);
          return new(new IrConditional(this.Compare(">", value, zero, line), new IrConst(IrType.I16, 1),
            new IrConditional(this.Compare("<", value, zero, line), new IrConst(IrType.I16, -1), new IrConst(IrType.I16, 0))), VbaType.Integer);
        case "sqr":
          return Float("PlySqr", IrIntrinsicOp.Sqrt);
        case "log":
          return Float("PlyLog", IrIntrinsicOp.Log);
        case "exp":
          return Float("PlyExp", IrIntrinsicOp.Exp);
        case "sin":
          return Float("", IrIntrinsicOp.Sin);
        case "cos":
          return Float("", IrIntrinsicOp.Cos);
        case "tan":
          return Float("", IrIntrinsicOp.Tan);
        case "atn":
          return Float("", IrIntrinsicOp.Atan);
        case "len":
          Arity(1);
          return new(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Text(0).Expr]), VbaType.Long);
        case "left":
          Arity(2);
          return this.Helper("PlyLeft", Text(0), Long(1));
        case "right":
          Arity(2);
          return this.Helper("PlyRight", Text(0), Long(1));
        case "mid":
          Arity(2, 3);
          return this.Helper("PlyMid", Text(0), Long(1), arguments.Count == 3 ? Long(2) : new(I32(int.MaxValue), VbaType.Long));
        case "instr":
          Arity(2, 3, 4);
          if (arguments.Count < 4 || this.Compare(arguments[3], name, line) == 0)
            return arguments.Count == 2 ? this.Helper("PlyInStr", new(I32(1), VbaType.Long), Text(0), Text(1)) : this.Helper("PlyInStr", Long(0), Text(1), Text(2));
          // vbTextCompare: the strings compared as their lower case.
          return this.Helper("PlyInStr", Long(0), this.Cased(Text(1), false), this.Cased(Text(2), false));
        case "instrrev":
          // InStrRev(string, find[, start[, compare]]): start -1, the default, is the end of the string.
          Arity(2, 3, 4);
          var (searched, sought) = (Text(0), Text(1));
          var from = arguments.Count > 2 ? Long(2) : new(I32(-1), VbaType.Long);
          return arguments.Count < 4 || this.Compare(arguments[3], name, line) == 0
            ? this.Helper("PlyInStrRev", searched, sought, from)
            // vbTextCompare: the strings compared as their lower case.
            : this.Helper("PlyInStrRev", this.Cased(searched, false), this.Cased(sought, false), from);
        case "strreverse":
          Arity(1);
          return this.Helper("PlyStrReverse", Text(0));
        case "ucase" or "lcase":
          Arity(1);
          return this.Cased(Text(0), key == "ucase");
        case "trim":
          Arity(1);
          return this.Helper("PlyLTrim", this.Helper("PlyRTrim", Text(0)));
        case "ltrim":
          Arity(1);
          return this.Helper("PlyLTrim", Text(0));
        case "rtrim":
          Arity(1);
          return this.Helper("PlyRTrim", Text(0));
        case "replace":
          Arity(3);
          return this.Helper("PlyReplace", Text(0), Text(1), Text(2));
        case "split":
          Arity(1, 2, 3);
          return this.Split(Text(0), arguments.Count >= 2 ? Text(1) : new(new IrStrConst(" "), VbaType.String), arguments.Count == 3 ? Long(2) : new(I32(-1), VbaType.Long));
        case "join":
          Arity(1, 2);
          var joined = Argument(0);
          if (HoldsArray(joined))
            joined = new(new IrLocalRef(this.Temporary(_sequence.Ir, Payload(joined.Expr))), _sequence);
          if (this.Script && !joined.Type.IsArray)
            return this.NoArray(VbaType.String, joined);
          if (!joined.Type.IsArray)
            throw this.Mismatch(line, name, joined.Type);
          return this.Join(joined, arguments.Count == 2 ? Text(1) : new(new IrStrConst(" "), VbaType.String), line);
        case "ascw" or "asc":
          Arity(1);
          var code = this.Helper("PlyAscW", Text(0));
          return new(new IrConvert(IrType.I16, code.Expr), VbaType.Integer);
        case "chr":
          Arity(1);
          return this.Helper("PlyChr", Long(0));
        case "chrw":
          Arity(1);
          return this.Helper("PlyChrW", Long(0));
        case "space":
          Arity(1);
          return this.Helper("PlyRepeat", Long(0), new(new IrStrConst(" "), VbaType.String));
        case "string":
          Arity(2);
          var counted = Argument(0);
          var filler = Argument(1);
          // A Variant count or character is decided when it runs (#1967).
          if ((counted.Type.IsVariant || filler.Type.IsVariant) && this.Script)
            return this.VariantString(counted, filler, line);
          if (filler.Type.IsVariant)
            throw this.Unsupported(line, $"{name} of a Variant");
          var count = new VbaValue(this.Coerce(counted, VbaType.Long, line), VbaType.Long);
          if (filler.Type.Kind == VbaKind.String)
            return this.Helper("PlyRepeat", count, filler);
          // A number is the code of a character as an Integer, of which its low byte counts, as Microsoft's cscript takes it (#1967).
          var unit = new VbaValue(this.Coerce(filler, VbaType.Integer, line), VbaType.Integer);
          var low = new VbaValue(new IrBinary(IrBinaryOp.And, this.Coerce(unit, VbaType.Long, line), I32(255)), VbaType.Long);
          return this.Helper("PlyRepeat", count, this.Helper("PlyChr", low));
        case "strcomp":
          Arity(2, 3);
          if (arguments.Count == 3 && this.Expression(arguments[2]).Expr is not IrConst { Value: 0 })
            throw this.Unsupported(line, "StrComp with a comparison other than vbBinaryCompare (0)");
          var compared = new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [Text(0).Expr, Text(1).Expr]);
          return new(new IrConvert(IrType.I16, compared, IrConversion.Wrap), VbaType.Integer);
        case "lbound" or "ubound":
          if (arguments.Count is 1 or 2 && arguments[0] is VbaName multiple && this.Multidimensional(multiple) is not null)
            return this.MultidimensionalBound(multiple, arguments.Count == 2 ? arguments[1] : null, key == "ubound", line);
          Arity(1);
          this.RequireAllocated(arguments[0]);
          var array = Argument(0);
          this.RequireSized(arguments[0], array.Expr);
          if (HoldsArray(array))
            array = new(new IrLocalRef(this.Temporary(_sequence.Ir, Payload(array.Expr))), _sequence);
          if (this.Script && !array.Type.IsArray)
            return this.NoArray(VbaType.Long, array);
          if (!array.Type.IsArray)
            throw this.Mismatch(line, name, array.Type);
          if (key == "lbound")
            return new(I32(array.Type.LowerBound), VbaType.Long);
          return new(new IrBinary(IrBinaryOp.Add, new IrArrayLength(array.Expr), I32(array.Type.LowerBound - 1)), VbaType.Long);
        case "iif":
          Arity(3);
          var condition = this.Condition(arguments[0]);
          var yes = Argument(1);
          var no = Argument(2);
          var type = yes.Type == no.Type ? yes.Type : yes.Type.IsVariant || no.Type.IsVariant ? VbaType.Variant
            : yes.Type.IsNumeric && no.Type.IsNumeric ? Promote(yes.Type, no.Type) : throw this.Mismatch(line, name, no.Type);
          // IIf evaluates both values before it chooses.
          var whenTrue = Pure(yes.Expr) ? this.Coerce(yes, type, line) : new IrLocalRef(this.Temporary(type.Ir, this.Coerce(yes, type, line)));
          var whenFalse = Pure(no.Expr) ? this.Coerce(no, type, line) : new IrLocalRef(this.Temporary(type.Ir, this.Coerce(no, type, line)));
          return new(new IrConditional(condition, whenTrue, whenFalse), type) { Tags = type.IsVariant ? TagsOf(yes) | TagsOf(no) : VbaTags.None };
        case "hex":
          Arity(1);
          var number = Argument(0);
          if (KeepsKind(number) || (this.Script || number.IsVariant) && number.Type.Kind is VbaKind.Single or VbaKind.Double)
            return this.VariantHex(this.Boxed(number, line));
          if (!number.Type.IsInteger)
            throw this.Mismatch(line, name, number.Type);
          var digits = number.Type.Kind switch { VbaKind.Byte or VbaKind.Integer => number.Type.Kind == VbaKind.Byte ? IrType.U8 : IrType.I16, _ => number.Expr.Type };
          var bits = digits == IrType.I16 ? new IrConvert(IrType.U16, number.Expr) : number.Expr;
          return new(new IrIntrinsic(IrIntrinsicOp.FormatRadix, IrType.String, [bits, I32(16), I32(1), new IrConst(IrType.Bool, 1), I32((int)RadixMode.TwoComplement)]), VbaType.String);
        case "val":
          Arity(1);
          return this.Helper("PlyVal", Text(0));
        case "array":
          var items = this.InOrder(arguments, item => this.Box(this.Expression(item), line));
          var listed = VbaType.ArrayOf(VbaType.Variant, this._optionBase);
          return new(items.Count == 0 ? new IrNewArray(listed.Ir, I32(0)) : new IrIntrinsic(IrIntrinsicOp.ArrayOf, listed.Ir, items), listed);
        case "isarray":
          Arity(1);
          var probed = this.Expression(arguments[0]);
          if (HoldsArray(probed))
            return new(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(probed.Expr), I32((int)IrVariantTag.Sequence)), VbaType.Boolean);
          if (!Pure(probed.Expr))
            this.Temporary(probed.Expr.Type, probed.Expr);
          return new(new IrConst(IrType.Bool, probed.Type.IsArray ? 1 : 0), VbaType.Boolean);
        case "timer":
          Arity(0);
          return Timer();
        case "now":
          Arity(0);
          return this.Now();
        case "date":
          Arity(0);
          return Today();
        case "time":
          Arity(0);
          return this.TimeOfDay();
        case "rnd":
          Arity(0, 1);
          return this.RandomNumber(arguments, line);
        case "ismissing" or "isobject" or "format" or "cdec"
          or "strconv" or "doevents" or "environ" or "shell" or "createobject" or "getobject" or "msgbox" or "inputbox" or "error":
          throw this.Unsupported(line, name);
        default:
          return null;
      }
    }
  }

  /// <summary>An operation of the IR as a helper names it: <c>PlyIrSubstring</c>, <c>PlyIrIndexOf</c>, <c>PlyIrLastIndexOf</c>, <c>PlyIrCodeUnit</c>, <c>PlyIrFromCodeUnit</c>, <c>PlyIrRepeat</c>, <c>PlyIrPow</c>, <c>PlyIrSqrt</c>, <c>PlyIrLog</c>, <c>PlyIrExp</c>.</summary>
  private VbaValue Primitive(string key, IReadOnlyList<VbaExpr> arguments, int line) {
    var values = arguments.Select(this.Expression).ToList();
    switch (key) {
      case "plyirdec":
        return new(I32(this._locale.Decimal), VbaType.Long);
      case "plyirgrp":
        return new(I32(this._locale.Group), VbaType.Long);
      case "plyiridate":
        return new(I32(this.DateOrder()), VbaType.Long);
      case "plyirformat":
        return new(this.FloatText(values[0].Expr), VbaType.String);
      case "plyirparse":
        return new(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.F64, [values[0].Expr]), VbaType.Double);
      case "plyirparses":
        return new(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.F32, [values[0].Expr]), VbaType.Single);
    }

    if (VariantPrimitive(key, values[0].Expr) is { } variant)
      return variant;
    IrExpr Long(int index) => this.Coerce(values[index], VbaType.Long, line);
    IrExpr Double(int index) => this.Coerce(values[index], VbaType.Double, line);
    return key switch {
      "plyirsubstring" => new(new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [values[0].Expr, Long(1), Long(2)]), VbaType.String),
      "plyirindexof" => new(new IrIntrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, [values[0].Expr, values[1].Expr, Long(2)]), VbaType.Long),
      "plyirlastindexof" => new(new IrIntrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, [values[0].Expr, values[1].Expr, Long(2)]), VbaType.Long),
      "plyircodeunit" => new(new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [values[0].Expr, Long(1)])), VbaType.Long),
      "plyirfromcodeunit" => new(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [new IrConvert(IrType.U16, Long(0))]), VbaType.String),
      "plyirreplace" => new(new IrIntrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, [values[0].Expr, values[1].Expr, values[2].Expr]), VbaType.String),
      "plyirrepeat" => new(new IrIntrinsic(IrIntrinsicOp.StrRepeat, IrType.String, [new IrConvert(IrType.U16, Long(0)), Long(1)]), VbaType.String),
      "plyirpow" => new(new IrIntrinsic(IrIntrinsicOp.Pow, IrType.F64, [Double(0), Double(1)]), VbaType.Double),
      "plyirsqrt" => new(new IrIntrinsic(IrIntrinsicOp.Sqrt, IrType.F64, [Double(0)]), VbaType.Double),
      "plyirlog" => new(new IrIntrinsic(IrIntrinsicOp.Log, IrType.F64, [Double(0)]), VbaType.Double),
      _ => new(new IrIntrinsic(IrIntrinsicOp.Exp, IrType.F64, [Double(0)]), VbaType.Double)
    };
  }

}
