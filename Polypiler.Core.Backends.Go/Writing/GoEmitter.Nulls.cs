using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Strings and arrays that may be null (#2965). A place of a string that may be is a *string, which the
  // writer states as the optional string of the IR: a value is taken there as a cast to that type of what
  // already is a pointer, or as `some` of a string that never is null. Read as a string it is *x, whose
  // panic for nil is the IR's trap. A null array is the nil slice; its length needs a check, and so does what
  // indexes a row of an array of arrays that may be missing.
  private sealed partial class Writer {

    /// <summary>The type of a place of a string that may be <c>null</c>, which Go writes as <c>*string</c>.</summary>
    private static readonly IrType _nullableString = IrType.Optional(IrType.String);

    private GoNullness _nulls = GoNullness.Of(new IrModule("", []));

    /// <summary>The checks of an array for <c>nil</c>, by the type of its elements.</summary>
    private readonly Dictionary<IrType, string> _arrayChecks = [];

    /// <summary>The type of an array of strings that may be <c>null</c>, <c>[]*string</c> (#3123).</summary>
    private static readonly IrType _nullableStrings = IrType.Array(_nullableString);

    private static IrType PlaceType(IrType type, bool mayBeNull, bool holdsNulls) => holdsNulls ? _nullableStrings : mayBeNull && type.IsString ? _nullableString : type;

    /// <summary>The type of an array as Go holds it: <c>[]*string</c> for one of strings that may be <c>null</c>.</summary>
    private IrType ArrayType(IrExpr array) => this._nulls.HoldsNulls(this._function, array) ? _nullableStrings : array.Type;

    /// <summary>The type of a variable or parameter of a function: an optional string for a string that may be <c>null</c>.</summary>
    private IrType PlaceType(string function, IrLocal local) => PlaceType(local.Type, this._nulls.MayBeNull(function, local), this._nulls.HoldsNulls(function, local));

    /// <summary>The type of a variable of the function being written.</summary>
    private IrType PlaceType(IrLocal local) => this._stepped.Contains(local) ? IrType.Cursor(local.Type.Element!) : this.PlaceType(this._function, local);

    private IrType PlaceType(IrField field) => PlaceType(field.Type, this._nulls.MayBeNull(field), this._nulls.HoldsNulls(field));

    private IrType PlaceType(IrGlobal global) => PlaceType(global.Type, this._nulls.MayBeNull(global), this._nulls.HoldsNulls(global));

    /// <summary>The type of the result of a function.</summary>
    private IrType ResultType(IrFunction function) => PlaceType(function.ReturnType, this._nulls.GivesNull(function.Name), this._nulls.GivesNulls(function));

    /// <summary>Whether a string is held through a pointer where it is read from.</summary>
    private bool IsPointer(IrExpr value) => value.Type.IsString && this._nulls.IsNullable(this._function, value);

    /// <summary>Whether a string or an array may be <c>null</c> where it is evaluated.</summary>
    private bool MayBeNull(IrExpr value) => this._nulls.MayBeNull(this._function, value);

    /// <summary>A string as a place takes it that may hold <c>null</c>: the pointer it is, or <c>some</c> of a string that never is <c>null</c>.</summary>
    private IrExpr Nullable(IrExpr value) => value switch {
      IrNull => new IrNone(_nullableString),
      IrBlockValue block => new IrBlockValue(block.Body, this.Nullable(block.Value)),
      IrConditional choice when this.IsPointer(choice) => choice with { Type = _nullableString, WhenTrue = this.Nullable(choice.WhenTrue), WhenFalse = this.Nullable(choice.WhenFalse) },
      _ when this.IsPointer(value) => new IrCast(_nullableString, value),
      _ => new IrSome(value)
    };

    /// <summary>A string where Go has no <c>null</c> for one - an element, a member of a union, what a function value takes: refused where it may be <c>null</c>.</summary>
    private IrExpr NeverNull(IrExpr value) {
      if (this.MayBeNull(value))
        this.Inexpressible("a string that may be null where Go holds a string");

      return value;
    }

    /// <summary>The strings held through a pointer, read as strings, and the tests of strings and arrays for <c>null</c>; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Nulls(IrExpr expression) {
      switch (expression) {
        case IrBlockValue:
          return null;
        case IrCast { Value: { Type.IsString: true } value } cast when cast.Type == _nullableString:
          return this.Read(value) with { Type = _nullableString };
        case IrConditional { Type.IsString: true } choice when this.MayBeNull(choice):
          return new GoStar(this.Expression(this.Nullable(choice))) { Type = IrType.String };
        case IrNull { Type.IsArray: true }:
          return Name("nil") with { Type = this.ArrayType(expression) };
        // Read as a string, which panics; a place that takes null gets the pointer (Nullable).
        case IrNull { Type.IsString: true }:
          return new GoStar(Name("nil") with { Type = _nullableString }) { Type = IrType.String };
        case not IrNull and not IrConditional when this.IsPointer(expression):
          return new GoStar(this.Read(expression)) { Type = IrType.String };
        case IrIsNull { Value: { Type: { IsString: true } or { IsArray: true } } tested }:
          return this.IsNull(tested, "==");
        case IrReferenceEquals { Left: { Type: { IsString: true } or { IsArray: true } } left, Right: var right } when left is IrNull || right is IrNull:
          return this.IsNull(left is IrNull ? right : left, "==");
        case IrIntrinsic { Op: IrIntrinsicOp.StrEquals, Arguments: [var left, var right] }:
          return this.TextEquality(left, right, false);
        case IrUnary { Op: IrUnaryOp.LogicalNot, Operand: IrIntrinsic { Op: IrIntrinsicOp.StrEquals, Arguments: [var left, var right] } }:
          return this.TextEquality(left, right, true);
        default:
          return null;
      }
    }

    /// <summary>The test of a string or an array for <c>null</c>; of a string that never is the constant answer, behind what evaluating it does.</summary>
    private GoExpr? IsNull(IrExpr tested, string op) {
      if (tested is IrBlockValue block) {
        var statements = this.Statements(block.Body.Statements);
        this._prelude.AddRange(statements);
        return this.IsNull(block.Value, op);
      }

      if (tested is IrNull)
        return Name(op == "==" ? "true" : "false") with { Type = IrType.Bool };

      if (tested.Type.IsArray)
        return new GoBinary(this.Expression(tested), op, Name("nil")) { Type = IrType.Bool };

      if (this.IsPointer(tested))
        return new GoBinary(this.Expression(this.Nullable(tested)), op, Name("nil")) { Type = IrType.Bool };

      // An element of an array that stays one of strings, and a field of a struct.
      if (tested is IrArrayLoad or IrFieldLoad)
        return null;

      this._prelude.AddRange(tested is IrLocalRef ? [new GoAssign([Name("_")], "=", [this.Expression(tested)])] : this.Effect(tested).ToList());
      return Name(op == "==" ? "false" : "true") with { Type = IrType.Bool };
    }

    /// <summary>
    /// The equality of two strings, where <c>null</c> equals <c>null</c> alone: Go's <c>==</c> of two that
    /// hold a value, <c>x != nil &amp;&amp; *x == s</c> where one may be <c>null</c>, a helper where both may.
    /// </summary>
    private GoExpr? TextEquality(IrExpr left, IrExpr right, bool isNegated) {
      var op = isNegated ? "!=" : "==";
      if (left is IrNull || right is IrNull)
        return this.IsNull(left is IrNull ? right : left, op);

      var (first, second) = (this.MayBeNull(left), this.MayBeNull(right));
      if (first && second) {
        var both = this.CallHelper(GoHelpers.EqualText, IrType.Bool, this.Operands(this.Nullable(left), this.Nullable(right)));
        return isNegated ? Not(both) : both;
      }

      var operands = this.Operands(first ? this.Nullable(left) : left, second ? this.Nullable(right) : right);
      if (!first && !second)
        return new GoBinary(operands[0], op, operands[1]) { Type = IrType.Bool };

      var (pointer, text) = first ? (0, 1) : (1, 0);
      operands[pointer] = this.Named(operands[pointer], _nullableString);
      // The other string is evaluated whether the pointer is nil or not.
      if (this.Calls(first ? right : left) || this.ReadsState(first ? right : left))
        operands[text] = this.Hoist(operands[text], IrType.String);

      var test = new GoBinary(operands[pointer], op == "==" ? "!=" : "==", Name("nil")) { Type = IrType.Bool };
      operands[pointer] = new GoStar(operands[pointer]) { Type = IrType.String };
      return new GoBinary(test, isNegated ? "||" : "&&", new GoBinary(operands[0], op, operands[1]) { Type = IrType.Bool }) { Type = IrType.Bool };
    }

    /// <summary>An array whose length is taken: one that may be <c>null</c> through a check that panics, since the length of <c>nil</c> is 0.</summary>
    private GoExpr Measured(IrExpr array, GoExpr written) {
      if (!this.MayBeNull(array))
        return written;

      var held = this.ArrayType(array);
      var element = held.Element!;
      if (!this._arrayChecks.TryGetValue(element, out var name)) {
        name = this.TakeHelper($"plyNotNil{ReadableName(element)}s");
        this._arrayChecks[element] = name;
        var type = this.TypeOf(held);
        this._generated.Add(new GoFuncDecl(name, new GoFuncType([new GoField(["a"], type)], [new GoField([], type)]), new GoBlock([
          new GoIf(null, new GoBinary(Name("a"), "==", Name("nil")), new GoBlock([new GoExprStmt(Call(Name("panic"), new GoString(NullReference)))]), null),
          new GoReturn([Name("a")])
        ])) { IsHelper = true });
      }

      return new GoCall(Name(name), [written]) { Type = array.Type };
    }

    /// <summary>
    /// Whether an array whose element is read or written is asked for <c>null</c> first: a row that may be missing
    /// (#4523), and any array that may be where the module tells a null reference from an index outside the array.
    /// </summary>
    private bool IsMissing(IrExpr array) => array.Type.IsArray && (this._tellsNulls || array is IrArrayLoad) && this.MayBeNull(array);

    /// <summary>
    /// The operands of the read or store of an element, the array first: one that is asked for <c>null</c> goes through
    /// the check, behind what the index and the value call; any other stays as it is, since Go panics for the index.
    /// </summary>
    private GoExpr[] Indexed(params IrExpr[] operands) {
      var written = this.Operands(operands);
      if (this.IsMissing(operands[0]))
        written[0] = this.Measured(operands[0], this.InFront(operands, written)[0]);

      return written;
    }

    /// <summary>What a check of the first operand stands behind: every operand in a temporary where a later one calls something.</summary>
    private GoExpr[] InFront(IReadOnlyList<IrExpr> operands, GoExpr[] written) {
      if (operands.Skip(1).Any(this.Calls))
        for (var index = 0; index < written.Length; ++index)
          if (written[index] is not GoIdent && !IsUntyped(written[index]))
            written[index] = this.Hoist(written[index], operands[index].Type);

      return written;
    }

    /// <summary>The text of the panic of the IR's <c>NullReference</c> trap where Go has none of its own.</summary>
    private const string NullReference = "null reference";

    /// <summary>Refuses a function as a value whose type would say <c>*string</c> where the type of the function value says <c>string</c>.</summary>
    private GoExpr FunctionValue(string function) => this.AsFunctionValue(function, Name(this._functions[function]));

    /// <summary>What names a function or a method of an object as a value; refused like <see cref="FunctionValue"/>.</summary>
    private GoExpr AsFunctionValue(string function, GoExpr value) {
      if (this._byName.TryGetValue(function, out var named) && (this.ResultType(named) != named.ReturnType || named.Parameters.Any(parameter => this.PlaceType(function, parameter) != parameter.Type)))
        return this.Inexpressible($"the function value '{function}' of a string that may be null");

      return value;
    }

  }

}
