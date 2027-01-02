using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// A record compared with <c>=</c> and <c>&lt;&gt;</c>, byte by byte as PowerBASIC compares it; <c>SIZEOF</c>;
/// and <c>BIT SET</c>, <c>BIT RESET</c> and <c>BIT TOGGLE</c>.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The record an operand names - a variable, an element or a field of a <c>TYPE</c> - or <see langword="null"/>.</summary>
  private PbPlace? RecordPlace(PbExpr expression) {
    var named = expression switch {
      PbName { Name: var name } variable when !name.StartsWith('%') => this.IsVariable(variable)
        || !this._scope.IsMain && this._main.Variables.ContainsKey(this.KeyOf(this._main, variable.Name, variable.Suffix)),
      PbMember or PbCall { Target: PbMember } => true,
      PbCall { Target: PbName array } => this.ArrayOf(array.Name, array.Suffix) is not null,
      _ => false
    };
    return named && this.PlaceOf(expression) is { Fields: not null } place ? place : null;
  }

  /// <summary>
  /// <c>Max.X</c> where <c>Max</c> is no record: one variable whose name holds the period, as PowerBASIC reads it.
  /// </summary>
  private PbName? Dotted(PbMember member) {
    var name = member.Name;
    var target = member.Target;
    while (target is PbMember inner) {
      name = inner.Name + "." + name;
      target = inner.Target;
    }

    if (target is not PbName { Suffix: "" } root || root.Name.StartsWith('%'))
      return null;
    var declared = this.IsVariable(root) || !this._scope.IsMain && this._main.Variables.ContainsKey(this.KeyOf(this._main, root.Name, root.Suffix));
    return declared && this.PlaceOf(root) is { Fields: not null } or { Type.Overlaid: not null } ? null : new PbName(root.Name + "." + name, member.Suffix, root.At);
  }

  /// <summary><c>a = b</c> or <c>a &lt;&gt; b</c> of two records of one <c>TYPE</c>: whether their bytes are the same.</summary>
  private PbValue RecordComparison(PbBinary binary, (PbPlace Place, List<IrStmt> Check) whole) {
    var left = whole.Place;
    var (right, check) = this.WholeRecord(binary.Right) ?? throw this.Unresolved(binary.At, $"type mismatch: '{binary.Operator}' of a record and a value");
    if (!ReferenceEquals(left.Type.Record, right.Type.Record))
      throw this.Unresolved(binary.At, $"type mismatch: '{binary.Operator}' of a {left.Type.Record!.Name} and a {right.Type.Record!.Name}");
    IrExpr Image(PbPlace record) => Leaves(record).Select(leaf => this.Bytes(leaf)).Aggregate(Concat);
    var same = new IrBinary(IrBinaryOp.Equal, Intrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, Image(left), Image(right)), Int32(0));
    var result = Comparison(binary.Operator == "=" ? same : new IrUnary(IrUnaryOp.LogicalNot, same));
    return result with { Expr = After([.. whole.Check, .. check], result.Expr) };
  }

  /// <summary><c>SIZEOF</c>: the bytes a variable, a record or a <c>TYPE</c> takes, a dynamic string's handle being two.</summary>
  private PbValue SizeOfValue(PbExpr argument) {
    if (argument is PbName { Suffix: "" } type && this._records.TryGetValue(type.Name, out var record) && this.RecordPlace(argument) is null)
      return new(Int32(SizeOfRecord(record)), PbType.Long);
    if (this.RecordPlace(argument) is { } place)
      return new(Int32(Leaves(place).Sum(leaf => SizeOfField(leaf.Type))), PbType.Long);
    // before anything reads the name, which would make it a variable
    if (argument is PbName { Suffix: "" } name && !this.SeesVariable(name) && !this._procedures.ContainsKey(name.Name))
      this.RefuseRemoved(name.Name, name.At);
    if (this.IsFix(argument))
      return new(Int32(SizeOf(PbType.Fix)), PbType.Long);
    var value = this.Expression(argument);
    return new(Int32(value.Type.Kind == PbKind.String ? 2 : SizeOfStored(value.Type)), PbType.Long);
  }

  private static int SizeOfRecord(PbRecord record)
    => record.Union?.Length ?? record.Ordered.Sum(field => SizeOfField(field.Type));

  /// <summary>The bytes of a field: a record's own, a dynamic string's handle, which is two.</summary>
  private static int SizeOfField(PbType type) => type.Record is { } inner ? SizeOfRecord(inner) : type.Kind == PbKind.String ? 2 : SizeOfStored(type);

  /// <summary><c>BIT SET</c>, <c>BIT RESET</c> or <c>BIT TOGGLE</c>: one bit of an integer; a bit outside its width changes nothing.</summary>
  private void BitStatement(PbBitStatement bit, List<IrStmt> into) {
    var place = this.Target(bit.Target);
    if (!place.Type.IsInteger)
      throw this.Unresolved(bit.Target.At, $"type mismatch: BIT {bit.Operation} changes an integer, not a {place.Type}");
    var signed = place.Type.Kind is PbKind.Integer or PbKind.Long or PbKind.Quad;
    var operation = bit.Operation switch { "SET" => 0, "RESET" => 1, _ => 2 };
    var changed = this.CallHelper("PlyBit", new(place.Load(), place.Type), new(this.Index(bit.Bit), PbType.Long), new(Int32(SizeOf(place.Type) * 8), PbType.Long),
      new(Int32(signed ? -1 : 0), PbType.Long), new(Int32(operation), PbType.Long));
    this.Store(place, changed, bit.At, into);
  }

}
