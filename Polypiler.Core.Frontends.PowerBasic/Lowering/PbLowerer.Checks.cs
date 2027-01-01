using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>The run-time checks <c>$ERROR</c> switches on.</summary>
[Flags]
internal enum PbChecks {
  None = 0,
  /// <summary><c>$ERROR NUMERIC</c>: error 6 when a <c>FOR</c> counter passes the end of its type.</summary>
  Numeric = 1,
  /// <summary><c>$ERROR OVERFLOW</c>: error 6 after a signed <c>INTEGER</c> or <c>LONG</c> sum, difference or product out of its type.</summary>
  Overflow = 2,
  /// <summary><c>$ERROR BOUNDS</c>: error 9 for an index out of its array, which the IR's arrays raise anyway.</summary>
  Bounds = 4,
  /// <summary><c>$ERROR STACK</c>: error 201 when a procedure is entered with the stack used up.</summary>
  Stack = 8,
  All = Numeric | Overflow | Bounds | Stack
}

/// <summary>
/// <c>$ERROR NUMERIC</c>, <c>OVERFLOW</c>, <c>BOUNDS</c> and <c>STACK</c>, as PB-Compiler implements them
/// (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, docs/DIALECTS.md and Semantics/Binder.cs,
/// ArithmeticResultType; LGPL-3.0-or-later). PowerBASIC wants the metastatements before any statement, so the
/// last one of each switch holds for the whole program.
/// </summary>
internal sealed partial class PbLowerer {

  private PbChecks _checks;

  /// <summary>The bytes of the stack a program has: <c>$STACK n</c>, else what a small DOS program has left.</summary>
  private int _stackBytes = DefaultStack;

  /// <summary>
  /// The longest string the program may build (#3985): <c>$STRING n</c>'s usable bytes per string segment,
  /// as PB-Compiler's Ir/IrModule.cs <c>StringLengthLimitFor</c> gives them, 32750 without the metastatement.
  /// </summary>
  private int _stringLimit = 32750;

  /// <summary>The stack of a DOS program without <c>$STACK</c>: what its 64 KB data segment leaves.</summary>
  private const int DefaultStack = 32768;

  /// <summary>The bytes a call takes from the stack besides its parameters and locals: the return address and the frame pointer.</summary>
  private const int FrameBytes = 6;

