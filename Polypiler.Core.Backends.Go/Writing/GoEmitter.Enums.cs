using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>The generated functions that give the text of an enum's values, by enum.</summary>
    private readonly Dictionary<IrEnumType, string> _enumTexts = [];

    /// <summary>The generated functions that tell whether a member of an enum has a value, by enum.</summary>
    private readonly Dictionary<IrEnumType, string> _enumTests = [];

    /// <summary>
    /// An operation on an enum (#3728), whose values are integers of the underlying type: its text and whether
    /// a value is a member by a function made for the enum, a flag by <c>&amp;</c>, the names and the values as new
    /// slices in .NET's order; <see langword="null"/> for any other operation and for <c>Enum.Parse</c>.
    /// </summary>
    private GoExpr? EnumOperation(IrIntrinsic operation) {
      switch (operation) {
        case { Op: IrIntrinsicOp.EnumToString, Arguments: [IrConst constant] }:
          return this.Text(EnumOperations.Format(EnumOperations.Of(operation), constant.Value)) with { Type = IrType.String };
        case { Op: IrIntrinsicOp.EnumToString, Arguments: [var value] }:
          return new GoCall(Name(this.EnumText(EnumOperations.Of(operation))), [this.Expression(value)]) { Type = IrType.String };
        case { Op: IrIntrinsicOp.EnumIsDefined, Arguments: [var value] }:
          return new GoCall(Name(this.EnumTest(EnumOperations.Of(operation))), [this.Expression(value)]) { Type = IrType.Bool };
        case { Op: IrIntrinsicOp.EnumHasFlag, Arguments: [var value, IrConst flag] }:
          return this.HasBits(EnumOperations.Of(operation), this.Expression(value), flag.Value);
        case { Op: IrIntrinsicOp.EnumHasFlag }: {
          // The flag is named twice, so it is computed in front, and the value in front of it.
          var type = operation.Arguments[0].Type;
          var operands = this.Operands(operation.Arguments);
          if (operands[1] is not GoIdent)
            operands = [this.Settled(operands[0], type), this.Hoist(operands[1], type)];

          return new GoBinary(new GoBinary(operands[0], "&", operands[1]) { Type = type }, "==", operands[1]) { Type = IrType.Bool };
        }
        case { Op: IrIntrinsicOp.EnumNames or IrIntrinsicOp.EnumValues } when EnumOperations.Of(operation).Members.Count == 0:
          return this.EmptyArray(operation.Type);
        case { Op: IrIntrinsicOp.EnumNames }:
          return new GoComposite(this.TypeOf(operation.Type), [.. EnumOperations.Of(operation).Ordered.Select(member => this.Text(member.Name))]) { Type = operation.Type };
        case { Op: IrIntrinsicOp.EnumValues }: {
          var type = EnumOperations.Of(operation);
          return new GoComposite(this.TypeOf(operation.Type), [.. type.Ordered.Select(member => this.Literal(type.Underlying, member.Value))]) { Type = operation.Type };
        }
        default:
          return null;
      }
    }

    /// <summary>Whether a value has every bit of a constant: <c>v&amp;4 != 0</c> for a single one, <c>v&amp;3 == 3</c> for others.</summary>
    private GoExpr HasBits(IrEnumType type, GoExpr value, long bits) {
      var masked = new GoBinary(value, "&", this.Literal(type.Underlying, bits)) { Type = type.Underlying };
      return (BitOperations.IsPow2(type.Unsigned(bits)) ? Differs(masked, new GoInt(0)) : Same(masked, this.Literal(type.Underlying, bits))) with { Type = IrType.Bool };
    }

    /// <summary>
    /// The function that gives the text of an enum's values, made the first time it is needed: a <c>switch</c>
    /// over the members and behind it, for <c>[Flags]</c>, the members whose bits the value has, taken from the
    /// largest down and written in ascending order; the digits of a value that is neither.
    /// </summary>
    private string EnumText(IrEnumType type) {
      if (this._enumTexts.TryGetValue(type, out var name))
        return name;

      name = this.TakeHelper("plyTextOf" + this._types[type]);
      this._enumTexts[type] = name;
      var (value, rest, text) = (Name("v"), Name("rest"), Name("text"));
      var isSigned = type.Underlying.IsSigned;
      var digits = new GoReturn([Call(Member("strconv", isSigned ? "FormatInt" : "FormatUint"), this.Conversion(isSigned ? IrType.I64 : IrType.U64, value with { Type = type.Underlying }), new GoInt(10))]);
      var body = new List<GoStmt>();
      if (type.Members.Count > 0)
        body.Add(new GoSwitch(null, value, [.. type.Ordered.Select(member => new GoCaseClause([this.Literal(type.Underlying, member.Value)], [new GoReturn([this.Text(member.Name)])]))]));

      var flags = type.IsFlags ? type.Ordered.Where(member => type.Unsigned(member.Value) != 0).Reverse().ToList() : [];
      if (flags.Count > 0) {
        body.Add(new GoAssign([rest, text], ":=", [value, new GoString("")]));
        body.AddRange(flags.Select(flag => new GoIf(null, this.HasBits(type, rest, flag.Value), new GoBlock([
          new GoAssign([rest], "&^=", [this.Literal(type.Underlying, flag.Value)]),
          new GoAssign([text], "=", [new GoBinary(this.Text(", " + flag.Name), "+", text)])
        ]), null)));
        body.Add(new GoIf(null, new GoBinary(new GoBinary(rest, "==", new GoInt(0)), "&&", new GoBinary(text, "!=", new GoString(""))), new GoBlock([new GoReturn([new GoSliceExpr(text, new GoInt(2), null)])]), null));
      }

      body.Add(digits);
      this._generated.Add(new GoFuncDecl(name, new GoFuncType([new GoField(["v"], this.TypeOf(type.Underlying))], [new GoField([], Name("string"))]), new GoBlock(body)) { IsHelper = true });
      return name;
    }

    /// <summary>The function that tells whether a member of an enum has a value: a comparison with the ends of members without a gap, else a <c>switch</c>.</summary>
    private string EnumTest(IrEnumType type) {
      if (this._enumTests.TryGetValue(type, out var name))
        return name;

      name = this.TakeHelper("plyIs" + this._types[type]);
      this._enumTests[type] = name;
      var value = Name("v");
      var values = type.Members.Select(member => IrOperators.Number(type.Underlying, member.Value)).Distinct().Order().ToList();
      List<GoStmt> body = [];
      if (values.Count > 1 && values[^1] - values[0] == values.Count - 1) {
        var most = new GoBinary(value, "<=", Number(values[^1]));
        body.Add(new GoReturn([!type.Underlying.IsSigned && values[0] == 0 ? most : new GoBinary(new GoBinary(value, ">=", Number(values[0])), "&&", most)]));
      } else {
        if (values.Count > 0)
          body.Add(new GoSwitch(null, value, [new GoCaseClause([.. values.Select(Number)], [new GoReturn([Name("true")])])]));

        body.Add(new GoReturn([Name("false")]));
      }

      this._generated.Add(new GoFuncDecl(name, new GoFuncType([new GoField(["v"], this.TypeOf(type.Underlying))], [new GoField([], Name("bool"))]), new GoBlock(body)) { IsHelper = true });
      return name;

      static GoExpr Number(Int128 number) => number < 0 ? new GoUnary("-", new GoInt(-number)) : new GoInt(number);
    }

  }

}
