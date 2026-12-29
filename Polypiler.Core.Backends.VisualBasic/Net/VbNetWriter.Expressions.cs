using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  private const string Invariant = "System.Globalization.CultureInfo.InvariantCulture";

  private VnExpression Expression(IrExpr expression) {
    switch (expression) {
      case IrConst constant:
        return Literal(constant.Type, constant.Value);
      case IrStrConst text:
        return this.Text(text.Value);
      case IrBigConst constant:
        return this.BigConstant(constant.Value);
      case IrLocalRef reference:
        return new VnName(this.LocalName(reference.Local));
      case IrGlobalRef global:
        return this.Global(global.Global);
      case IrConstRef constant:
        return this.Outer(this._constants[constant.Constant.Name]);
      case IrUnary unary:
        return this.Unary(unary);
      case IrBinary binary:
        return this.Binary(binary);
      case IrConvert convert when convert.Type.IsBigInt || convert.Operand.Type.IsBigInt:
        return this.BigConvert(convert);
      case IrConvert convert:
        return this.Convert(convert.Operand.Type, convert.Type, this.Expression(convert.Operand), convert.Contract);
      case IrConditional conditional:
        return new VnTernary(this.Expression(conditional.Condition), this.Expression(conditional.WhenTrue), this.Expression(conditional.WhenFalse));
      case IrArrayLoad { Array.Type.IsView: true } load:
        return new VnInvoke(this.Helper(VbNetHelpers.ViewGet), [this.Expression(load.Array), this.Index(load.Index)]);
      case IrArrayLoad load:
        return new VnInvoke(this.Expression(load.Array), [this.Index(load.Index)]);
      case IrArrayLength length:
        return new VnMember(this.Expression(length.Array), "Length");
      case IrNewArray created:
        // A length outside Integer is -1 as an index, and an array of -1 elements an OverflowException.
        // A new element of a union is its first member's zero (#3015), which an Object's Nothing is not.
        var upper = created.Length is IrConst { Value: var count } ? Literal(IrType.I32, count - 1) : new VnBinary(this.Index(created.Length), "-", new VnLiteral("1"));
        var array = new VnNewArray(this.TypeName(created.Type.Element!), upper, []);
        return IrUnions.Fresh(created.Type.Element!) is { } fresh ? new VnInvoke(this.Helper(VbNetHelpers.Filled), [array, this.Expression(fresh)]) : array;
      case IrCall call:
        return new VnInvoke(this.Outer(this.FunctionName(call.Function)), [.. call.Arguments.Select(this.Stored)]);
      case IrMethodCall call:
        return this.MethodCall(call);
      case IrTypeTest test:
        return new VnTypeOf(this.Expression(test.Value), this.TypeName(test.Target));
      case IrCast cast:
        return Typed(this.Expression(cast.Value), this.TypeName(cast.Type));
      case IrAsCast cast:
        return new VnInvoke(new VnName("TryCast"), [this.Expression(cast.Value), new VnName(this.TypeName(cast.Type))]);
      case IrStep step:
        var stepKey = step.Type.IsFloat ? VbNetHelpers.Step(this.TypeName(step.Type))
          : step.Trap ? VbNetHelpers.StepChecked(this.TypeName(step.Type)) : this.Checks ? VbNetHelpers.StepWrapped(this.TypeName(step.Type)) : VbNetHelpers.Step(this.TypeName(step.Type));
        return new VnInvoke(this.Helper(stepKey),
          [this.StepPlace(step.Target), new VnLiteral(step.Increment ? "True" : "False"), new VnLiteral(step.Postfix ? "True" : "False")]);
      case IrStructNew created when created.Type.Declaration is IrStructType type && this._typeNames.ContainsKey(type):
        return new VnNew(this._typeNames[type], [.. created.Arguments.Select(this.Stored)]);
      case IrStructDefault created when created.Type.Declaration is IrStructType type && this._typeNames.ContainsKey(type):
        return new VnNew(this._typeNames[type], []);
      case IrFieldLoad load:
        return new VnMember(this.Expression(load.Target), this.MemberOf(load.Target, load.Field));
      case IrStructEquals { Left.Type.Declaration: { } type } equals when this._typeNames.ContainsKey(type):
        return new VnInvoke(this.Helper(VbNetHelpers.EqualsOf(this._typeNames[type])), [this.Expression(equals.Left), this.Expression(equals.Right)]);
      case IrIntrinsic intrinsic:
        return this.Intrinsic(intrinsic);
      case IrUnionOf or IrUnionTagOf or IrUnionValue:
        return this.Union(expression);
      case IrBind bind:
        return new VnInvoke(this.Helper(VbNetHelpers.Bind), [new VnName(this.LocalName(bind.Local)), this.Expression(bind.Value)]);
      case IrThrowExpression thrown:
        return new VnInvoke(new VnName($"{this.HelperName(VbNetHelpers.Throw)}(Of {this.TypeName(thrown.Type)})"), [this.Expression(thrown.Exception)]);
      case IrNew { Type.ClassType: { } made } created when this._typeNames.TryGetValue(made, out var record):
        return new VnNew(record, [.. created.Arguments.Select(argument => this.Argument(argument, this.HasOverloads(made)))]);
      case IrNew created when created.Type.Declaration is IrClassType { IsLibrary: true } type:
        return new VnNew(this.ClassName(type), [.. created.Arguments.Select(this.Expression)]);
      case IrNull:
        return new VnLiteral("Nothing");
      case IrIsNull test:
        return new VnBinary(this.Expression(test.Value), "Is", new VnLiteral("Nothing"));
      case IrLambda or IrFunctionRef or IrBoundMethod:
        return new VnNew(this.TypeName(expression.Type), [this.Untyped(expression)]);
      case IrInvoke invocation:
        return this.Invocation(invocation);
      case IrReferenceEquals { Left.Type.IsFunction: true } equals:
        // Two delegates of one procedure are one function value: the operator compares what they call.
        return new VnBinary(this.Expression(equals.Left), "=", this.Expression(equals.Right));
      case IrReferenceEquals equals:
        return new VnBinary(this.Expression(equals.Left), "Is", this.Expression(equals.Right));
      case IrNone or IrSome or IrIsNone or IrUnwrap or IrCoalesce:
        return this.Optional(expression);
      case IrCollection operation:
        return this.Collection(operation);
      case IrHost operation:
        return this.Host(operation);
      default:
        return this.Inexpressible(expression.GetType().Name[2..]);
    }
  }

  /// <summary>The Visual Basic name of a function of the module; a member of a class, which the module cannot declare, is refused.</summary>
  private string FunctionName(string function) {
    if (this._functions.TryGetValue(function, out var name))
      return name;

    this.Refuse(VisualBasicEmitter.InexpressibleDescriptor, $"the call of '{function}', which the module does not define");
    return VbNetNaming.Valid(function, "Function");
  }

  /// <summary>
  /// A literal of a type in the form Visual Basic reads with that type: a suffix for <c>Short</c>,
  /// <c>UShort</c>, <c>UInteger</c>, <c>Long</c>, <c>ULong</c> and <c>Single</c>, a conversion for
  /// <c>Byte</c> and <c>SByte</c>, which have none, the smallest signed values in hexadecimal, whose
  /// decimal digits alone do not fit, and the special floating-point values by their names.
  /// </summary>
  internal static VnExpression Literal(IrType type, long value) {
    switch (type.Kind) {
      case IrTypeKind.Bool:
        return new VnLiteral(value != 0 ? "True" : "False");
      case IrTypeKind.I8:
        return new VnInvoke(new VnName("CSByte"), [new VnLiteral(Decimal(value))]);
      case IrTypeKind.U8:
        return new VnInvoke(new VnName("CByte"), [new VnLiteral(Decimal(value))]);
      case IrTypeKind.I16:
        return new VnLiteral(value == short.MinValue ? "&H8000S" : Decimal(value) + "S");
      case IrTypeKind.U16:
        return new VnLiteral(Decimal(value) + "US");
      case IrTypeKind.I32:
        return new VnLiteral(value == int.MinValue ? "&H80000000" : Decimal(value));
      case IrTypeKind.F32 or IrTypeKind.F64:
        return FloatLiteral(type, IrOperators.Float(type, value));
      case IrTypeKind.U32:
        return new VnLiteral(((uint)value).ToString(CultureInfo.InvariantCulture) + "UI");
      case IrTypeKind.I64:
        return new VnLiteral(value == long.MinValue ? "&H8000000000000000L" : Decimal(value) + "L");
      default:
        return new VnLiteral(((ulong)value).ToString(CultureInfo.InvariantCulture) + "UL");
    }
  }

  private static string Decimal(long value) => value.ToString(CultureInfo.InvariantCulture);

  private static VnExpression FloatLiteral(IrType type, double value) {
    var single = type.Representation == IrType.F32;
    var name = single ? "Single" : "Double";
    if (double.IsNaN(value))
      return new VnLiteral(name + ".NaN");
    if (double.IsInfinity(value))
      return new VnLiteral(name + (value > 0 ? ".PositiveInfinity" : ".NegativeInfinity"));
    if (value == 0 && double.IsNegative(value))
      return new VnLiteral(single ? "CSng(System.BitConverter.Int64BitsToDouble(&H8000000000000000L))" : "System.BitConverter.Int64BitsToDouble(&H8000000000000000L)", false);

    var text = single ? ((float)value).ToString("R", CultureInfo.InvariantCulture) : value.ToString("R", CultureInfo.InvariantCulture);
    if (!text.Contains('.', StringComparison.Ordinal) && !text.Contains('E', StringComparison.Ordinal))
      text += ".0";
    return new VnLiteral(single ? text + "F" : text);
  }

  /// <summary>Whether the file names a member of <c>Microsoft.VisualBasic</c>, which it then imports.</summary>
  private bool _importsConstants;

  /// <summary>
  /// A string (#3631): a literal of its printable ASCII characters, line breaks and tabs by their names
  /// (<c>vbLf</c>) and every other UTF-16 code unit as <c>ChrW(n)</c>, joined by <c>&amp;</c>, which is a
  /// constant expression. One <c>ChrW(n)</c> alone is a <c>Char</c>, which selects other overloads than a string.
  /// </summary>
  /// <param name="value">The string.</param>
  /// <param name="isElement">Whether it is an element of an array of strings, to which a <c>Char</c> widens.</param>
  private VnExpression Text(string value, bool isElement = false) {
    var parts = new List<VnExpression>();
    var run = new StringBuilder();
    for (var index = 0; index < value.Length; ++index) {
      var c = value[index];
      if (c is >= ' ' and <= '~') {
        run.Append(c);
        continue;
      }

      if (run.Length > 0)
        parts.Add(new VnString(run.ToString()));
      run.Clear();
      this._importsConstants = true;
      switch (c) {
        case '\r' when index + 1 < value.Length && value[index + 1] == '\n':
          parts.Add(new VnName("vbCrLf"));
          ++index;
          break;
        case '\r':
          parts.Add(new VnName("vbCr"));
          break;
        case '\n':
          parts.Add(new VnName("vbLf"));
          break;
        case '\t':
          parts.Add(new VnName("vbTab"));
          break;
        default:
          parts.Add(new VnInvoke(new VnName("ChrW"), [new VnLiteral(((int)c).ToString(CultureInfo.InvariantCulture))]));
          break;
      }
    }

    if (run.Length > 0 || parts.Count == 0)
      parts.Add(new VnString(run.ToString()));
    return parts is [VnInvoke single] && !isElement ? new VnInvoke(new VnName("CStr"), [single]) : parts.Aggregate((left, right) => new VnBinary(left, "&", right));
  }

  private VnExpression Unary(IrUnary unary) {
    var operand = this.Expression(unary.Operand);
    return unary.Op switch {
      IrUnaryOp.LogicalNot or IrUnaryOp.BitNot => new VnUnary("Not", operand),
      IrUnaryOp.NegateChecked when this.Checks => new VnUnary("-", operand),
      IrUnaryOp.NegateChecked => new VnInvoke(this.Helper(VbNetHelpers.NegateChecked(this.TypeName(unary.Type))), [operand]),
      IrUnaryOp.Negate when this.Checks && unary.Type.IsInteger => new VnInvoke(this.Helper(VbNetHelpers.NegateWrapping(this.TypeName(unary.Type))), [operand]),
      _ => new VnUnary("-", operand)
    };
  }

  private VnExpression Binary(IrBinary binary) {
    if (binary.Op is IrBinaryOp.Equal or IrBinaryOp.NotEqual && binary.Left.Type.IsUnion)
      return this.UnionEquality(binary);
    if (binary is { Type.IsInteger: true, Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked, Right: IrConst { Value: 0 } })
      return this.Expression(binary.Left);

    var (first, second) = Compared(binary);
    var left = this.Expression(first);
    var right = this.Expression(second);
    var type = binary.Left.Type;
    var name = this.TypeName(type);
    switch (binary.Op) {
      // With integer checks on the operators trap, and the wrapping ones are written out.
      case IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked when this.Checks:
        return new VnBinary(left, binary.Op == IrBinaryOp.AddChecked ? "+" : binary.Op == IrBinaryOp.SubtractChecked ? "-" : "*", right);
      case IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply when this.Checks && type.IsInteger:
        return new VnInvoke(this.Helper(VbNetHelpers.Wrapping(binary.Op, name)), [left, right]);
      case IrBinaryOp.ShiftRightLogical when type.IsSigned && this.Checks:
        return new VnInvoke(this.Helper(VbNetHelpers.ShiftRightUnsigned(name)), [left, right]);
      case IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked:
        return new VnInvoke(this.Helper(VbNetHelpers.Checked(binary.Op, name)), [left, right]);
      case IrBinaryOp.Divide:
        return new VnBinary(left, type.IsFloat || type.IsBigInt ? "/" : "\\", right);
      case IrBinaryOp.ShiftRightLogical when type.IsSigned:
        var unsigned = type.IsLong ? "CULng" : "CUInt";
        return new VnInvoke(new VnName(type.IsLong ? "CLng" : "CInt"), [new VnBinary(new VnInvoke(new VnName(unsigned), [left]), ">>", right)]);
      default:
        return new VnBinary(left, Operator(binary.Op), right);
    }
  }

  private static string Operator(IrBinaryOp op) => op switch {
    IrBinaryOp.Add => "+",
    IrBinaryOp.Subtract => "-",
    IrBinaryOp.Multiply => "*",
    IrBinaryOp.Remainder => "Mod",
    IrBinaryOp.And => "And",
    IrBinaryOp.Or => "Or",
    IrBinaryOp.Xor => "Xor",
    IrBinaryOp.ShiftLeft => "<<",
    IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical => ">>",
    IrBinaryOp.Equal => "=",
    IrBinaryOp.NotEqual => "<>",
    IrBinaryOp.Less => "<",
    IrBinaryOp.LessOrEqual => "<=",
    IrBinaryOp.Greater => ">",
    IrBinaryOp.GreaterOrEqual => ">=",
    IrBinaryOp.LogicalAnd => "AndAlso",
    _ => "OrElse"
  };

  /// <summary>The conversion function of a numeric type: <c>CInt</c>, <c>CULng</c>, <c>CDbl</c>, ….</summary>
  internal static string Conversion(IrType type) => type.Kind switch {
    IrTypeKind.I8 => "CSByte",
    IrTypeKind.U8 => "CByte",
    IrTypeKind.I16 => "CShort",
    IrTypeKind.U16 => "CUShort",
    IrTypeKind.I32 => "CInt",
    IrTypeKind.U32 => "CUInt",
    IrTypeKind.I64 => "CLng",
    IrTypeKind.U64 => "CULng",
    IrTypeKind.F32 => "CSng",
    _ => "CDbl"
  };

  /// <summary>The signed integer type of a width in bits.</summary>
  private static IrType Signed(int bits) => bits switch {
    8 => IrType.I8,
    16 => IrType.I16,
    32 => IrType.I32,
    _ => IrType.I64
  };

  /// <summary>The unsigned integer type of a width in bits.</summary>
  private static IrType Unsigned(int bits) => bits switch {
    8 => IrType.U8,
    16 => IrType.U16,
    32 => IrType.U32,
    _ => IrType.U64
  };

  /// <summary>
  /// A numeric conversion. To floating point it is the conversion function. From floating point a
  /// saturating one is <c>PlySat…</c> and a trapping one <c>PlyFix…</c>. Between integers, where
  /// <c>RemoveIntegerChecks</c> makes the conversion functions keep the low bits, a wrapping one is
  /// the function - a signed value widened to an unsigned type first sign-extended in the signed type
  /// of the target's width - and a trapping one that may lose the value is <c>PlyChk…</c>.
  /// </summary>
  private VnExpression Convert(IrType from, IrType to, VnExpression value, IrConversion contract) {
    if (from.Kind == to.Kind)
      return value;

    VnInvoke Call(string function, VnExpression operand) => new(new VnName(function), [operand]);
    if (to.IsFloat)
      return Call(Conversion(to), value);
    if (from.IsFloat) {
      var wide = from == IrType.F32 ? Call("CDbl", value) : value;
      return new VnInvoke(this.Helper(contract == IrConversion.Trap ? VbNetHelpers.Fix(Scalar(to)!) : VbNetHelpers.Saturate(Scalar(to)!)), [wide]);
    }

    if (IrOperators.Contains(to, from))
      return Call(Conversion(to), value);
    if (contract == IrConversion.Trap)
      return new VnInvoke(this.Helper(VbNetHelpers.Check(Scalar(to)!)), [Call("CDec", value)]);
    // With integer checks on the conversion functions trap: the low bits are taken from the value's two's complement.
    if (this.Checks)
      return new VnInvoke(this.Helper(VbNetHelpers.Wrap(Scalar(to)!)), [from.IsSigned ? new VnInvoke(this.Helper(VbNetHelpers.Bits), [Call("CLng", value)]) : Call("CULng", value)]);

    return from.IsSigned && !to.IsSigned && to.Bits > from.Bits
      ? Call(Conversion(to), Call(Conversion(Signed(to.Bits)), value))
      : Call(Conversion(to), value);
  }

}