  /// <summary>Reads the <c>$ERROR</c> and <c>$STACK</c> metastatements of a program.</summary>
  private void ReadChecks(IReadOnlyList<PbStatement> statements) {
    var metas = statements.SelectMany(statement => statement is PbProcedure procedure ? Walk(procedure.Body) : Walk([statement])).OfType<PbMeta>();
    foreach (var meta in metas) {
      var words = meta.Rest.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries).Select(word => word.ToUpperInvariant()).ToList();
      if (meta.Name == "STACK" && words is [var size, ..] && int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes))
        this._stackBytes = Math.Clamp(bytes, 256, 0xF000);
      if (meta.Name == "STRING" && words is [var granularity, ..] && int.TryParse(granularity, NumberStyles.None, CultureInfo.InvariantCulture, out var kilobytes))
        this._stringLimit = kilobytes switch { 1 => 1006, 2 => 2030, 4 => 4078, 8 => 8174, 16 => 16366, _ => 32750 };
      if (meta.Name != "ERROR")
        continue;
      if (words.Count < 2 || words[^1] is not ("ON" or "OFF"))
        throw this.Unresolved(meta.At, "$ERROR takes the checks and ON or OFF");
      var on = words[^1] == "ON";
      foreach (var word in words.Take(words.Count - 1)) {
        var check = word switch {
          "NUMERIC" => PbChecks.Numeric,
          "OVERFLOW" => PbChecks.Overflow,
          "BOUNDS" => PbChecks.Bounds,
          "STACK" => PbChecks.Stack,
          "ALL" => PbChecks.All,
          _ => throw this.Unresolved(meta.At, $"$ERROR has no check '{word}'")
        };
        this._checks = on ? this._checks | check : this._checks & ~check;
      }
    }
  }

  private bool Checks(PbChecks check) => (this._checks & check) != 0;

  /// <summary>The checks of <see cref="Limited"/>, by the call each one is, with the text it checks.</summary>
  private readonly Dictionary<IrExpr, IrExpr> _limited = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// A string the program builds, checked against <see cref="_stringLimit"/>: past it is error 15, "String too
  /// long", before the string is stored. A constant within the limit, and a string of the helpers, are not checked.
  /// </summary>
  private PbValue Limited(IrExpr text) {
    if (this._helper || text is IrStrConst constant && constant.Value.Length <= this._stringLimit)
      return new(text, PbType.String);
    var check = this.CallHelper("PlyLimit", new PbValue(text, PbType.String), new PbValue(Int32(this._stringLimit), PbType.Long));
    this._limited[check.Expr] = text;
    return check;
  }

  /// <summary>The text a check of <see cref="Limited"/> checks, or the expression itself.</summary>
  private IrExpr Unlimited(IrExpr text) => this._limited.TryGetValue(text, out var inner) ? inner : text;

  /// <summary>
  /// A signed sum, difference or product of integers under <c>$ERROR OVERFLOW</c>, or <see langword="null"/> for
  /// one that is not checked. It is an <c>INTEGER</c> or a <c>LONG</c> that raises error 6 out of its type, except
  /// a product of a <c>LONG</c>: that is a <c>DOUBLE</c> the x87 holds in full, which raises error 6 only when it
  /// is stored into a narrower integer.
  /// </summary>
  private PbValue? Checked(string op, PbValue left, PbValue right) {
    if (!this.Checks(PbChecks.Overflow) || left.Type.Shown is not null || right.Type.Shown is not null)
      return null;
    static bool Signed(PbType type) => type.Kind is PbKind.Integer or PbKind.Long or PbKind.Byte or PbKind.Word;
    if (!Signed(left.Type) || !Signed(right.Type))
      return null;
    var narrow = left.Type.Kind is PbKind.Integer or PbKind.Byte && right.Type.Kind is PbKind.Integer or PbKind.Byte;
    if (op == "*" && !narrow) {
      var wide = WideOf(left, right);
      return new(new IrBinary(IrBinaryOp.Multiply, Widen(left, wide.Ir), Widen(right, wide.Ir)), wide with { Shown = PbKind.Double, Traps = true });
    }

    // The IR checks 32 and 64 bits: an INTEGER is computed on 32 and narrowed with a check.
    if (narrow) {
      var plain = op switch { "+" => IrBinaryOp.Add, "-" => IrBinaryOp.Subtract, _ => IrBinaryOp.Multiply };
      return new(new IrConvert(IrType.I16, new IrBinary(plain, Widen(left, IrType.I32), Widen(right, IrType.I32)), IrConversion.Trap), PbType.Integer);
    }

    var checkedOp = op switch { "+" => IrBinaryOp.AddChecked, "-" => IrBinaryOp.SubtractChecked, _ => IrBinaryOp.MultiplyChecked };
    return new(new IrBinary(checkedOp, Widen(left, IrType.I32), Widen(right, IrType.I32)), PbType.Long);
  }

  /// <summary>
  /// The body of a procedure under <c>$ERROR STACK</c>: its frame taken from the stack on entry, error 201 when
  /// that is used up, and given back however the body ends.
  /// </summary>
  private List<IrStmt> Probed(List<IrStmt> body, PbSignature signature) {
    // The helpers take no frame of their own: PlyError raises the error a probe finds.
    if (!this.Checks(PbChecks.Stack) || this._helper)
      return body;
    var used = this.HelperGlobal("PLYGSTACK", "&");
    var frame = FrameBytes + signature.Parameters.Sum(parameter => parameter.Source.ByVal && !parameter.Source.IsArray && parameter.Type.Record is null ? Math.Max(SizeOfStored(parameter.Type.Stored), 2) : 4)
      + this._scope.Locals.Sum(local => local.Type.IsNumeric ? Math.Max(local.Type.Bits / 8, 2) : 4);
    var taken = new IrBinary(IrBinaryOp.Add, used.Load(), Int32(frame));
    return [
      new IrIf(new IrBinary(IrBinaryOp.Greater, taken, Int32(this._stackBytes)), new IrBlock([new IrExprStmt(this.CallHelper("PlyError", new PbValue(Int32(201), PbType.Long)).Expr)]), null),
      used.Store(taken),
      new IrTry(new IrBlock(body), [], new IrBlock([used.Store(new IrBinary(IrBinaryOp.Subtract, used.Load(), Int32(frame)))]))
    ];
  }

}
