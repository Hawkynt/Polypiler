using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>The statements an expression needs before it: Go has no conditional expression and no step as a value.</summary>
    private List<GoStmt> _prelude = [];

    /// <summary>Writes an expression with a prelude of its own: the value and the statements it needs before it.</summary>
    private (GoExpr Value, List<GoStmt> Prelude) Capture(IrExpr expression) {
      var saved = this._prelude;
      this._prelude = [];
      try {
        var value = this.Expression(expression);
        return (value, this._prelude);
      } finally {
        this._prelude = saved;
      }
    }

    private static GoIdent Name(string name) => new(name);

    private static GoSelector Member(string package, string name) => new(new GoIdent(package), name);

    private static GoCall Call(GoExpr callee, params GoExpr[] arguments) => new(callee, arguments);

    /// <summary>A conversion to a Go type.</summary>
    private GoCall Conversion(IrType type, GoExpr value) => new(this.TypeOf(type), [Wrapped(type, value) ?? Length(value)]) { Type = type };

    /// <summary>
    /// An integer constant as an integer type that does not hold it holds it (#4512): Go converts a constant exactly and
    /// refuses <c>uint32(-1)</c> and <c>uint32(int32(-1))</c>. <see langword="null"/> for one that fits and for anything else.
    /// </summary>
    private static GoExpr? Wrapped(IrType type, GoExpr value) {
      if (!type.IsInteger)
        return null;

      var constant = value is GoCall { Type: { IsInteger: true }, Callee: GoIdent, Arguments: [GoInt or GoUnary { Op: "-", Operand: GoInt }] } converted ? converted.Arguments[0] : value;
      BigInteger number;
      switch (constant) {
        case GoInt { Value: var positive }:
          number = positive;
          break;
        case GoUnary { Op: "-", Operand: GoInt { Value: var negated } }:
          number = -negated;
          break;
        default:
          return null;
      }

      var size = BigInteger.One << type.Bits;
      var least = type.IsSigned ? -(size >> 1) : BigInteger.Zero;
      if (number >= least && number < least + size)
        return null;

      var wrapped = BigInteger.Remainder(number - least, size);
      wrapped += (wrapped.Sign < 0 ? size : BigInteger.Zero) + least;
      return wrapped.Sign < 0 ? new GoUnary("-", new GoInt(-wrapped)) : new GoInt(wrapped);
    }

    /// <summary>Whether an expression of the tree is an untyped constant of Go: a literal, or a unary minus in front of one.</summary>
    private static bool IsUntyped(GoExpr expression) => expression is GoInt or GoFloat or GoUnary { Operand: GoInt or GoFloat };

    /// <summary>Whether an expression of the tree is a constant of Go, which no statement changes: an untyped one, a text, <c>nil</c>, which gives a variable no type (#3068), or a truth value.</summary>
    private static bool IsConstant(GoExpr expression) => IsUntyped(expression) || expression is GoString or GoIdent { Name: "nil" or "true" or "false" };

    /// <summary>An expression with the Go type of its IR type also where Go would give a constant another: an untyped literal is converted.</summary>
    private GoExpr Typed(GoExpr expression, IrType type) => IsUntyped(expression) ? this.Conversion(type, expression) : expression;

    /// <summary>Whether a variable of a type is declared with the type: a union written as an interface, whose value would give <c>:=</c> the type of a member, or an interface or <c>any</c>, whose value may be written as what it holds.</summary>
    private static bool NeedsDeclaredType(IrType type) => type.InterfaceType is not null || type.IsVariant || IsRoot(type) || (type.UnionType is { } union && !IsTaggedStruct(union));

    /// <summary>A temporary of the function, declared with its value in the prelude.</summary>
    private GoIdent Hoist(GoExpr value, IrType type) {
      var name = this.Temporary();
      this._prelude.Add(IsUntyped(value) || NeedsDeclaredType(type)
        ? new GoVarStmt(new GoValueSpec([name], this.TypeOf(type), [value]))
        : new GoAssign([Name(name)], ":=", [value]));
      return Name(name);
    }

    /// <summary>
    /// Writes an expression. One whose operands are all constants is folded first, with the IR's own
    /// semantics, since Go evaluates a constant expression exactly at compile time and refuses one that
    /// overflows its type or divides by zero.
    /// </summary>
    private GoExpr Expression(IrExpr expression) {
      if (this._found.TryGetValue(expression, out var found))
        return found;

      if (expression is IrUnary or IrBinary or IrConvert && IsConstant(expression) && Fold(this._module, expression) is { } folded)
        expression = folded;

      var written = this.Kept(expression, this.Written(expression));
      return written.Type is null ? written with { Type = expression.Type } : written;
    }

    private GoExpr Written(IrExpr expression) => this.Nulls(expression) ?? this.Read(expression);

    /// <summary>Writes an expression as Go reads it: a string held through a pointer as the pointer.</summary>
    private GoExpr Read(IrExpr expression) {
      return expression switch {
        IrConst constant => this.Literal(constant.Type, constant.Value),
        IrStrConst text => this.Text(text.Value),
        IrBigConst integer => this.Big(integer.Value),
        IrConstRef reference => Name(this._constants[reference.Constant.Name]),
        IrLocalRef { Local: var list } when this._slices.Contains(list) => new GoUnary("&", Name(this.LocalName(list))),
        IrLocalRef { Local: var kept } when this._stepped.Contains(kept) => this.CallHelper(GoHelpers.Remaining, kept.Type, Name(this.LocalName(kept))),
        IrLocalRef local => Name(this.LocalName(local.Local)),
        IrGlobalRef global => Name(this._globals[global.Global]),
        IrUnary unary => this.Unary(unary),
        IrBinary binary => this.Binary(binary),
        IrConvert conversion => this.Convert(conversion),
        IrConditional choice => this.Conditional(choice),
        IrArrayLoad load => this.Load(load),
        IrArrayLength length => this.Conversion(IrType.I32, Call(Name("len"), this.Measured(length.Array, this.Expression(length.Array)))),
        IrNewArray { Type.Element.IsBigInt: true } creation => this.CallHelper(GoHelpers.NewBigs, creation.Type, new GoCall(Name("int"), [this.Expression(creation.Length)])),
        IrNewArray creation => this.ArrayMade(creation),
        IrCall call => this.CallOf(call),
        IrStep step => this.Step(step),
        IrStructNew creation => this.StructNew(creation),
        IrStructDefault value => new GoComposite(this.TypeOf(value.Type), []) { Type = value.Type },
        IrFieldLoad load when !IsOfLibraryException(load) => new GoSelector(this.Struct(load.Target), this.FieldName(load.Field)) { Type = load.Type },
        IrStructEquals equality => this.StructEquals(equality),
        IrGenericEquals equality => this.GenericEquals(equality),
        IrGenericCompare order => this.GenericCompare(order),
        IrIntrinsic intrinsic => this.Intrinsic(intrinsic),
        IrLambda lambda => this.Lambda(lambda),
        IrInvoke invoke => this.Invoke(invoke),
        IrArraySequence sequence => this.ArraySequence(sequence),
        IrCursor { Op: IrCursorOp.Open or IrCursorOp.MoveNext or IrCursorOp.Current } operation => this.Cursor(operation),
        IrRef reference => this.Address(reference),
        IrRefLoad load => this.Through(load.Reference),
        IrFunctionRef reference when this._functions.ContainsKey(reference.Function) => this.FunctionValue(reference.Function),
        IrBind bind => this.Bind(bind),
        IrBlockValue block => this.BlockValue(block),
        IrNull { Type.IsFunction: true } => Name("nil"),
        IrThrowExpression thrown => this.Thrown(thrown),
        IrHost operation => this.Host(operation),
        _ => this.Optional(expression) ?? this.Union(expression) ?? this.Variant(expression) ?? this.Exceptions(expression) ?? this.Objects(expression) ?? this.Lists(expression) ?? this.Inexpressible(expression switch {
          IrNull missing => $"Null of {missing.Type}",
          IrIsNull test => $"IsNull of {test.Value.Type}",
          _ => KindOf(expression)
        })
      };
    }

    /// <summary>Whether an expression is made of constants and the operators Go folds at compile time.</summary>
    private static bool IsConstant(IrExpr expression) => expression switch {
      IrConst or IrStrConst or IrBigConst => true,
      IrConstRef reference => !reference.Constant.Type.IsArray,
      IrUnary unary => IsConstant(unary.Operand),
      // The value of a long shift is not worth its digits, nor the time to find them.
      IrBinary { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight, Left.Type.IsBigInt: true } shift => IsConstant(shift.Left) && shift.Right is IrConst { Value: > -MostFoldedBits and < MostFoldedBits },
      IrBinary binary => IsConstant(binary.Left) && IsConstant(binary.Right),
      IrConvert conversion => (conversion.Type.IsNumeric || conversion.Type.IsBigInt || conversion.Type.Representation == IrType.Bool) && IsConstant(conversion.Operand),
      _ => false
    };

    /// <summary>The value of a constant expression as the interpreter computes it, or <see langword="null"/> where it traps or is no number, truth value or string.</summary>
    private static IrExpr? Fold(IrModule module, IrExpr expression) {
      var function = new IrFunction("fold", true, expression.Type, [], [], new IrBlock([new IrReturn(expression)]));
      object? value;
      try {
        value = IrInterpreter.Call(module with { Functions = [function], Globals = [], Implementations = [], Initializer = null }, "fold", []);
      } catch (IrTrapException) {
        return null;
      }

      var type = expression.Type;
      return value switch {
        bool truth => new IrConst(IrType.Bool, truth ? 1 : 0),
        string text => new IrStrConst(text),
        BigInteger integer when integer.GetBitLength() <= MostFoldedBits => new IrBigConst(integer),
        float single => new IrConst(type, IrOperators.Bits(type, single)),
        double number => new IrConst(type, IrOperators.Bits(type, number)),
        sbyte or byte or short or ushort or int or uint or long or char => new IrConst(type, IrOperators.Wrap(type, System.Convert.ToInt64(value, CultureInfo.InvariantCulture))),
        ulong word => new IrConst(type, unchecked((long)word)),
        _ => null
      };
    }

    /// <summary>A constant of a type as Go writes it: a literal, or the call of <c>math</c> that makes an infinity, a NaN or the negative zero.</summary>
    private GoExpr Literal(IrType type, long value) {
      if (type.Representation == IrType.Bool)
        return new GoIdent(value != 0 ? "true" : "false") { Type = type };

      if (type.IsFloat)
        return this.FloatLiteral(type, value);

      if (!type.IsInteger) {
        this.Refuse(TypeUnsupportedDescriptor, $"type '{type}' has no Go representation in profile '{profile.Name}'");
        return Name("nil");
      }

      if (type.IsSigned)
        return value < 0
          ? new GoUnary("-", new GoInt(-(BigInteger)value)) { Type = type }
          : new GoInt(value) { Type = type };

      var unsigned = type.Representation == IrType.U64 ? (ulong)value : (ulong)value & (ulong)IrOperators.Maximum(type);
      return new GoInt(unsigned, unsigned >= 0x10000) { Type = type };
    }

    private GoExpr FloatLiteral(IrType type, long bits) {
      var number = IrOperators.Float(type, bits);
      GoExpr Single(GoExpr value) => type.Representation == IrType.F32 ? this.Conversion(IrType.F32, value) : value;
      if (double.IsNaN(number))
        return type.Representation == IrType.F32
          ? new GoCall(Member("math", "Float32frombits"), [new GoInt((uint)bits, true)]) { Type = type }
          : new GoCall(Member("math", "Float64frombits"), [new GoInt((ulong)bits, true)]) { Type = type };

      if (double.IsInfinity(number))
        return Single(Call(Member("math", "Inf"), number > 0 ? new GoInt(1) : new GoUnary("-", new GoInt(1))));

      if (number == 0 && double.IsNegative(number))
        return Single(Call(Member("math", "Copysign"), new GoInt(0), new GoUnary("-", new GoInt(1))));

      var magnitude = Math.Abs(number);
      var text = (type.Representation == IrType.F32 ? ((float)magnitude).ToString("R", CultureInfo.InvariantCulture) : magnitude.ToString("R", CultureInfo.InvariantCulture))
        .Replace("E", "e", StringComparison.Ordinal);
      // An integral number keeps a point, so that the literal reads as a floating-point one.
      if (!text.Contains('.') && !text.Contains('e'))
        text += ".0";

      GoExpr literal = new GoFloat(text) { Type = type };
      return number < 0 ? new GoUnary("-", literal) { Type = type } : literal;
    }

    /// <summary>A string literal; a lone surrogate has no form in a Go string, which holds UTF-8.</summary>
    private GoExpr Text(string value) {
      for (var index = 0; index < value.Length; ++index)
        if (char.IsSurrogate(value[index])) {
          if (char.IsHighSurrogate(value[index]) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1])) {
            ++index;
            continue;
          }

          this.Refuse(InexpressibleDescriptor, "a string with a lone surrogate cannot be written as a Go string");
          break;
        }

      return new GoString(value) { Type = IrType.String };
    }

    /// <summary>
    /// The operands of a node, left to right, in the order the IR evaluates them: Go evaluates the
    /// calls of an expression in lexical order, but not the reads of an element, a field or a global
    /// around them, nor the statements an operand needs. Where a later operand calls or needs
    /// statements, an earlier one that reads what that could change, or may panic in front of what it does, is taken
    /// into a temporary first (<see cref="IsSeenBy"/>, <see cref="IsOrdered"/>), as is one that reads a variable a closure
    /// writes in front of any call (#3718), unless it is a call itself, and as is one that may not swap with a later one
    /// that is taken into a temporary (#4420); a variable that none of them writes is read where it stands.
    /// </summary>
    private GoExpr[] Operands(params IReadOnlyList<IrExpr> operands) {
      var written = operands.Select(this.Capture).ToArray();
      var results = new GoExpr[operands.Count];
      var waits = new bool[operands.Count];
      // From the last to the first: one that is taken into a temporary passes those in front of it that are not.
      for (var index = operands.Count - 1; index >= 0; --index) {
        var value = written[index].Value;
        var later = Enumerable.Range(index + 1, operands.Count - index - 1);
        waits[index] = !IsConstant(value) && operands[index] is not IrConst and not IrConstRef && !this.IsFixed(operands[index])
          && (IsPassed(operands, index) || (value is GoIdent && operands[index] is IrLocalRef { Local: { Type.IsStruct: false } local }
            ? later.Any(next => this.MayWrite(operands[next], local))
            : (!this.IsCalled(operands[index]) && ReadBy(operands[index]).Any(this._shared.Contains) && later.Any(next => this.Calls(operands[next]))) || later.Any(next => (waits[next] || written[next].Prelude.Count > 0) && this.IsOrdered(operands[index], operands[next])) || (this.ReadsState(operands[index]) && later.Any(next => this.Calls(operands[next]) && this.IsSeenBy(operands[index], operands[next])))));
      }

      for (var index = 0; index < operands.Count; ++index) {
        this._prelude.AddRange(written[index].Prelude);
        results[index] = waits[index] ? this.Hoist(written[index].Value, operands[index].Type) : written[index].Value;
      }

      return results;
    }

    /// <summary>Whether evaluating an expression may give a variable another value: by a step, an assignment, a call it is passed to by reference, or the call of what may run a closure that writes it.</summary>
    private bool MayWrite(IrExpr expression, IrLocal local)
      => IrTree.Nodes(expression).Any(node => node switch {
        IrStep { Target: IrLocalRef stepped } => stepped.Local == local,
        IrBind bind => bind.Local == local,
        IrBlockValue block => Writes(block.Body, local),
        IrCall call => PassedBy(call).Contains(local),
        _ => false
      }) || (this._shared.Contains(local) && this.Calls(expression));

    /// <summary>Whether a block itself gives a variable another value, its closures aside.</summary>
    private static bool Writes(IrBlock body, IrLocal local) => IrTreeStatements(body).Any(statement => statement switch {
      IrDeclare declaration => declaration.Local == local,
      IrAssign assignment => assignment.Local == local,
      IrForEachCollection loop => loop.Element == local || loop.Value == local,
      IrForEachSequence loop => loop.Element == local,
      _ => false
    }) || IrTree.Nodes(body).Any(node => (node is IrStep { Target: IrLocalRef stepped } && stepped.Local == local) || (node is IrBind bind && bind.Local == local) || (node is IrCall call && PassedBy(call).Contains(local)));

    /// <summary>Whether an expression calls a function of the module, the host or a helper that may trap: what could change state or trap before an earlier read.</summary>
    private bool Calls(IrExpr expression) => IrTree.Nodes(expression).Any(node => node switch {
      IrCall or IrMethodCall or IrStep or IrInvoke or IrBind or IrHost => true,
      IrNew created => this._makers.ContainsKey(created.Constructor.Function),
      IrCollection { Op: IrCollectionOp.MapGet } => !this._found.ContainsKey(node),
      IrCollection { Op: IrCollectionOp.ListGet } read => this.IsTold(read),
      IrCollection operation => IrCollections.Kind(operation.Op) != IrTypeKind.List && IrCollections.Mutates(operation.Op),
      IrBinary { Op: IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked or IrBinaryOp.Divide or IrBinaryOp.Remainder } binary => (binary.Left.Type.IsInteger || binary.Left.Type.IsBigInt) && !this._fitting.ContainsKey(binary),
      IrUnary { Op: IrUnaryOp.NegateChecked } => !this._fitting.ContainsKey(node),
      IrConvert { Contract: not IrConversion.Wrap } => !this._exact.ContainsKey(node) && !this._indexes.Contains(node) && !this._fitting.ContainsKey(node),
      IrIntrinsic operation => ChangesElements(operation) || (this._tellsLists && operation.Arguments is [{ Type.IsList: true }, ..]) || IsStreamCall(operation) || (MayLeaveView(operation) && !this._parts.ContainsKey(operation)) || (operation.Op == IrIntrinsicOp.ViewOf && this.MayBeNull(operation.Arguments[0])),
      IrArrayLength length => this.MayBeNull(length.Array),
      IrArrayLoad load => this.IsMissing(load.Array),
      IrBoundMethod { Receiver: { } receiver } => !this.IsObject(receiver),
      IrCast { Type.IsObject: true } cast => !cast.Value.Type.IsAssignableTo(cast.Type),
      _ => false
    });

    /// <summary>Whether an expression reads something a call could change, or traps where it reads: an element, a field, a global, a list, a view, what a reference names, a byte of a string, the method of an interface.</summary>
    private bool ReadsState(IrExpr expression) => IrTree.Nodes(expression).Any(node => this.IsOfBytes(node) || node is IrBoundMethod { Receiver.Type.ClassType: null } or IrArrayLoad or IrFieldLoad or IrGlobalRef or IrArrayLength or IrRefLoad || (node is IrCollection && !this._found.ContainsKey(node)) || (node is IrIntrinsic operation && ReadsElements(operation))
        // The order of a panic of an operator and a call is open in Go (#3856).
        || (node is IrBinary division && (this._remainders.ContainsKey(division) || (this._fitting.TryGetValue(division, out var isNeverZero) && !isNeverZero && this.NeverOverflows(division)))));

    private GoExpr Unary(IrUnary unary) {
      if (unary.Type.IsBigInt)
        return NewBig(unary.Op == IrUnaryOp.BitNot ? "Not" : "Neg", this.Expression(unary.Operand));

      switch (unary.Op) {
        case IrUnaryOp.NegateChecked when unary.Type.IsInteger && !this._fitting.ContainsKey(unary):
          return this.CallHelper(GoHelpers.Negated(unary.Type), unary.Type, this.Expression(unary.Operand));
        case IrUnaryOp.Negate or IrUnaryOp.NegateChecked:
          return new GoUnary("-", this.Expression(unary.Operand)) { Type = unary.Type };
        case IrUnaryOp.BitNot:
          return new GoUnary("^", this.Expression(unary.Operand)) { Type = unary.Type };
        default:
          return Not(this.Expression(unary.Operand));
      }
    }

    /// <summary>The negation of a truth value: a comparison of integers or truth values reversed, a negation removed, otherwise <c>!</c>.</summary>
    private static GoExpr Not(GoExpr value) {
      if (value is GoUnary { Op: "!" } negation)
        return negation.Operand;

      if (value is GoBinary { Left.Type: { IsFloat: false } } comparison && comparison.Left.Type is not null
        && Reversed(comparison.Op) is { } reversed)
        return comparison with { Op = reversed };

      return new GoUnary("!", value) { Type = IrType.Bool };
    }

    private static string? Reversed(string op) => op switch {
      "==" => "!=",
      "!=" => "==",
      "<" => ">=",
      ">=" => "<",
      ">" => "<=",
      "<=" => ">",
      _ => null
    };

    private static string? OperatorOf(IrBinaryOp op) => op switch {
      IrBinaryOp.Add => "+",
      IrBinaryOp.Subtract => "-",
      IrBinaryOp.Multiply => "*",
      IrBinaryOp.Divide => "/",
      IrBinaryOp.Remainder => "%",
      IrBinaryOp.And => "&",
      IrBinaryOp.Or => "|",
      IrBinaryOp.Xor => "^",
      IrBinaryOp.Equal => "==",
      IrBinaryOp.NotEqual => "!=",
      IrBinaryOp.Less => "<",
      IrBinaryOp.LessOrEqual => "<=",
      IrBinaryOp.Greater => ">",
      IrBinaryOp.GreaterOrEqual => ">=",
      IrBinaryOp.LogicalAnd => "&&",
      IrBinaryOp.LogicalOr => "||",
      _ => null
    };

    private GoExpr Binary(IrBinary binary) {
      var type = binary.Left.Type;
      if (binary.Op is IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr)
        return this.ShortCircuit(binary);

      if (this.EmptyTest(binary) is { } empty)
        return empty;

      if (this.OrderTest(binary) is { } order)
        return order;

      if (this.PresenceTest(binary) is { } presence)
        return presence;

      if (type.IsUnion && binary.Op is IrBinaryOp.Equal or IrBinaryOp.NotEqual)
        return this.UnionEquality(binary);

      if (type.IsObject && binary.Op is IrBinaryOp.Equal or IrBinaryOp.NotEqual)
        return this.Identity(binary.Left, binary.Right, OperatorOf(binary.Op)!);

      if (type.IsBigInt)
        return this.BigBinary(binary);

      if (!(type.IsNumeric || type.Representation == IrType.Bool || (type.IsString && binary.Op is IrBinaryOp.Equal or IrBinaryOp.NotEqual)))
        return this.Inexpressible($"{binary.Op} of {type}");

      switch (binary.Op) {
        case IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked when type.IsInteger && !this._fitting.ContainsKey(binary): {
          var operands = this.Operands(binary.Left, binary.Right);
          return this.CallHelper(GoHelpers.Checked(binary.Op, type), type, operands);
        }
        case IrBinaryOp.Divide or IrBinaryOp.Remainder when type.IsInteger:
          return this.Division(binary);
        case IrBinaryOp.Remainder: {
          var operands = this.Operands(binary.Left, binary.Right);
          return this.Wide(type, wide => Call(Member("math", "Mod"), wide(operands[0]), wide(operands[1])));
        }
        case IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical:
          return this.Shift(binary);
        case IrBinaryOp.And when binary.Right is IrUnary { Op: IrUnaryOp.BitNot } complement: {
          var operands = this.Operands(binary.Left, complement.Operand);
          return new GoBinary(operands[0], "&^", operands[1]) { Type = type };
        }
      }

      // A comparison of two values widened from one type compares the values themselves.
      if (binary.Op >= IrBinaryOp.Equal && binary.Left is IrConvert { Contract: IrConversion.Wrap } wideLeft && binary.Right is IrConvert { Contract: IrConversion.Wrap } wideRight
        && wideLeft.Operand.Type == wideRight.Operand.Type && wideLeft.Operand.Type.IsInteger && type.IsInteger && IrOperators.Contains(type, wideLeft.Operand.Type))
        return this.Binary(binary with { Left = wideLeft.Operand, Right = wideRight.Operand });

      var op = OperatorOf(binary.Op) ?? (binary.Op switch {
        IrBinaryOp.AddChecked => "+",
        IrBinaryOp.SubtractChecked => "-",
        _ => "*"
      });
      var (left, right) = this.Operands(binary.Left, binary.Right) is var pair ? (pair[0], pair[1]) : default;
      // Go may fuse x*y + z into one rounding; the explicit conversion of the product forbids it.
      if (type.IsFloat && binary.Op is IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked) {
        left = this.Barrier(binary.Left, left);
        right = this.Barrier(binary.Right, right);
      }

      if (binary.Op >= IrBinaryOp.Equal && type.IsInteger)
        (left, right) = Compared(left, right);

      return new GoBinary(left, op, right) { Type = binary.Type };
    }

    /// <summary>A product as the operand of a sum or difference of floating-point numbers, converted to its own type so that Go rounds it before the sum.</summary>
    private GoExpr Barrier(IrExpr operand, GoExpr written)
      => operand is IrBinary { Op: IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked } && written is GoBinary { Op: "*" } ? this.Conversion(operand.Type, written) : written;

    /// <summary>
    /// A floating-point operation Go has only on <c>float64</c>: on an <c>f32</c> the operands are
    /// widened and the result narrowed, which is exact for the operations the backend writes this way.
    /// </summary>
    private GoExpr Wide(IrType type, Func<Func<GoExpr, GoExpr>, GoExpr> operation) {
      if (type.Representation == IrType.F64)
        return operation(value => value) with { Type = type };

      return this.Conversion(IrType.F32, operation(value => IsUntyped(value) ? value : this.Conversion(IrType.F64, value)));
    }

    /// <summary>
    /// The integer division and remainder: Go's own where it does what the IR does - an unsigned one,
    /// a signed one by a constant that is neither 0 nor -1, or one the ranges show not to overflow (#3856) - and otherwise the helper, which traps on
    /// the quotient of the smallest value by -1 that Go wraps, and whose divisor is no constant, which
    /// Go would refuse to divide by when it is 0.
    /// </summary>
    private GoExpr Division(IrBinary binary) {
      var type = binary.Left.Type;
      var operands = this.Operands(binary.Left, binary.Right);
      var native = Constant(binary.Right) is { } divisor ? divisor != 0 && (!type.IsSigned || divisor != -1) : !type.IsSigned || this.NeverOverflows(binary) || this._remainders.ContainsKey(binary);
      if (native)
        return new GoBinary(operands[0], binary.Op == IrBinaryOp.Divide ? "/" : "%", operands[1]) { Type = type };

      return this.CallHelper(GoHelpers.Divided(binary.Op, type), type, operands);
    }

    /// <summary>Whether a signed division never overflows. One by constants alone stays with the helper: Go refuses to compile it where they are 0.</summary>
    private bool NeverOverflows(IrBinary binary) => this._fitting.ContainsKey(binary) && IrTree.Nodes(binary.Right).Any(node => node is not (IrConst or IrConstRef or IrConvert or IrUnary or IrBinary));

    /// <summary>The value of a constant or of one of the module, widened or not; <see langword="null"/> for any other expression.</summary>
    private static long? Constant(IrExpr expression) => expression switch {
      IrConst constant => constant.Value,
      IrConstRef { Constant.Values: [var value], Type.IsInteger: true } => value,
      IrConvert { Type.IsInteger: true, Operand: IrConstRef { Type.IsInteger: true } operand } conversion when conversion.Type.Bits > operand.Type.Bits && conversion.Type.IsSigned => Constant(operand),
      _ => null
    };

    /// <summary>
    /// A shift by the IR's masked count: a constant count is masked here, any other by <c>&amp; 31</c>
    /// or <c>&amp; 63</c>, so that Go's shift, which takes the count as it is, never sees one of the width
    /// or more, nor a negative one, which would panic. A logical shift of a signed value goes through
    /// the unsigned type of its width; a constant shifted is given its type first.
    /// </summary>
    private GoExpr Shift(IrBinary binary) {
      var type = binary.Left.Type;
      var mask = type.IsLong ? 63 : 31;
      var operands = this.Operands(binary.Left, binary.Right);
      var count = binary.Right is IrConst constant ? new GoInt(constant.Value & mask) : (GoExpr)new GoBinary(operands[1], "&", new GoInt(mask)) { Type = binary.Right.Type };
      var value = this.Typed(operands[0], type);
      if (binary.Op == IrBinaryOp.ShiftLeft)
        return new GoBinary(value, "<<", count) { Type = type };

      if (binary.Op == IrBinaryOp.ShiftRight || !type.IsSigned)
        return new GoBinary(value, ">>", count) { Type = type };

      var unsigned = type.IsLong ? IrType.U64 : IrType.U32;
      return this.Conversion(type, new GoBinary(this.Conversion(unsigned, value), ">>", count) { Type = unsigned });
    }

    /// <summary>
    /// <c>&amp;&amp;</c> and <c>||</c>; where the right operand needs statements, they run only when it
    /// is evaluated: the left operand in a temporary, the right one assigned under an <c>if</c>.
    /// </summary>
    private GoExpr ShortCircuit(IrBinary binary) {
      var left = this.Expression(binary.Left);
      var (right, prelude) = this.Capture(binary.Right);
      var op = binary.Op == IrBinaryOp.LogicalAnd ? "&&" : "||";
      if (prelude.Count == 0)
        return !this.Calls(binary) && Repeats(left) ? left
          : BehindNil(left, op, right) is { } tests ? new GoBinary(tests, op, right) { Type = IrType.Bool }
          : right;

      // A test the chain has already is written once: ReferenceEquals(a, b) && a == b, which go vet reports.
      bool Repeats(GoExpr chain) => GoSyntaxRewriter.Shape(chain) == GoSyntaxRewriter.Shape(right)
        || (chain is GoBinary inner && inner.Op == op && (Repeats(inner.Left) || Repeats(inner.Right)));

      var result = this.Hoist(left, IrType.Bool);
      var condition = binary.Op == IrBinaryOp.LogicalAnd ? (GoExpr)result : new GoUnary("!", result);
      this._prelude.Add(new GoIf(null, condition, new GoBlock([.. prelude, new GoAssign([result], "=", [right])]), null));
      return result;
    }

    /// <summary>The conditional: a variable assigned in the arm that runs, since Go has no conditional expression.</summary>
    private GoExpr Conditional(IrConditional choice) {
      if (this.IsLookup(choice)) {
        var place = this.MapOperands(this.KeyTestOf(choice.Condition)!.Operation);
        return new GoIndex(place[0], place[1]);
      }

      var (clause, condition, ((whenTrue, truePrelude), (whenFalse, falsePrelude))) = this.Chosen(choice, () => (this.Capture(this.As(choice.WhenTrue, choice.Type)), this.Capture(this.As(choice.WhenFalse, choice.Type))));
      var name = Name(this.Temporary());
      if (choice.WhenFalse is IrConst or IrConstRef or IrStrConst && falsePrelude.Count == 0) {
        this._prelude.Add(new GoVarStmt(new GoValueSpec([name.Name], this.TypeOf(choice.Type), IsZero(choice.WhenFalse) ? [] : [whenFalse])));
        this._prelude.Add(new GoIf(clause, condition, new GoBlock([.. truePrelude, this.Arm(name, whenTrue, choice.WhenTrue, choice.Type)]), null));
        return name;
      }

      this._prelude.Add(new GoVarStmt(new GoValueSpec([name.Name], this.TypeOf(choice.Type), [])));
      this._prelude.Add(new GoIf(clause, condition,
        new GoBlock([.. truePrelude, this.Arm(name, whenTrue, choice.WhenTrue, choice.Type)]),
        new GoBlockStmt(new GoBlock([.. falsePrelude, this.Arm(name, whenFalse, choice.WhenFalse, choice.Type)]))));
      return name;
    }

    private GoExpr Load(IrArrayLoad load) {
      if (!IsSlice(load.Array.Type))
        return this.Inexpressible($"ArrayLoad of {load.Array.Type}");

      var operands = this.Indexed(load.Array, this.Unclamped(load.Index));
      return this.ElementAt(operands[0], operands[1]) with { Type = load.Type };
    }

    private GoExpr CallOf(IrCall call) {
      if (!this._functions.TryGetValue(call.Function, out var name))
        return this.Inexpressible($"call of '{call.Function}'");

      var arguments = this.Operands(this._byName.TryGetValue(call.Function, out var called) ? [.. this.As(call.Arguments, called, 0)] : call.Arguments);
      return new GoCall(Name(name), arguments) { Type = call.Type };
    }

    /// <summary>
    /// A step as a value: the statement in the prelude, and the value from before it (postfix) or after
    /// it (prefix); the array and index of an element are evaluated once.
    /// </summary>
    private GoExpr Step(IrStep step) {
      GoExpr target;
      switch (step.Target) {
        case IrLocalRef or IrGlobalRef:
          target = this.Expression(step.Target);
          break;
        case IrArrayLoad element when IsSlice(element.Array.Type): {
          var position = this.Unclamped(element.Index);
          var operands = this.Indexed(element.Array, position);
          var array = operands[0] is GoIdent ? operands[0] : this.Hoist(operands[0], element.Array.Type);
          var index = operands[1] is GoIdent || IsUntyped(operands[1]) ? operands[1] : this.Hoist(operands[1], position.Type);
          target = this.ElementAt(array, index) with { Type = step.Type };
          break;
        }
        default:
          return this.Inexpressible($"step of {KindOf(step.Target)}");
      }

      GoIdent? before = step.Postfix ? this.Hoist(target, step.Type) : null;
      this._prelude.Add(this.Stepped(step, target));
      return before ?? target;
    }

    /// <summary>The statement of a step: <c>x++</c>, or the assignment of the checked sum.</summary>
    private GoStmt Stepped(IrStep step, GoExpr target) {
      if (step.Trap && step.Type.IsInteger) {
        var op = step.Increment ? IrBinaryOp.AddChecked : IrBinaryOp.SubtractChecked;
        return new GoAssign([target], "=", [this.CallHelper(GoHelpers.Checked(op, step.Type), step.Type, target, new GoInt(1))]);
      }

      return new GoIncDec(target, step.Increment);
    }

    private string FieldName(IrField field) {
      if (this._fields.TryGetValue(field, out var name))
        return name;

      this.Refuse(TypeUnsupportedDescriptor, $"the field '{field.Name}' belongs to no struct type Go has a representation of");
      return GoNaming.Mixed(field.Name, true);
    }

    private GoExpr StructNew(IrStructNew creation) {
      if (creation.Type.Declaration is not IrStructType structure)
        return this.Inexpressible($"StructNew of {creation.Type}");

      var arguments = this.Operands([.. creation.Arguments.Zip(structure.Fields, (argument, field) => this.As(argument, field.Type))]);
      var elements = structure.Fields.Select((field, index) => (GoExpr)new GoKeyValue(Name(this.FieldName(field)), arguments[index])).ToList();
      return new GoComposite(this.TypeOf(creation.Type), elements) { Type = creation.Type };
    }

    /// <summary>
    /// A conversion: between integers Go's own conversion, which wraps; a checked one through a helper;
    /// to floating point Go's own, which rounds to nearest even; from floating point to an integer a
    /// helper that saturates or traps, since Go leaves a number outside the range to the implementation; Go's own
    /// where a test proves the number to be in it (<see cref="GoExactIndexes"/>).
    /// </summary>
    private GoExpr Convert(IrConvert conversion) {
      var (from, to) = (conversion.Operand.Type, conversion.Type);
      if ((from.IsBigInt && to.IsNumeric) || (to.IsBigInt && from.IsNumeric))
        return this.BigConversion(conversion);

      if (!(from.IsNumeric && to.IsNumeric))
        return from == to ? this.Expression(conversion.Operand) : this.Inexpressible($"Convert from {from} to {to}");

      if (this._exact.TryGetValue(conversion, out var exact))
        return exact.Type.IsInteger ? this.Convert(new(to, exact, IrConversion.Wrap)) : this.Conversion(to, this.Expression(exact));

      if (this._fitting.ContainsKey(conversion))
        conversion = conversion with { Contract = IrConversion.Wrap };

      var narrows = conversion.Contract == IrConversion.Wrap && from.IsInteger && to.IsInteger && to.Bits <= from.Bits && GoHelpers.GoName(from) != GoHelpers.GoName(to);
      if (narrows) {
        var fewest = this.Fewest(conversion);
        // What is left may be no conversion, or one of a BigInt or a double, which is written another way.
        if (fewest is not IrConvert { Operand.Type.IsInteger: true } remaining)
          return this.Expression(fewest);

        conversion = remaining;
        from = conversion.Operand.Type;
      }

      var value = this.Expression(conversion.Operand);
      if (from.IsFloat && to.IsInteger) {
        var wide = from == IrType.F32 ? this.Conversion(IrType.F64, value) : value;
        return this.CallHelper(GoHelpers.FromFloat(to, conversion.Contract == IrConversion.Trap), to, wide);
      }

      if (from.IsInteger && to.IsInteger && conversion.Contract == IrConversion.Trap && !IrOperators.Contains(to, from))
        return this.CallHelper(GoHelpers.Narrowed(from, to), to, value);

      if (GoHelpers.GoName(from) == GoHelpers.GoName(to))
        return value;

      return this.Conversion(to, value);
    }

    /// <summary>
    /// A lambda as a function literal: Go's closures capture a variable, not its value, as the IR's do,
    /// so a write after the closure was made is seen by it and a write by it is seen outside.
    /// </summary>
    private GoExpr Lambda(IrLambda lambda) {
      var signature = lambda.Type.Signature!;
      if (lambda.Parameters.Any(parameter => this.PlaceType(parameter) != parameter.Type))
        this.Inexpressible("a parameter of a function value that is a string that may be null");

      var parameters = lambda.Parameters.Select(parameter => new GoField([this.LocalName(parameter)], this.TypeOf(parameter.Type))).ToList();
      IReadOnlyList<GoField> results = signature.Result.Representation == IrType.Void ? [] : [new GoField([], this.TypeOf(signature.Result))];
      this._scopes.Add([.. lambda.Parameters]);
      var saved = this._prelude;
      this._prelude = [];
      var result = this._result;
      this._result = signature.Result;
      var enclosed = this._enclosed;
      this._enclosed = null;
      var body = this.Statements(lambda.Body.Statements, ends: true);
      this._enclosed = enclosed;
      this._result = result;
      this._prelude = saved;
      this._scopes.RemoveAt(this._scopes.Count - 1);
      if (signature.Result.Representation == IrType.Void && body.Count > 0 && body[^1] is GoReturn { Results.Count: 0 })
        body.RemoveAt(body.Count - 1);

      if (signature.Result.Representation != IrType.Void && !Terminates(body))
        body.Add(new GoExprStmt(Call(Name("panic"), new GoString("unreachable"))));

      return new GoFuncLit(new GoFuncType(parameters, results), new GoBlock(body)) { Type = lambda.Type };
    }

    /// <summary>The call of a function value: the callee first, then the arguments; Go panics on a nil one after both, as the IR traps.</summary>
    private GoExpr Invoke(IrInvoke invoke) {
      var operands = this.Operands([invoke.Callee, .. invoke.Arguments.Zip(invoke.Callee.Type.Signature!.Parameters, this.As)]);
      return new GoCall(operands[0], operands[1..]) { Type = invoke.Type };
    }

    /// <summary>An assignment that is a value: the assignment before the use, the variable its value.</summary>
    private GoExpr Bind(IrBind bind) {
      var given = this.As(bind.Value, this.PlaceType(bind.Local));
      var value = this.Expression(given);
      if (!this._read.Contains(bind.Local))
        return value;

      var target = Name(this.LocalName(bind.Local));
      this._prelude.Add(new GoAssign([target], "=", [value]) { GivesType = this.GivesType(bind.Local, given, value) });
      return target with { Type = this.PlaceType(bind.Local) };
    }

    /// <summary>A statement inside an expression: its statements in front of the statement that holds it, and the value.</summary>
    private GoExpr BlockValue(IrBlockValue block) {
      var statements = this.Statements(block.Body.Statements);
      this._prelude.AddRange(statements);
      return this.Expression(block.Value);
    }

    /// <summary>A throw as a value: the call of a function literal that panics, with the statements the message needs in it.</summary>
    private GoCall Thrown(IrThrowExpression thrown) {
      var saved = this._prelude;
      this._prelude = [];
      var panic = this.Panic(thrown.Exception);
      var body = new GoBlock([.. this._prelude, panic]);
      this._prelude = saved;
      return new GoCall(new GoFuncLit(new GoFuncType([], [new GoField([], this.TypeOf(thrown.Type))]), body), []);
    }

  }

}
