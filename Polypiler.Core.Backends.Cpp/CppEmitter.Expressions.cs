using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>The value of an expression in the form of its place (<see cref="CppForm"/>).</summary>
    private string EmitExpr(IrExpr expression) => this.EmitTake(expression) is { } block ? this.Shared(expression, block)
      : IsNew(expression) || this.IsJoin(expression) || this._forms.IsGiven(this.FunctionName, expression) ? this.Shared(expression, this.EmitValue(expression)) : this.EmitValue(expression);

    /// <summary>An expression as C++ gives it: a new container by value.</summary>
    private string EmitValue(IrExpr expression) {
      if (expression.Type.IsBigInt && FoldedBig(expression) is { } folded)
        return this.BigConstant(folded);
      if (CppFrameArrays.IsMade(expression) && this.FormOf(expression) is { Length: not null })
        return $"{this.FrameTypeOf(expression)}{{{this.EmitElements(CppFrameArrays.Elements(expression), expression)}}}";

      if (this._forms.IsTaken(this.FunctionName, expression) && this.FormOf(expression) is { IsShared: false, Length: null }) {
        this._sourceIncludes.Add("<utility>");
        return $"std::move({CppText.Alone(this.EmitRead(expression))})";
      }

      if (this.LastUseOf(expression) is { } source) {
        this._sourceIncludes.Add("<utility>");
        return $"std::move({this.EmitRead(source)})";
      }

      return this.EmitRead(expression);
    }

    /// <summary>The variable whose container a value, or the copy it is, may take (#4588): it is a value of the same C++ type, and nothing reads it again.</summary>
    private IrLocalRef? LastUseOf(IrExpr value) => this._forms.LastUseOf(this.FunctionName, value) is { } source
      && this.FormOf(source) is { IsShared: false, Length: null } && this.HeldTypeOf(source) == this.HeldTypeOf(value) ? source : null;

    private string EmitRead(IrExpr expression) {
      return expression switch {
        IrConst constant => this.FormatScalarConstant(constant.Type, constant.Value),
        IrStrConst str when this.IsUtf8(str) => this.EmitStringLiteral(Utf8Bytes(str.Value)),
        IrStrConst str => this.EmitStringLiteral(str.Value),
        IrConstRef constRef => this.NameOf(constRef.Constant),
        IrLocalRef localRef => this.EmitLocalRef(localRef),
        IrRefLoad load => this.LocalName(load.Reference),
        IrGlobalRef globalRef => this._globalNames[globalRef.Global],
        IrUnary unary => this.EmitUnary(unary),
        IrBinary binary => this.EmitBinary(binary),
        IrConvert convert => this.EmitConvert(convert),
        IrConditional cond => this.EmitConditional(cond),
        IrCall call when this.IsJoin(call) => this.EmitJoin(call),
        IrCall call => this.EmitCall(call),
        IrStep step => this.EmitStep(step),
        IrBlockValue { Body: var held } block when held.Statements.All(statement => statement is IrDeclare) => this.EmitHeld(block, held),
        IrBind bind => this.EmitBind(bind),
        IrArrayLoad load => this.EmitArrayLoad(load),
        IrArrayLength length => this.EmitArrayLength(length),
        IrNewArray newArray => this.EmitNewArray(newArray),
        IrIntrinsic intrinsic => this.EmitIntrinsic(intrinsic),
        IrStructNew structNew => this.EmitStructNew(structNew),
        IrStructDefault structDefault => $"{this.CppType(structDefault.Type, inHeader: false)}{{}}",
        IrFieldLoad fieldLoad => this.EmitFieldLoad(fieldLoad),
        IrStructEquals structEquals => this.EmitStructEquals(structEquals),
        IrNew objNew => this.EmitObjectNew(objNew),
        IrNull n when CppForm.IsText(n.Type) => "std::nullopt",
        IrNull => "nullptr",
        IrMethodCall methodCall => this.EmitMethodCall(methodCall),
        IrReferenceEquals refEq when IsHeldApart(refEq.Left.Type) => this.EmitSame(refEq.Left, refEq.Right),
        IrReferenceEquals { Left: not IrNull, Right: not IrNull, Left.Type.IsFunction: true } functions => this.EmitSameFunction(functions),
        IrReferenceEquals refEq => $"({CppText.Operand(this.EmitExpr(refEq.Left))} == {CppText.Operand(this.EmitExpr(refEq.Right))})",
        IrNone none => $"{this.TypeOf(none)}{{}}",
        IrSome some => this.EmitSome(some),
        IrIsNone isNone => this.EmitIsNone(isNone),
        IrUnwrap unwrap => this.EmitUnwrap(unwrap),
        IrCoalesce coalesce => this.EmitCoalesce(coalesce),
        IrIsNull isNull => this.EmitIsNull(isNull.Value),
        IrCollection collection => this.EmitCollection(collection),
        IrThrowExpression throwExpr => $"[&]() -> {this.TypeOf(throwExpr)} {{ {this.EmitThrow(throwExpr, throwExpr.Exception)}; }}()",
        IrTypeTest typeTest => this.EmitTypeTest(typeTest),
        IrCast cast => this.EmitCast(cast),
        IrAsCast asCast => this.EmitAsCast(asCast),
        IrGenericCompare genericCompare => this.EmitGenericCompare(genericCompare),
        IrGenericEquals genericEquals => this.EmitGenericEquals(genericEquals),
        IrLambda lambda => this.EmitLambda(lambda),
        IrInvoke invoke => this.EmitInvoke(invoke),
        IrFunctionRef funcRef => this.EmitFunctionRef(funcRef),
        IrBoundMethod bound => this.EmitBoundMethod(bound),
        IrAwait awaited => CppText.Member(this.EmitExpr(awaited.Operand), "await()"),
        IrAsync asyncExpr => this.EmitAsync(asyncExpr),
        IrArraySequence arraySeq => this.EmitArraySequence(arraySeq),
        IrForeignCall foreignCall => this.EmitForeignCall(foreignCall),
        IrUnionOf made => $"{this.TypeOf(made)}(std::in_place_index<{made.Member}>, {this.EmitAlone(made.Value)})",
        IrUnionTagOf tag => this.EmitUnionTag(tag),
        IrUnionValue value => this.EmitUnionValue(value),
        IrVariantOf made => this.EmitVariantOf(made),
        IrVariantTagOf tag => this.EmitVariantTag(tag),
        IrVariantValue value => this.EmitVariantValue(value),
        IrHost operation => this.EmitHost(operation),
        _ => this.ReportUnsupportedConstruct(expression.GetType().Name)
      };
    }

    /// <summary>Whether a type is a container or a string, whose <c>null</c> its form decides.</summary>
    private static bool IsHeldApart(IrType type) => CppForm.IsContainer(type) || CppForm.IsText(type);

    /// <summary>Texts joined: <c>+</c> is that of <c>std::string</c> once one of the first two operands is one.</summary>
    private string EmitConcatenation(IReadOnlyList<IrExpr> parts)
      => $"({string.Join(" + ", parts.Select((part, index) => part is IrStrConst text && IsBesideText(parts, index) ? this.EmitLiteral(text) : this.EmitText(part)))})";

    private string EmitStringLiteral(string value) {
      this._sourceIncludes.Add("<string>");
      return CppNaming.StringLiteral(value, this._isWide);
    }

    private string EmitLocalRef(IrLocalRef localRef) {
      if (ReferenceEquals(localRef.Local, this._currentThis)) {
        if (this._currentClass!.Base is null)
          return "this->shared_from_this()";
        return $"std::static_pointer_cast<{this._typeNames[this._currentClass]}>(this->shared_from_this())";
      }
      return this.LocalAccess(localRef.Local);
    }

    private string EmitCall(IrCall call) {
      if (this._fieldSteps.TryGetValue(call.Function, out var step))
        return this.EmitFieldStep(step, call.Arguments[0]);

      // A constructor of a class made in two steps calls the one of its base class or another one of its own.
      if (this._steps.Contains(call.Function)) {
        var owner = this._classFunctionOwners[call.Function];
        return this.EmitWithArguments(call.Function, 1, [.. call.Arguments.Skip(1)], call.Type, arguments => $"this->{this._typeNames[owner]}::{this._twoSteps[owner].Construct}({arguments})", isMade: true);
      }

      return this.EmitWithArguments(call.Function, 0, call.Arguments, call.Type, arguments => $"{this.Reach(this._functionNames[call.Function], call.Arguments.Where((argument, index) => this.ConvertedOf(argument, call.Function, index) is not null).Any())}({arguments})");
    }

    private string EmitUnary(IrUnary unary) {
      if (unary.Op is IrUnaryOp.Negate or IrUnaryOp.BitNot && unary.Type.Integral.IsInteger)
        return this.EmitIntegerUnary(unary);

      var operand = this.EmitExpr(unary.Operand);
      switch (unary.Op) {
        case IrUnaryOp.LogicalNot:
          return CppText.Not(operand);
        case IrUnaryOp.BitNot:
          return $"(~{operand})";
        case IrUnaryOp.Negate:
          return unary.Type.IsFloat ? $"(-{CppText.Operand(operand)})" : $"(-{operand})";
        default:
          this.UseHelper(CppHelpers.CheckedNeg);
          return $"{CppHelpers.CheckedNeg}<{this.CppType(unary.Type, inHeader: false)}>({CppText.Alone(operand)})";
      }
    }

    private string EmitBinary(IrBinary binary) {
      if (this.EmitEmpty(binary) is { } empty)
        return empty;
      if (WrapsAround(binary))
        return this.EmitIntegerBinary(binary);
      if (binary.Op == IrBinaryOp.ShiftRight && binary.Type.IsInteger)
        return this.EmitArithmeticShift(binary);
      if (IsDividedByConstant(binary))
        return this.EmitDivision(binary);
      if (this._tested.Contains(binary))
        return this.InTypeOfDividend(binary, this.EmitExpr(binary.Right));
      if (TestedDivision(binary) is { } division)
        this._tested.Add(division);

      if ((this.EmitKindTest(binary) ?? this.EmitAnswer(binary)) is { } answer)
        return answer;

      var (left, right) = this.EmitPair(binary);

      if (binary.Op is IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr) {
        var tok = binary.Op == IrBinaryOp.LogicalAnd ? "&&" : "||";
        return $"({left} {tok} {right})";
      }

      return this.EmitBinaryOp(binary, left, right);
    }

    /// <summary>
    /// A comparison of a length with zero as <c>empty()</c> or its negation (#3502), with or without a sign;
    /// <see langword="null"/> for any other. A <c>size()</c> cast to 32 bits lets g++ warn of a length of 2^32.
    /// </summary>
    private string? EmitEmpty(IrBinary binary) {
      var (length, isEmpty) = (binary.Op, IsZero(binary.Left), IsZero(binary.Right)) switch {
        (IrBinaryOp.Equal, _, true) => (binary.Left, true),
        (IrBinaryOp.Equal, true, _) => (binary.Right, true),
        (IrBinaryOp.NotEqual or IrBinaryOp.Greater, _, true) => (binary.Left, false),
        (IrBinaryOp.NotEqual or IrBinaryOp.Less, true, _) => (binary.Right, false),
        _ => (null, false)
      };
      if (length is null || this.EmitMeasured(Unsigned(length) ?? length) is not { } container)
        return null;

      var test = CppText.Member(container, "empty()");
      return isEmpty ? test : CppText.Not(test);
    }

    private static bool IsZero(IrExpr value) => (Unsigned(value) ?? value) is IrConst { Value: 0 };

    /// <summary>What a conversion to 32 bits without a sign converts, which keeps every length; <see langword="null"/> for any other expression.</summary>
    private static IrExpr? Unsigned(IrExpr value) => value is IrConvert { Type.Kind: IrTypeKind.U32, Operand: var converted } && converted.Type.Kind == IrTypeKind.I32 && IsWrapping(value) ? converted : null;

    /// <summary>What a length is the one of: an array, a text, a view or a list; <see langword="null"/> where the expression is none.</summary>
    private string? EmitMeasured(IrExpr length) => length switch {
      IrArrayLength measured => this.EmitHeld(measured.Array),
      IrIntrinsic { Op: IrIntrinsicOp.ViewLength or IrIntrinsicOp.StrLength } measured => this.EmitHeld(measured.Arguments[0]),
      IrCollection { Op: IrCollectionOp.ListCount } counted => this.EmitCollectionArguments(counted)[0],
      _ => null
    };

    /// <summary>
    /// An expression whose operands are held where it stands (<see cref="CppOperandOrder"/>): a lambda called
    /// in place, whose variables hold them.
    /// </summary>
    private string EmitHeld(IrBlockValue block, IrBlock held) {
      var text = new System.Text.StringBuilder();
      text.Append("[&]() -> ").Append(this.TypeOf(block)).Append(" { ");
      foreach (var declare in held.Statements.Cast<IrDeclare>()) {
        this._locals[declare.Local] = this.Temp("ply_held");
        text.Append(this.EmitHeldVariable(declare.Local, declare.Initializer!)).Append("; ");
      }

      return text.Append("return ").Append(this.EmitAlone(block.Value)).Append("; }()").ToString();
    }

    /// <summary>The table a value is a view of the whole of (#4536), which a <c>std::span&lt;const T&gt;</c> is made of by itself; <see langword="null"/> for any other value.</summary>
    private IrExpr? TableOf(IrExpr value) => this._profile.HasSpanHeader && value is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type: { Kind: IrTypeKind.ReadOnlySpan, IsVolatile: false }, Arguments: [var table] } && this._tables.Holds(this.FunctionName, table) ? table : null;

    /// <summary>The container an argument is a view of the whole of, where the parameter is a <c>std::span&lt;const T&gt;</c> of <see cref="CppReadSlices"/>, which is made of it by itself; <see langword="null"/> for any other argument.</summary>
    private IrExpr? ShownBy(IrExpr argument, string function, int parameter) => this._profile.HasSpanHeader && this._shown.Contains((function, parameter))
      && argument is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var container] } && CppForm.IsContainer(container.Type) ? container : null;

    /// <summary>What an argument is a view of the whole of, where a <c>std::span</c> is made of it by itself (#5029): an array in the frame, or a writable view given as a read-only one; <see langword="null"/> for any other argument.</summary>
    private IrExpr? WholeOf(IrExpr argument) => !this._profile.HasSpanHeader ? null
      : argument is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type: { IsView: true, IsVolatile: false }, Arguments: [IrLocalRef { Type: { IsView: true, IsVolatile: false } } whole] } ? whole : this.FrameArrayOf(argument);

    /// <summary>The array in the frame, which is never <c>null</c> or <c>const</c>, an argument is a view of the whole of; <see langword="null"/> for any other argument.</summary>
    private IrExpr? FrameArrayOf(IrExpr argument) => argument is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type: { IsView: true, IsVolatile: false }, Arguments: [IrLocalRef whole] }
      && CppForm.IsContainer(whole.Type) && this.FormOf(whole) is { Length: not null } ? whole : null;

    /// <summary>The variable, table or container an argument is written as where C++ itself makes the <c>std::span</c> of it that the function takes; <see langword="null"/> for any other argument.</summary>
    private IrExpr? ConvertedOf(IrExpr argument, string function, int parameter) => this.TableOf(argument) ?? this.ShownBy(argument, function, parameter) ?? this.WholeOf(argument);

    /// <summary>The first value of a variable; that of the receiver of a call is tested for <c>null</c>.</summary>
    private string HeldValue(IrLocal local, IrExpr value) {
      if (this.TableOf(value) is { } table)
        return this.EmitExpr(table);
      if (!this._order.Receivers.Contains(local) || this.IsPresent(value))
        return this.EmitExpr(value);

      this.UseHelper(CppHelpers.NonNull);
      return $"{CppHelpers.NonNull}({this.EmitAlone(value)})";
    }

    /// <summary>The tag of a union: the index of the variant's alternative, as the IR's <c>i32</c>.</summary>
    private string EmitUnionTag(IrUnionTagOf tag) {
      this._sourceIncludes.Add("<cstdint>");
      return $"static_cast<std::int32_t>({CppText.Member(this.EmitExpr(tag.Value), "index()")})";
    }

    /// <summary>
    /// The payload of a union: <c>std::get</c> of the member's index where the IR tested the tag, else
    /// <c>ply_union_as</c>, which throws <c>std::bad_cast</c> - the IR's invalid cast in this backend -
    /// for another member where <c>std::get</c> would throw <c>std::bad_variant_access</c>.
    /// </summary>
    private string EmitUnionValue(IrUnionValue value) {
      var variant = this.EmitAlone(value.Value);
      if (value.IsTested) {
        this._sourceIncludes.Add("<variant>");
        return $"std::get<{value.Member}>({variant})";
      }

      this.UseHelper(CppHelpers.UnionAs);
      return $"ply_union_as<{value.Member}>({variant})";
    }

    private string EmitBinaryOp(IrBinary binary, string left, string right) {
      // Two unions compare as std::variant does, the same index and equal alternatives; a struct member is refused, as its own == counts a NaN field equal to a NaN where the union's equality compares it as IEEE 754 does.
      if (binary.Left.Type.UnionType is { } union && union.Members.Any(member => (member.Underlying ?? member).IsStruct))
        return this.ReportUnsupportedConstruct($"== of {binary.Left.Type}");
      if (CppForm.IsText(binary.Left.Type) && (binary.Left is IrNull || binary.Right is IrNull))
        return binary.Op == IrBinaryOp.Equal ? this.EmitSame(binary.Left, binary.Right) : CppText.Not(this.EmitSame(binary.Left, binary.Right));
      if (TryComparisonOperator(binary.Op, out var cmp))
        return $"({CppText.Compared(left)} {cmp} {CppText.Compared(right)})";

      var type = binary.Type;
      if (type.IsFloat)
        return this.EmitFloatBinary(binary.Op, left, right);
      if (type.IsBigInt)
        return EmitBigBinary(binary.Op, left, right);

      var helper = binary.Op switch {
        IrBinaryOp.AddChecked => CppHelpers.CheckedAdd,
        IrBinaryOp.SubtractChecked => CppHelpers.CheckedSub,
        IrBinaryOp.MultiplyChecked => CppHelpers.CheckedMul,
        IrBinaryOp.Divide => CppHelpers.IntDiv,
        _ => CppHelpers.IntRem
      };
      this.UseHelper(helper);
      return $"{helper}<{this.CppType(type, inHeader: false)}>({CppText.Alone(left)}, {CppText.Alone(right)})";
    }

    private string EmitFloatBinary(IrBinaryOp op, string left, string right) {
      if (op == IrBinaryOp.Remainder) {
        this._sourceIncludes.Add("<cmath>");
        return $"std::fmod({CppText.Alone(left)}, {CppText.Alone(right)})";
      }

      var tok = op switch {
        IrBinaryOp.Add => "+",
        IrBinaryOp.Subtract => "-",
        IrBinaryOp.Multiply => "*",
        _ => "/"
      };
      return $"({left} {tok} {right})";
    }

    private string EmitConvert(IrConvert convert) {
      if (convert.Type.IsBigInt || convert.Operand.Type.IsBigInt)
        return this.EmitBigConvert(convert);
      // An integer of 32 bits is a double without a change: the literal says it.
      if (convert is { Type: var real, Operand: IrConst { Type: { IsInteger: true, IsEnum: false, Bits: <= 32 }, Value: var given } } && real == IrType.F64)
        return this.EmitExpr(new IrConst(real, IrOperators.Bits(real, given)));
      if (convert.Type.Integral.Bits == 32 && IsWrapping(convert) && convert.Operand is IrConst { Type.IsEnum: false, Value: var number })
        return FormatIntLiteral(convert.Type.Integral, unchecked((int)number));
      if (this._proven.Fits(convert))
        return this.EmitLossless(convert);
      if (IsWrapping(convert))
        return this.EmitIntegerConvert(convert);
      if (this.EmitParsedInteger(convert) is { } parsed)
        return parsed;

      var operand = this.EmitConverted(convert.Operand);
      var dstRaw = convert.Type;
      var srcRaw = convert.Operand.Type;
      if (dstRaw == srcRaw)
        return operand;

      var dst = dstRaw.Integral;
      var src = srcRaw.Integral;
      var dstCpp = this.CppType(dst, inHeader: false);
      var unwrapped = this.UnwrapEnum(srcRaw, operand);

      if (dst == src)
        return this.WrapEnum(dstRaw, unwrapped);

      unwrapped = CppText.Alone(unwrapped);
      if (dst.IsFloat)
        return $"static_cast<{dstCpp}>({unwrapped})";

      string converted;
      if (src.IsFloat) {
        this.UseHelper(CppHelpers.FloatToInt);
        var trap = convert.Contract == IrConversion.Trap ? "true" : "false";
        converted = $"{CppHelpers.FloatToInt}<{dstCpp}, {trap}>({unwrapped})";
      } else if (convert.Contract == IrConversion.Trap) {
        this.UseHelper(CppHelpers.CheckedConv);
        converted = $"{CppHelpers.CheckedConv}<{dstCpp}>({unwrapped})";
      } else {
        converted = $"static_cast<{dstCpp}>({unwrapped})";
      }

      return this.WrapEnum(dstRaw, converted);
    }

    /// <summary>A container kept in a variable where it would end with the expression that makes it, and the container itself.</summary>
    private (string Declaration, string Held) Kept(IrExpr container) {
      if (this.IsPlace(container))
        return ("", this.EmitHeld(container));

      var variable = this.Temp("ply_held");
      return ($"auto {variable} = {this.EmitAlone(container)}; ", this.FormOf(container) is { IsShared: true } ? $"(*{variable})" : variable);
    }

    /// <summary>The type of a new array in the frame, with the length as the source names it: <c>std::array&lt;std::uint8_t, ply_c_size&gt;</c>.</summary>
    private string FrameTypeOf(IrExpr made) {
      if (CppFrameArrays.Zeros(made) is not { Length: not IrConst and var length })
        return this.HeldTypeOf(made);
      // Before C++20 a shift to the right is a helper that runs, which no type can call.
      if (this._profile.Standard < CppStandard.Cpp20 && IrTree.Nodes(length).Any(node => node is IrBinary { Op: IrBinaryOp.ShiftRight }))
        return this.HeldTypeOf(made);

      this._sourceIncludes.Add("<array>");
      var text = this.EmitAlone(length);
      return $"std::array<{this.ElementTypeOf(made)}, {(text.Contains(">>", StringComparison.Ordinal) ? $"({text})" : text)}>";
    }

    private string EmitNewArray(IrNewArray array) => this.EmitNewArray(this.ElementTypeOf(array), array.Length);

    /// <summary>A new array: the constructor of its vector where the length is never negative (#4444), which a helper tests elsewhere.</summary>
    private string EmitNewArray(string element, IrExpr length, IrExpr? value = null) {
      var filled = value is null ? "" : $", {this.EmitGiven(value)}";
      this._sourceIncludes.Add("<vector>");
      if (this.EmitMeasured(Unsigned(length) ?? length) is { } container)
        return $"std::vector<{element}>({CppText.Member(container, "size()")}{filled})";
      if (this._proven.IsLength(length))
        return $"std::vector<{element}>({this.EmitAlone(length)}{filled})";

      return $"{this.Helper(value is null ? CppHelpers.NewArray : CppHelpers.FilledArray)}<{element}>({this.EmitAlone(length)}{filled})";
    }

    /// <summary>Whether an expression makes an array of a length, of zeros or of another value.</summary>
    private bool IsSized(IrExpr made) => CppFrameArrays.Zeros(made) is not null || (this.IsJoin(made) && IsFilled((IrCall)made));

    /// <summary>The name of a constant of the module, which declares it.</summary>
    private string NameOf(IrModuleConst constant) {
      this._namedConstants.Add(constant);
      return this._constNames[constant];
    }

    private string EmitArrayLength(IrArrayLength length) {
      this._sourceIncludes.Add("<cstdint>");
      return $"static_cast<std::int32_t>({CppText.Member(this.EmitHeld(length.Array), "size()")})";
    }

    /// <summary>
    /// An element of a table or of an array in the frame at an index inside of it, which needs no test (#4128), or of any other
    /// array or list where something ahead tested the index (#4522); <see langword="null"/> for any other one.
    /// </summary>
    private string? KnownElement(IrExpr array, IrExpr index) {
      if ((this._tables.LengthOf(this.FunctionName, array) ?? this.FormOf(array)?.Length) is { } length
        && (index is IrConst { Value: var at } ? at >= 0 && at < length : this._proven.IsInside(index, length)))
        return $"{this.EmitExpr(array)}[{this.EmitInside(index)}]";

      return this._known.IsInside(array, index, this._proven) ? $"{CppText.Operand(this.EmitHeld(array))}[{this.EmitInside(index)}]" : null;
    }

    private string EmitInside(IrExpr index) => index is IrConst { Value: var number } ? number.ToString(CultureInfo.InvariantCulture) : CppText.Alone(this.EmitSubscript(index));

    /// <summary>An index that is known to be inside: a subscript takes a number of any type, so a last conversion that keeps the number is left out.</summary>
    private string EmitSubscript(IrExpr index)
      => index is IrConvert { Operand: { Type: { IsInteger: true, IsEnum: false } } operand } convert && this.KeepsIndex(convert, operand.Type) && !this._proven.IsNarrow(index) ? this.EmitExpr(operand) : this.EmitInt(index);

    /// <summary>
    /// Whether the number converted to an index that is inside is that index (#4522). One of 64 bits cut to 32 is another one where
    /// only the index was tested; where its range is known, it was not cut.
    /// </summary>
    private bool KeepsIndex(IrConvert index, IrType from)
      => index.Contract == IrConversion.Trap || from.Bits <= index.Type.Bits || this._proven.Fits(index) || this._proven.IsInside(index, 1L << 31);

    private string EmitArrayLoad(IrArrayLoad load) {
      if (this.KnownElement(load.Array, load.Index) is { } element)
        return element;

      this.UseHelper(CppHelpers.ArrayAt);
      return $"{CppHelpers.ArrayAt}({CppText.Alone(this.EmitHeld(load.Array))}, {this.EmitIndex(load.Index)})";
    }

    /// <summary>Whether an index of the module has 64 bits, which its <c>ply_at</c> then takes.</summary>
    private bool _hasWideIndex;

    /// <summary>
    /// An index <c>ply_at</c> tests. One of 64 bits is not brought to 32 before (#4510): a number they do not hold is outside of every array.
    /// </summary>
    private string EmitIndex(IrExpr index) {
      if (this.WideIndex(index) is not { } wide)
        return this.EmitAlone(index);

      this._hasWideIndex = true;
      // The parameter is a std::int64_t, whichever type of 64 bits a literal gives the sum.
      return CppText.Alone(this.EmitCompared(wide));
    }

    /// <summary>
    /// The number of 64 bits an index is made of: by <c>(int)min((ulong)i, int.MaxValue)</c>, as C# throws for an element that is not there, or by a
    /// conversion that throws an exception of its own, which only a module that asks for no library class may lose; <see langword="null"/> for any other index.
    /// </summary>
    private IrExpr? WideIndex(IrExpr index) => index switch {
      IrConvert { Operand: IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [IrConvert { Type.Kind: IrTypeKind.U64, Operand: { Type.Kind: IrTypeKind.I64 or IrTypeKind.U64 } wide }, IrConst { Value: int.MaxValue }] } } => wide,
      IrConvert { Contract: IrConversion.Trap, Operand: { Type: { IsInteger: true, IsEnum: false } } wide } when !this._exceptions.AsksForLibraryClass => wide,
      _ => null
    };

    /// <summary>A number read from bytes. A list whose copy it is read from (#4714) is read itself.</summary>
    private string EmitEndianLoad(IrIntrinsic load) {
      var bytes = load.Arguments[0] is IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [var list] } ? list : this.FrameArrayOf(load.Arguments[0]) ?? load.Arguments[0];
      var little = load.Op == IrIntrinsicOp.LoadLittle ? "true" : "false";
      return $"{this.EndianAccess(load, CppHelpers.LoadEndian, CppHelpers.LoadView)}<{this.CppType(load.Type, inHeader: false)}, {little}>({CppText.Alone(this.EmitHeld(bytes))}, {this.EmitIndex(load.Arguments[1])})";
    }

    private string EmitStructNew(IrStructNew structNew) {
      var st = structNew.Type.StructType!;
      var args = string.Join(", ", structNew.Arguments.Select(this.EmitAlone));
      return $"{this._typeNames[st]}{{{args}}}";
    }

    private string EmitFieldLoad(IrFieldLoad load) {
      if (load.Target.Type.IsObject)
        return this.EmitClassFieldLoad(load);
      return CppText.Member(this.EmitExpr(load.Target), this._fieldNames[load.Field]);
    }

    private string EmitStructEquals(IrStructEquals equals) {
      if (equals.Left.Type.IsObject)
        return this.EmitClassRecordEquals(equals);
      return $"({CppText.Compared(this.EmitExpr(equals.Left))} == {CppText.Compared(this.EmitExpr(equals.Right))})";
    }

    private string EmitIntrinsic(IrIntrinsic intrinsic) {
      if (intrinsic.Op == IrIntrinsicOp.StrEquals)
        return this.EmitSame(intrinsic.Arguments[0], intrinsic.Arguments[1]);
      if (intrinsic.Op == IrIntrinsicOp.ArrayOf) {
        this._sourceIncludes.Add("<vector>");
        return $"std::vector<{this.ElementTypeOf(intrinsic)}>{{{this.EmitElements(intrinsic.Arguments, intrinsic)}}}";
      }

      if (intrinsic.Op == IrIntrinsicOp.StrConcat)
        return this.EmitConcatenation(intrinsic.Arguments);
      if (intrinsic is { Op: IrIntrinsicOp.StrFromCodeUnits, Arguments.Count: 1 })
        return this.EmitText(intrinsic);

      if (this.BitFunction(intrinsic.Op) is { } function)
        return this.EmitBitCall(function, intrinsic, intrinsic.Arguments.Count > 1 ? $", {this.EmitAlone(intrinsic.Arguments[1])}" : "");

      if (intrinsic is { Op: IrIntrinsicOp.ViewOf, Type.IsMemory: true })
        return this.EmitMemory(intrinsic);
      if (intrinsic.Op is IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig)
        return this.EmitEndianLoad(intrinsic);
      if (this.EmitParsedWord(intrinsic) is { } word)
        return word;
      if (this.EmitUnit(intrinsic) is { } unit)
        return unit;
      if (intrinsic.Op == IrIntrinsicOp.StrFromCodeUnit && this.EmitCharacter(intrinsic.Arguments[0]) is { } character) {
        this._sourceIncludes.Add("<string>");
        return $"{this.TextType}(1, {character})";
      }

      var args = this.EmitArguments(intrinsic, intrinsic.Op is IrIntrinsicOp.ViewFill or IrIntrinsicOp.ViewToArray ? intrinsic.Arguments.Select(Whole) : intrinsic.Arguments);
      switch (intrinsic.Op) {
        case IrIntrinsicOp.ArrayCopy:
          var copy = this._tables.Holds(this.FunctionName, intrinsic.Arguments[0]) ? CppHelpers.TableCopy : CppHelpers.ArrayCopy;
          this.UseHelper(copy);
          return $"{copy}({args[0]}, {args[1]}, {args[2]}, {args[3]}, {args[4]})";
        case IrIntrinsicOp.ArrayFill:
          return this.EmitFill(intrinsic.Arguments[0], args[0], args[1]);
        case IrIntrinsicOp.ArrayClear:
          var cleared = intrinsic.Arguments[0].Type.Element!;
          return this.EmitFill(intrinsic.Arguments[0], args[0], cleared is { IsInteger: true, IsEnum: false } ? FormatIntLiteral(cleared.Integral, 0) : this.DefaultValue(cleared, null));
        case IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig: {
          var little = intrinsic.Op == IrIntrinsicOp.StoreLittle ? "true" : "false";
          var valCpp = this.CppType(intrinsic.Arguments[2].Type, inHeader: false);
          // The helper of a view writes through a view that is const.
          if (!this.TellsRangesApart && this.FrameArrayOf(intrinsic.Arguments[0]) is { } bytes)
            args[0] = this.EmitAlone(bytes);
          return $"{this.EndianAccess(intrinsic, CppHelpers.StoreEndian, CppHelpers.StoreView)}<{valCpp}, {little}>({args[0]}, {args[1]}, {args[2]})";
        }
        case >= IrIntrinsicOp.ViewOf and <= IrIntrinsicOp.Reinterpret:
          return this.EmitViewIntrinsic(intrinsic, args);
        case >= IrIntrinsicOp.Pin and <= IrIntrinsicOp.PointerCast:
          return this.EmitPointerIntrinsic(intrinsic, args);
        case >= IrIntrinsicOp.StrLength and <= IrIntrinsicOp.StrPadEnd:
          return this.EmitStringIntrinsic(intrinsic, args);
        case >= IrIntrinsicOp.EnumToString and <= IrIntrinsicOp.EnumValues:
          return this.EmitEnumIntrinsic(intrinsic, args);
        case IrIntrinsicOp.RegexTest:
          return this.EmitRegexTest(intrinsic, args[0]);
        default:
          return this.EmitScalarAndBitIntrinsic(intrinsic, args);
      }
    }

    /// <summary>The function of the header <c>bit</c> for an operation; <see langword="null"/> where the profile has none.</summary>
    private string? BitFunction(IrIntrinsicOp op) => op switch {
      IrIntrinsicOp.RotateLeft when this._profile.HasBitHeader => "std::rotl",
      IrIntrinsicOp.RotateRight when this._profile.HasBitHeader => "std::rotr",
      IrIntrinsicOp.LeadingZeroCount when this._profile.HasBitHeader => "std::countl_zero",
      IrIntrinsicOp.TrailingZeroCount when this._profile.HasBitHeader => "std::countr_zero",
      IrIntrinsicOp.PopCount when this._profile.HasBitHeader => "std::popcount",
      IrIntrinsicOp.ByteSwap when this._profile.HasByteSwap => "std::byteswap",
      _ => null
    };

    /// <summary>The arguments of an operation, a part of a text that is only parsed as a view of it.</summary>
    private string[] EmitArguments(IrIntrinsic intrinsic, IEnumerable<IrExpr> arguments) {
      var read = CppTextParts.ReadBy(intrinsic);
      return [.. arguments.Select(argument => ReferenceEquals(argument, read) ? this.EmitTextView(read!) : CppText.Alone(this.EmitHeld(argument)))];
    }

    private string EmitScalarAndBitIntrinsic(IrIntrinsic intrinsic, string[] args) {
      var type = intrinsic.Type.Integral;
      switch (intrinsic.Op) {
        case IrIntrinsicOp.Abs when type.IsFloat:
          this._sourceIncludes.Add("<cmath>");
          return $"std::fabs({args[0]})";
        case IrIntrinsicOp.Abs when !type.IsSigned:
          return args[0];
        case IrIntrinsicOp.Abs:
          this.UseHelper(CppHelpers.IntAbs);
          return $"{CppHelpers.IntAbs}({args[0]})";

        // The type is named: std::int64_t is long on one platform and long long on another, a literal always the latter.
        case IrIntrinsicOp.Min when !type.IsFloat:
          this._sourceIncludes.Add("<algorithm>");
          return $"std::min<{this.CppType(type, inHeader: false)}>({args[0]}, {args[1]})";
        case IrIntrinsicOp.Max when !type.IsFloat:
          this._sourceIncludes.Add("<algorithm>");
          return $"std::max<{this.CppType(type, inHeader: false)}>({args[0]}, {args[1]})";
        case IrIntrinsicOp.Min:
          this.UseHelper(CppHelpers.FloatMin);
          return $"{CppHelpers.FloatMin}({args[0]}, {args[1]})";
        case IrIntrinsicOp.Max:
          this.UseHelper(CppHelpers.FloatMax);
          return $"{CppHelpers.FloatMax}({args[0]}, {args[1]})";

        case IrIntrinsicOp.Clamp when HasBounds(intrinsic):
          this._sourceIncludes.Add("<algorithm>");
          return $"std::clamp<{this.CppType(type, inHeader: false)}>({args[0]}, {args[1]}, {args[2]})";
        case IrIntrinsicOp.Clamp:
          return $"{this.Helper(CppHelpers.Clamp)}<{this.CppType(type, inHeader: false)}>({args[0]}, {args[1]}, {args[2]})";
        case IrIntrinsicOp.RoundDigits:
          return $"{this.Helper(CppHelpers.RoundDigits)}<{((IrConst)intrinsic.Arguments[2]).Value}>({args[0]}, {args[1]})";

        case IrIntrinsicOp.Sign when intrinsic.Arguments[0].Type.IsFloat:
          this.UseHelper(CppHelpers.FloatSign);
          return $"{CppHelpers.FloatSign}({args[0]})";
        case IrIntrinsicOp.Sign:
          this.UseHelper(CppHelpers.IntSign);
          return $"{CppHelpers.IntSign}({args[0]})";

        case IrIntrinsicOp.Sqrt:
          this._sourceIncludes.Add("<cmath>");
          return $"std::sqrt({args[0]})";
        case IrIntrinsicOp.Floor:
          this._sourceIncludes.Add("<cmath>");
          return $"std::floor({args[0]})";
        case IrIntrinsicOp.Ceiling:
          this._sourceIncludes.Add("<cmath>");
          return $"std::ceil({args[0]})";
        case IrIntrinsicOp.Truncate:
          this._sourceIncludes.Add("<cmath>");
          return $"std::trunc({args[0]})";
        case IrIntrinsicOp.RoundEven:
          this._sourceIncludes.Add("<cmath>");
          return $"std::nearbyint({args[0]})";
        case IrIntrinsicOp.RoundAway:
          this._sourceIncludes.Add("<cmath>");
          return $"std::round({args[0]})";
        case IrIntrinsicOp.RoundHalfUp:
          this.UseHelper(CppHelpers.RoundHalfUp);
          return $"{CppHelpers.RoundHalfUp}({args[0]})";
        case IrIntrinsicOp.ToInt32:
          this.UseHelper(CppHelpers.ToInt32);
          return $"{CppHelpers.ToInt32}({args[0]})";
        case IrIntrinsicOp.ToUint32:
          this.UseHelper(CppHelpers.ToInt32);
          return $"static_cast<std::uint32_t>({CppHelpers.ToInt32}({args[0]}))";
        case IrIntrinsicOp.ParseIntEcma:
          this.UseHelper(CppHelpers.ParseIntEcma);
          return $"{CppHelpers.ParseIntEcma}({this.ParsedText(args)})";
        case IrIntrinsicOp.ParseNumberEcma:
          return $"{this.Helper(CppHelpers.ParseIntEcma, CppHelpers.DecimalEnd, CppHelpers.DecimalValue, CppHelpers.ParseRealEcma, CppHelpers.ParseNumberEcma)}({this.NumberText(args[0], WhitespaceSet.Ecma)})";
        case IrIntrinsicOp.ParseFloatEcma:
          return $"{this.Helper(CppHelpers.DecimalEnd, CppHelpers.DecimalValue, CppHelpers.ParseRealEcma, CppHelpers.ParseFloatEcma)}({this.NumberText(args[0], WhitespaceSet.Ecma)})";
        case IrIntrinsicOp.ParseDotNet when type.IsFloat:
          return $"{this.Helper(CppHelpers.DecimalEnd, CppHelpers.DecimalValue, CppHelpers.NetNumber, CppHelpers.ParseRealNet)}<{this.CppType(type, inHeader: false)}>({this.NumberText(args[0], WhitespaceSet.DotNet)})";
        case IrIntrinsicOp.ParseDotNet:
          return $"{this.Helper(CppHelpers.NetNumber, CppHelpers.ParseNet)}<{this.CppType(type, inHeader: false)}>({this.NumberText(args[0], WhitespaceSet.DotNet)})";
        case IrIntrinsicOp.CopySign:
          this._sourceIncludes.Add("<cmath>");
          return $"std::copysign({args[0]}, {args[1]})";

        case IrIntrinsicOp.IsNaN:
          this._sourceIncludes.Add("<cmath>");
          return $"std::isnan({args[0]})";
        case IrIntrinsicOp.IsInfinity:
          this._sourceIncludes.Add("<cmath>");
          return $"std::isinf({args[0]})";
        case IrIntrinsicOp.IsFinite:
          this._sourceIncludes.Add("<cmath>");
          return $"std::isfinite({args[0]})";
        case IrIntrinsicOp.IsNegative:
          this._sourceIncludes.Add("<cmath>");
          return $"std::signbit({args[0]})";
        case IrIntrinsicOp.IsNormal:
          this._sourceIncludes.Add("<cmath>");
          return $"std::isnormal({args[0]})";
        case IrIntrinsicOp.IsSubnormal:
          this._sourceIncludes.Add("<cmath>");
          return $"(std::fpclassify({args[0]}) == FP_SUBNORMAL)";
        case IrIntrinsicOp.IsInteger:
          this._sourceIncludes.Add("<cmath>");
          return $"[&]() {{ auto ply_v = {args[0]}; return std::isfinite(ply_v) && std::trunc(ply_v) == ply_v; }}()";

        case IrIntrinsicOp.FloatBits or IrIntrinsicOp.BitsFloat: {
          var dstCpp = this.CppType(intrinsic.Type, inHeader: false);
          if (this._profile.HasBitHeader) {
            this._sourceIncludes.Add("<bit>");
            return $"std::bit_cast<{dstCpp}>({args[0]})";
          }
          this.UseHelper(CppHelpers.BitCast17);
          return $"{CppHelpers.BitCast17}<{dstCpp}>({args[0]})";
        }

        case IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight: {
          var helper = intrinsic.Op == IrIntrinsicOp.RotateLeft ? CppHelpers.Rotl17 : CppHelpers.Rotr17;
          this.UseHelper(helper);
          return $"{helper}<{this.CppType(type, inHeader: false)}>({args[0]}, {args[1]})";
        }

        case IrIntrinsicOp.LeadingZeroCount or IrIntrinsicOp.TrailingZeroCount or IrIntrinsicOp.PopCount: {
          var utype = this.UnsignedCppType(intrinsic.Arguments[0].Type.Integral);
          var helper = intrinsic.Op switch {
            IrIntrinsicOp.LeadingZeroCount => CppHelpers.Clz17,
            IrIntrinsicOp.TrailingZeroCount => CppHelpers.Ctz17,
            _ => CppHelpers.PopCount17
          };
          this.UseHelper(helper);
          return $"{helper}<{utype}>({args[0]})";
        }

        case IrIntrinsicOp.ByteSwap:
          if (type.Bits == 8)
            return args[0];
          this.UseHelper(CppHelpers.ByteSwap);
          return $"{CppHelpers.ByteSwap}<{this.CppType(type, inHeader: false)}>({args[0]})";

        case IrIntrinsicOp.ParallelBitExtract:
          this.UseHelper(CppHelpers.Pext);
          return $"{CppHelpers.Pext}<{this.CppType(type, inHeader: false)}>({args[0]}, {args[1]})";

        case IrIntrinsicOp.ParallelBitDeposit:
          this.UseHelper(CppHelpers.Pdep);
          return $"{CppHelpers.Pdep}<{this.CppType(type, inHeader: false)}>({args[0]}, {args[1]})";

        case IrIntrinsicOp.HighWord:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::uint32_t>(static_cast<std::uint64_t>({args[0]}) >> 32)";

        case IrIntrinsicOp.JoinWords:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::int64_t>((static_cast<std::uint64_t>({args[0]}) << 32) | static_cast<std::uint64_t>({args[1]}))";

        case IrIntrinsicOp.FormatDotNet or IrIntrinsicOp.FormatEcma: {
          var argType = intrinsic.Arguments[0].Type;
          if (argType.IsFloat) {
            this.UseHelper(CppHelpers.FormatFloat);
            var dotnet = intrinsic.Op == IrIntrinsicOp.FormatDotNet ? "true" : "false";
            return this.Ascii($"{CppHelpers.FormatFloat}<{this.CppType(argType, inHeader: false)}, {dotnet}>({args[0]})");
          }
          this._sourceIncludes.Add("<string>");
          return this.Ascii($"std::to_string({args[0]})");
        }

        case IrIntrinsicOp.FixedEcma:
          this.UseHelper(CppHelpers.FormatFloat);
          this.UseHelper(CppHelpers.ToFixed);
          return this.Ascii($"{CppHelpers.ToFixed}({args[0]}, {args[1]})");

        case IrIntrinsicOp.FixedDotNet:
          this.UseHelper(CppHelpers.FixedNet);
          return this.Ascii($"{CppHelpers.FixedNet}({args[0]}, {args[1]})");

        case IrIntrinsicOp.FormatRadix: {
          var (radix, digits, upper, mode) = NumberTextOperations.RadixOf(intrinsic)!.Value;
          var integer = intrinsic.Arguments[0].Type.Integral;
          this.UseHelper(CppHelpers.ToRadix);
          var parameters = radix.ToString(CultureInfo.InvariantCulture);
          if (digits > 1 || upper)
            parameters += ", " + Math.Max(digits, 1).ToString(CultureInfo.InvariantCulture) + (upper ? ", true" : "");
          // Two's complement writes the bits of the type, which are the digits of the unsigned one.
          var value = mode == RadixMode.TwoComplement && integer.IsSigned ? $"static_cast<{this.UnsignedCppType(integer)}>({args[0]})" : args[0];
          return this.Ascii($"{CppHelpers.ToRadix}<{parameters}>({value})");
        }

        case IrIntrinsicOp.FormatBoolDotNet:
          this._sourceIncludes.Add("<string>");
          return $"({this.EmitExpr(intrinsic.Arguments[0])} ? {this.EmitStringLiteral("True")} : {this.EmitStringLiteral("False")})";

        case IrIntrinsicOp.FormatBoolEcma:
          this._sourceIncludes.Add("<string>");
          return $"({this.EmitExpr(intrinsic.Arguments[0])} ? {this.EmitStringLiteral("true")} : {this.EmitStringLiteral("false")})";

        default:
          return this.ReportUnsupportedIntrinsic(intrinsic.Op);
      }
    }

    private string EmitStringIntrinsic(IrIntrinsic intrinsic, string[] args) {
      string AsString(int index) {
        if (intrinsic.Arguments[index].Type.Representation == IrType.String)
          return args[index];
        this._sourceIncludes.Add("<string>");
        return this.TextOfUnit(args[index]);
      }

      switch (intrinsic.Op) {
        case IrIntrinsicOp.StrLength:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::int32_t>({CppText.Member(args[0], "size()")})";
        case IrIntrinsicOp.StrCodeUnitAt:
          this.UseHelper(CppHelpers.StrCodeUnitAt);
          return $"{CppHelpers.StrCodeUnitAt}({args[0]}, {args[1]})";
        case IrIntrinsicOp.StrFromCodeUnit:
          this._sourceIncludes.Add("<string>");
          return this.TextOfUnit(args[0]);
        case IrIntrinsicOp.StrFromCodeUnits:
          this.UseHelper(CppHelpers.StrFromCodeUnits);
          return $"{CppHelpers.StrFromCodeUnits}({args[0]}, {args[1]}, {args[2]})";
        case IrIntrinsicOp.StrToCodeUnits:
          this.UseHelper(CppHelpers.StrToCodeUnits);
          return $"{CppHelpers.StrToCodeUnits}({args[0]})";
        case IrIntrinsicOp.StrRepeat:
          this.UseHelper(CppHelpers.StrRepeat);
          return $"{CppHelpers.StrRepeat}({AsString(0)}, {args[1]})";
        case IrIntrinsicOp.StrSubstring:
          this.UseHelper(CppHelpers.StrSubstring);
          return args.Length == 2
            ? $"[&]() {{ const auto& ply_s = {args[0]}; const std::int32_t ply_i = {args[1]}; return {CppHelpers.StrSubstring}(ply_s, ply_i, static_cast<std::int32_t>(ply_s.size()) - ply_i); }}()"
            : $"{CppHelpers.StrSubstring}({args[0]}, {args[1]}, {args[2]})";
        case IrIntrinsicOp.StrCompareOrdinal:
          this.UseHelper(CppHelpers.StrCompare);
          return $"{CppHelpers.StrCompare}({args[0]}, {args[1]})";
        case IrIntrinsicOp.StrIndexOf:
          this.UseHelper(CppHelpers.StrIndexOf);
          return args.Length == 2
            ? $"{CppHelpers.StrIndexOf}({args[0]}, {AsString(1)}, 0)"
            : $"{CppHelpers.StrIndexOf}({args[0]}, {AsString(1)}, {args[2]})";
        case IrIntrinsicOp.StrLastIndexOf:
          this.UseHelper(CppHelpers.StrLastIndexOf);
          return args.Length == 2
            ? $"[&]() {{ const auto& ply_s = {args[0]}; return {CppHelpers.StrLastIndexOf}(ply_s, {AsString(1)}, static_cast<std::int32_t>(ply_s.size())); }}()"
            : $"{CppHelpers.StrLastIndexOf}({args[0]}, {AsString(1)}, {args[2]})";
        case IrIntrinsicOp.StrStartsWith:
          this.UseHelper(CppHelpers.StrStartsWith);
          return $"{CppHelpers.StrStartsWith}({args[0]}, {AsString(1)})";
        case IrIntrinsicOp.StrEndsWith:
          this.UseHelper(CppHelpers.StrEndsWith);
          return $"{CppHelpers.StrEndsWith}({args[0]}, {AsString(1)})";
        case IrIntrinsicOp.StrContains:
          return $"({CppText.Member(args[0], $"find({AsString(1)})")} != {this.TextType}::npos)";
        case IrIntrinsicOp.StrReplaceAll:
          this.UseHelper(CppHelpers.StrReplaceAll);
          return $"{CppHelpers.StrReplaceAll}({args[0]}, {AsString(1)}, {AsString(2)})";
        case IrIntrinsicOp.StrReplaceFirst:
          this.UseHelper(CppHelpers.StrReplaceFirst);
          return $"{CppHelpers.StrReplaceFirst}({args[0]}, {args[1]}, {args[2]})";
        case IrIntrinsicOp.StrSplit:
          this.UseHelper(CppHelpers.StrSplit);
          return this.Texts(intrinsic, $"{CppHelpers.StrSplit}({args[0]}, {AsString(1)}, {args[2]})");
        case IrIntrinsicOp.StrJoin:
          this.UseHelper(CppHelpers.StrJoin);
          return $"{CppHelpers.StrJoin}({this.EmitText(intrinsic.Arguments[0])}, {args[1]})";
        case IrIntrinsicOp.StrTrim:
          this.UseHelper(CppHelpers.StrTrim);
          return $"{CppHelpers.StrTrim}({args[0]}, {this.Whitespace(intrinsic.Arguments[1])}, true, true)";
        case IrIntrinsicOp.StrTrimStart:
          this.UseHelper(CppHelpers.StrTrim);
          return $"{CppHelpers.StrTrim}({args[0]}, {this.Whitespace(intrinsic.Arguments[1])}, true, false)";
        case IrIntrinsicOp.StrTrimEnd:
          this.UseHelper(CppHelpers.StrTrim);
          return $"{CppHelpers.StrTrim}({args[0]}, {this.Whitespace(intrinsic.Arguments[1])}, false, true)";
        case IrIntrinsicOp.StrPadStart:
          this.UseHelper(CppHelpers.StrPad);
          return $"{CppHelpers.StrPad}({args[0]}, {args[1]}, {args[2]}, true)";
        default:
          this.UseHelper(CppHelpers.StrPad);
          return $"{CppHelpers.StrPad}({args[0]}, {args[1]}, {args[2]}, false)";
      }
    }

    /// <summary>The strings a helper gives, as the elements of a container some of whose strings may be <c>null</c>.</summary>
    private string Texts(IrExpr made, string code) => this.FormOf(made)!.Element!.IsOptionalText
      ? $"[&]() {{ const auto ply_texts = {code}; return {this.HeldTypeOf(made)}(ply_texts.begin(), ply_texts.end()); }}()"
      : code;

    private string EmitEnumIntrinsic(IrIntrinsic intrinsic, string[] args) {
      var enumType = (intrinsic.Arguments[0].Type.EnumType ?? intrinsic.Type.EnumType)!;
      var enumName = this._typeNames[enumType];
      var underlyingCpp = this.CppType(enumType.Underlying, inHeader: false);
      var memberNames = this._enumMembers[enumType];

      switch (intrinsic.Op) {
        case IrIntrinsicOp.EnumHasFlag: {
          var (value, flag) = ($"static_cast<{underlyingCpp}>({args[0]})", $"static_cast<{underlyingCpp}>({args[1]})");
          // No bit of the flag is missing in the value: that names the flag once.
          return IsNamed(intrinsic.Arguments[1]) ? $"(({value} & {flag}) == {flag})" : $"((~{value} & {flag}) == 0)";
        }
        case IrIntrinsicOp.EnumIsDefined: {
          var checks = enumType.Members.Select(m => $"ply_e == {enumName}::{memberNames[m]}");
          return $"[&]() {{ auto ply_e = {args[0]}; return {string.Join(" || ", checks)}; }}()";
        }
        case IrIntrinsicOp.EnumNames:
          this._sourceIncludes.Add("<string>");
          this._sourceIncludes.Add("<vector>");
          return $"std::vector<{this.ElementTypeOf(intrinsic)}>{{{string.Join(", ", enumType.Ordered.Select(m => this.EmitStringLiteral(m.Name)))}}}";
        case IrIntrinsicOp.EnumValues:
          this._sourceIncludes.Add("<vector>");
          return $"std::vector<{enumName}>{{{string.Join(", ", enumType.Ordered.Select(m => $"{enumName}::{memberNames[m]}"))}}}";
        case IrIntrinsicOp.EnumToString: {
          this._sourceIncludes.Add("<string>");
          var cases = string.Join(" ", enumType.Members.Select(m => $"case {enumName}::{memberNames[m]}: return {this.EmitStringLiteral(m.Name)};"));
          return $"[&]() -> {this.TextType} {{ auto ply_e = {args[0]}; switch (ply_e) {{ {cases} default: return {this.Ascii($"std::to_string(static_cast<{underlyingCpp}>(ply_e))")}; }} }}()";
        }
        default: {
          this._sourceIncludes.Add("<stdexcept>");
          this._sourceIncludes.Add("<string>");
          var checks = string.Join(" ", enumType.Members.Select(m => $"if (ply_s == {this.EmitStringLiteral(m.Name)}) return {enumName}::{memberNames[m]};"));
          return $"[&]() -> {enumName} {{ const auto& ply_s = {args[0]}; {checks} {this.LibraryThrown(IrExceptionClass.ArgumentException, "unknown enum member")}; }}()";
        }
      }
    }

    /// <summary>The collection itself, then its indices, keys and elements with exactly the types it has them in.</summary>
    private string[] EmitCollectionArguments(IrCollection collection) {
      var arguments = collection.Arguments;
      if (arguments.Count == 0)
        return [];
      if (collection.Op == IrCollectionOp.ListCount && this.FrontOf(arguments[0]) is { } front)
        return [front];

      var form = this.FormOf(arguments[0]);
      var isMap = arguments[0].Type.Kind == IrTypeKind.Map;
      return [this.EmitHeld(arguments[0]), .. arguments.Skip(1).Select((value, index)
        => CppText.Alone(this.EmitTyped(value, value.Type, isMap && index == 0 ? form?.Key : form?.Element)))];
    }

    private string EmitCollection(IrCollection collection) {
      if (collection.Op == IrCollectionOp.ListOf) {
        this._sourceIncludes.Add("<vector>");
        return $"std::vector<{this.ElementTypeOf(collection)}>{{{this.EmitElements(collection.Arguments, collection)}}}";
      }

      if (collection is { Op: IrCollectionOp.ListSet, Arguments: [var list, var index, var given] }) {
        var element = new IrCollection(IrCollectionOp.ListGet, list.Type.Element!, [list, index]);
        var place = this.EmitCollection(element);
        return $"({this.EmitCompound(place, element, given) ?? $"{place} = {(given is IrConst ? this.EmitGiven(given) : CppText.Alone(this.EmitTyped(given, given.Type, this.FormOf(list)?.Element)))}"})";
      }

      if (collection is { Op: IrCollectionOp.ListGet, Arguments: [var holder, var at] })
        return this.KnownElement(holder, at) ?? $"{this.Helper(this.ListElement)}({CppText.Alone(this.EmitHeld(holder))}, {this.EmitIndex(at)})";

      var args = this.EmitCollectionArguments(collection);
      // The collection as an argument; a member is taken from args[0].
      var held = args.Length == 0 ? "" : CppText.Alone(args[0]);
      switch (collection.Op) {
        case IrCollectionOp.ListNew:
          return $"{this.HeldTypeOf(collection)}{{}}";
        case IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray:
          return Made(this.HeldTypeOf(collection), held);
        case IrCollectionOp.ListCount:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::int32_t>({CppText.Member(args[0], "size()")})";
        case IrCollectionOp.ListAdd:
          return CppText.Member(args[0], $"push_back({(collection.Arguments[1] is IrConst number ? this.EmitGiven(number) : args[1])})");
        case IrCollectionOp.ListInsert:
          this.UseHelper(CppHelpers.ListInsert);
          return $"{CppHelpers.ListInsert}({held}, {args[1]}, {args[2]})";
        case IrCollectionOp.ListRemoveAt:
          this.UseHelper(CppHelpers.ListRemoveAt);
          return $"{CppHelpers.ListRemoveAt}({held}, {args[1]})";
        case IrCollectionOp.ListRemoveLast:
          if (collection.Type.IsObject) {
            this.UseHelper(CppHelpers.ListRemoveLastRef);
            return $"{CppHelpers.ListRemoveLastRef}({held})";
          }
          this.UseHelper(CppHelpers.ListRemoveLast);
          return $"{CppHelpers.ListRemoveLast}({held})";
        case IrCollectionOp.ListClear:
          return CppText.Member(args[0], "clear()");
        case IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero:
          return $"({this.SearchOf(collection)}({held}, {args[1]}) >= 0)";
        case IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict:
          return $"{this.SearchOf(collection)}({held}, {args[1]})";
        case IrCollectionOp.MapNew or IrCollectionOp.SetNew:
          return $"{this.HeldTypeOf(collection)}{{}}";
        case IrCollectionOp.MapCount or IrCollectionOp.SetCount:
          return CppText.Member(args[0], "count()");
        case IrCollectionOp.MapGet:
          return CppText.Member(args[0], $"get({args[1]})");
        case IrCollectionOp.MapTryGet:
          return collection.Type.IsObject
            ? CppText.Member(args[0], $"try_get_ref({args[1]})")
            : CppText.Member(args[0], $"try_get_opt({args[1]})");
        case IrCollectionOp.MapContainsKey:
          return CppText.Member(args[0], $"contains_key({args[1]})");
        case IrCollectionOp.MapPut:
          return CppText.Member(args[0], $"put({args[1]}, {args[2]})");
        case IrCollectionOp.MapAdd:
          return CppText.Member(args[0], $"add({args[1]}, {args[2]})");
        case IrCollectionOp.MapTryAdd:
          return CppText.Member(args[0], $"try_add({args[1]}, {args[2]})");
        case IrCollectionOp.MapRemove or IrCollectionOp.SetRemove:
          return CppText.Member(args[0], $"remove({args[1]})");
        case IrCollectionOp.MapClear or IrCollectionOp.SetClear:
          return CppText.Member(args[0], "clear()");
        case IrCollectionOp.SetAdd:
          return CppText.Member(args[0], $"add({args[1]})");
        default:
          // SetContains
          return CppText.Member(args[0], $"contains({args[1]})");
      }
    }

    /// <summary>The helper that finds an element as a search compares it (#4540): <c>==</c> does where it says the same.</summary>
    private string SearchOf(IrCollection search) {
      var element = search.Arguments[0].Type.Element!;
      var isPlain = search.Op == IrCollectionOp.ListIndexOfStrict || search.Arguments[1] is IrNull or IrNone
        || !(element.IsFloat || ComparesInside(element)) || (element.IsObject && search.Op == IrCollectionOp.ListIncludesSameValueZero);
      return isPlain ? this.Helper(CppHelpers.ListIndexOf) : this.Helper(CppHelpers.ValueEquals, CppHelpers.ListIndexOfEquals);
    }

    /// <summary>Whether two values may be equal though <c>==</c> says no (#4540): a record compares its fields, an optional number what it holds.</summary>
    private static bool ComparesInside(IrType type) => type.ClassType is { IsRecord: true } || IsOptionalFloat(type);

    private static bool IsOptionalFloat(IrType type) => type is { IsOptional: true, Underlying.IsFloat: true };

    /// <summary>
    /// Whether an expression may be written twice (#3382): it names a value that is there already, so that it has no
    /// effect, computes nothing and is the same value both times.
    /// </summary>
    private static bool IsNamed(IrExpr expression) => expression switch {
      IrConst or IrLocalRef or IrGlobalRef or IrRefLoad or IrConstRef => true,
      IrFieldLoad load => IsNamed(load.Target),
      _ => false
    };

    /// <summary>What a copy or a fill goes over: the container where the range is the view of all of it, else the range itself.</summary>
    private static IrExpr Whole(IrExpr range)
      => range is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.Kind: IrTypeKind.Array or IrTypeKind.List } container] } ? container : range;

    /// <summary>Fills a container or a view; the algorithm of the library takes its two ends, which only a name has twice.</summary>
    private string EmitFill(IrExpr range, string code, string value) {
      if (!IsNamed(range)) {
        this.UseHelper(CppHelpers.Fill);
        return $"{CppHelpers.Fill}({code}, {value})";
      }

      this._sourceIncludes.Add("<algorithm>");
      return $"std::fill({CppText.Member(code, "begin()")}, {CppText.Member(code, "end()")}, {value})";
    }

    /// <summary>The elements of a range as a new array; a vector a call has just made is taken as it is.</summary>
    private string EmitCopy(IrExpr copy, IrExpr range, string code) {
      var element = this.ElementTypeOf(copy);
      this._sourceIncludes.Add("<vector>");
      if (IsNamed(range))
        return $"std::vector<{element}>({CppText.Member(code, "begin()")}, {CppText.Member(code, "end()")})";
      if (CppForm.IsContainer(range.Type) && range.Type.Element == copy.Type.Element && this.FormOf(range) is not { Length: not null } && !this._tables.Holds(this.FunctionName, range))
        return Made($"std::vector<{element}>", code);

      this.UseHelper(CppHelpers.ToVector);
      return $"{CppHelpers.ToVector}<{element}>({code})";
    }

    private string EmitViewIntrinsic(IrIntrinsic intrinsic, string[] args) {
      switch (intrinsic.Op) {
        case IrIntrinsicOp.ViewOf: {
          var dstSpan = this.CppType(intrinsic.Type, inHeader: false);
          if ((this.TableOf(intrinsic) ?? this.WholeOf(intrinsic)) is not null)
            return $"{dstSpan}({args[0]})";

          this.UseHelper(CppHelpers.ViewOf);
          return $"{CppHelpers.ViewOf}<{dstSpan}>({string.Join(", ", args)})";
        }
        case IrIntrinsicOp.Slice:
          this.UseHelper(CppHelpers.ViewSlice);
          return $"{CppHelpers.ViewSlice}({string.Join(", ", args)})";
        case IrIntrinsicOp.ViewLength:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::int32_t>({CppText.Member(args[0], "size()")})";
        case IrIntrinsicOp.ViewCopy:
          this.UseHelper(CppHelpers.ViewCopy);
          return $"{CppHelpers.ViewCopy}({args[0]}, {args[1]})";
        case IrIntrinsicOp.ViewTryCopy:
          this.UseHelper(CppHelpers.ViewTryCopy);
          return $"{CppHelpers.ViewTryCopy}({args[0]}, {args[1]})";
        case IrIntrinsicOp.ViewFill:
          return this.EmitFill(Whole(intrinsic.Arguments[0]), args[0], args[1]);
        case IrIntrinsicOp.ViewEqual:
          this.UseHelper(CppHelpers.ViewEqual);
          return $"{CppHelpers.ViewEqual}({args[0]}, {args[1]})";
        case IrIntrinsicOp.ViewToArray:
          return this.EmitCopy(intrinsic, Whole(intrinsic.Arguments[0]), args[0]);
        default: {
          // Reinterpret
          this.UseHelper(CppHelpers.ViewReinterpret);
          var dstSpan = this.CppType(intrinsic.Type, inHeader: false);
          return $"{CppHelpers.ViewReinterpret}<{dstSpan}>({args[0]})";
        }
      }
    }

    /// <summary>A memory of an array, which it shares, or of another memory; where nothing shares the array, it ends before the array does.</summary>
    private string EmitMemory(IrIntrinsic made) {
      var array = made.Arguments[0];
      var held = !CppForm.IsContainer(array.Type) || this.FormOf(array) is not { IsShared: true } form ? CppText.Alone(this.EmitHeld(array))
        : form.MayBeNull && !this.IsPresent(array) ? $"{this.Helper(CppHelpers.NonNull)}({this.EmitAlone(array)})" : this.EmitAlone(array);
      var whole = $"{this.CppType(made.Type, inHeader: false)}({held})";
      return made.Arguments.Count == 1 ? whole : $"{this.Helper(CppHelpers.ViewSlice)}({whole}, {string.Join(", ", made.Arguments.Skip(1).Select(this.EmitAlone))})";
    }

    private string EmitPointerIntrinsic(IrIntrinsic intrinsic, string[] args) {
      switch (intrinsic.Op) {
        case IrIntrinsicOp.Pin: {
          this.UseHelper(CppHelpers.Pin);
          var elemCpp = this.CppType(intrinsic.Type.Element!, inHeader: false);
          return $"{CppHelpers.Pin}<{elemCpp}>({string.Join(", ", args)})";
        }
        case IrIntrinsicOp.AddressOf:
          return $"(&{CppText.Operand(args[0])})";
        case IrIntrinsicOp.PointerAdd:
          this.UseHelper(CppHelpers.PtrAdd);
          return $"{CppHelpers.PtrAdd}({args[0]}, {args[1]})";
        case IrIntrinsicOp.PointerDifference:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::int64_t>({CppText.Operand(args[0])} - {CppText.Operand(args[1])})";
        case IrIntrinsicOp.PointerEqual:
          return $"({CppText.Operand(args[0])} == {CppText.Operand(args[1])})";
        case IrIntrinsicOp.PointerNotEqual:
          return $"({CppText.Operand(args[0])} != {CppText.Operand(args[1])})";
        case IrIntrinsicOp.PointerLess:
          return $"({CppText.Operand(args[0])} < {CppText.Operand(args[1])})";
        case IrIntrinsicOp.PointerLessOrEqual:
          return $"({CppText.Operand(args[0])} <= {CppText.Operand(args[1])})";
        case IrIntrinsicOp.PointerGreater:
          return $"({CppText.Operand(args[0])} > {CppText.Operand(args[1])})";
        case IrIntrinsicOp.PointerGreaterOrEqual:
          return $"({CppText.Operand(args[0])} >= {CppText.Operand(args[1])})";
        case IrIntrinsicOp.PointerLoad:
          this.UseHelper(CppHelpers.PtrLoad);
          return $"{CppHelpers.PtrLoad}({args[0]})";
        case IrIntrinsicOp.PointerStore:
          this.UseHelper(CppHelpers.PtrStore);
          return $"{CppHelpers.PtrStore}({args[0]}, {args[1]})";
        default:
          // PointerCast
          return $"reinterpret_cast<{this.CppType(intrinsic.Type, inHeader: false)}>({args[0]})";
      }
    }

    /// <param name="lambda">The lambda.</param>
    /// <param name="isInPlace">Whether it is called where it is made (<see cref="CppInPlace"/>) and so names every variable around it.</param>
    private string EmitLambda(IrLambda lambda, bool isInPlace = false) {
      var savedAsync = this._asyncElementType;
      var savedSeq = this._seqVecName;
      var savedLocals = new Dictionary<IrLocal, string>(this._locals);
      var savedNames = this._variableNames;
      this._asyncElementType = null;
      this._seqVecName = null;

      var taken = new HashSet<string>(this._locals.Values, StringComparer.Ordinal);
      foreach (var p in lambda.Parameters) {
        var name = CppNaming.Free(CppNaming.Identifier(p.Name, "p"), taken.Contains);
        taken.Add(name);
        this._locals[p] = name;
      }
      foreach (var local in lambda.Locals) {
        var name = CppNaming.Free(CppNaming.Identifier(local.Name, "v"), taken.Contains);
        taken.Add(name);
        this._locals[local] = name;
      }

      this._variableNames = [.. savedNames, .. taken];
      var captures = new List<string>();
      var hasThis = false;
      if (isInPlace)
        captures.Add("&");
      foreach (var cap in isInPlace ? [] : lambda.Captures) {
        if (ReferenceEquals(cap, this._currentThis)) {
          if (!hasThis) {
            captures.Add("this");
            hasThis = true;
          }
        } else {
          captures.Add(this._locals[cap]);
        }
      }

      var usedLocals = CollectReferencedLocals(lambda.Body);
      var paramDecls = new List<string>(lambda.Parameters.Count);
      var cellBinds = new System.Text.StringBuilder();
      foreach (var p in lambda.Parameters) {
        var pname = this._locals[p];
        var ptype = this.TypeOf(p);
        var attr = usedLocals.Contains(p) ? "" : "[[maybe_unused]] ";
        paramDecls.Add($"{attr}{ptype} {pname}");
        if (this._capturedLocals.Contains(p)) {
          this._sourceIncludes.Add("<memory>");
          var cell = CppNaming.Free("ply_cell_" + pname, taken.Contains);
          taken.Add(cell);
          this._locals[p] = cell;
          cellBinds.Append("  auto ").Append(cell).Append(" = std::make_shared<").Append(ptype).Append(">(").Append(pname).Append(");\n");
        }
      }

      var retType = this.CppType(lambda.ReturnType, inHeader: false, this.FormOf(lambda)?.Element);
      var body = new System.Text.StringBuilder();
      body.Append(cellBinds);
      var depth = isInPlace ? this._depth : 0;
      this.EmitBlockStatements(lambda.Body, body, depth + 1);

      this._locals.Clear();
      foreach (var pair in savedLocals)
        this._locals[pair.Key] = pair.Value;
      this._variableNames = savedNames;
      this._asyncElementType = savedAsync;
      this._seqVecName = savedSeq;

      return $"[{string.Join(", ", captures)}]({string.Join(", ", paramDecls)}) -> {retType} {{\n{body}{Indent(depth)}}}";
    }

    /// <summary>
    /// A call of a function value, whose operands stand in the order of the source (<see cref="CppOperandOrder"/>): C++
    /// evaluates the function before the arguments. One made where it is called is never <c>null</c>.
    /// </summary>
    private string EmitInvoke(IrInvoke invoke) {
      if (CppInPlace.Of(invoke) is { } inPlace)
        return $"{this.EmitLambda(inPlace, true)}()";

      var arguments = string.Join(", ", invoke.Arguments.Select(this.EmitGiven));
      if (CppOperandOrder.IsMade(invoke.Callee))
        return $"{this.EmitExpr(invoke.Callee)}({arguments})";

      this.UseHelper(CppHelpers.NonNullFn);
      return $"{CppHelpers.NonNullFn}({this.EmitCallee(invoke.Callee, null)})({arguments})";
    }

    private string EmitFunctionRef(IrFunctionRef funcRef) {
      var form = this.FormOf(funcRef);
      var sig = funcRef.Type.Signature!;
      var target = this.Reach(this._functionNames[funcRef.Function]);
      var parms = new List<string>(sig.Parameters.Count);
      var argNames = new List<string>(sig.Parameters.Count);
      for (var i = 0; i < sig.Parameters.Count; ++i) {
        var name = "ply_p" + i.ToString(CultureInfo.InvariantCulture);
        parms.Add($"{this.CppType(sig.Parameters[i], inHeader: false, form?.Part(i + 1))} {name}");
        argNames.Add(name);
      }
      var ret = this.CppType(sig.Result, inHeader: false, form?.Element);
      var retPrefix = sig.Result.Representation == IrType.Void ? "" : "return ";
      return $"[]({string.Join(", ", parms)}) -> {ret} {{ {retPrefix}{target}({string.Join(", ", argNames)}); }}";
    }

    private string EmitBoundMethod(IrBoundMethod bound) {
      var form = this.FormOf(bound);
      var sig = bound.Type.Signature!;
      var methodName = this._methodNames[bound.Method];
      var parms = new List<string>(sig.Parameters.Count);
      var argNames = new List<string>(sig.Parameters.Count);
      for (var i = 0; i < sig.Parameters.Count; ++i) {
        var name = "ply_p" + i.ToString(CultureInfo.InvariantCulture);
        parms.Add($"{this.CppType(sig.Parameters[i], inHeader: false, form?.Part(i + 1))} {name}");
        argNames.Add(name);
      }
      var ret = this.CppType(sig.Result, inHeader: false, form?.Element);
      var retPrefix = sig.Result.Representation == IrType.Void ? "" : "return ";
      if (bound.Receiver is null) {
        var owner = this._classFunctionOwners[bound.Method.Function];
        return $"[]({string.Join(", ", parms)}) -> {ret} {{ {retPrefix}{this._typeNames[owner]}::{methodName}({string.Join(", ", argNames)}); }}";
      }

      this.UseHelper(CppHelpers.NonNull);
      var recv = this.EmitExpr(bound.Receiver);
      var cap = this.Temp("ply_r");
      var callTarget = bound.Kind == IrMethodCallKind.Base
        ? $"{cap}->{this._typeNames[this._classFunctionOwners[bound.Method.Function]]}::{methodName}"
        : $"{cap}->{methodName}";
      return $"[{cap} = {CppHelpers.NonNull}({recv})]({string.Join(", ", parms)}) -> {ret} {{ {retPrefix}{callTarget}({string.Join(", ", argNames)}); }}";
    }

    private string EmitAsync(IrAsync asyncExpr) {
      this.UseTypeHelper(CppHelpers.PlyTask, inHeader: false);
      switch (asyncExpr.Op) {
        case IrAsyncOp.Completed:
          return "PlyTask<void>::completed()";
        case IrAsyncOp.FromResult: {
          var arg = asyncExpr.Arguments[0];
          return $"PlyTask<{this.CppType(arg.Type, inHeader: false, this.FormOf(asyncExpr)?.Element)}>::from_result({this.EmitAlone(arg)})";
        }
        default: {
          this.UseHelper(CppHelpers.WhenAll);
          var args = string.Join(", ", asyncExpr.Arguments.Select(this.EmitAlone));
          if (asyncExpr.Type.Element?.Representation == IrType.Void)
            return $"ply_when_all_void({{{args}}})";
          var results = this.FormOf(asyncExpr)?.Element;
          var elemCpp = this.CppType(asyncExpr.Type.Element!.Element!, inHeader: false, results?.Element);
          var held = results is { IsShared: true } ? ", " + this.CppType(asyncExpr.Type.Element, inHeader: false, results) : "";
          return $"ply_when_all_list<{elemCpp}{held}>({{{args}}})";
        }
      }
    }

    private string EmitArraySequence(IrArraySequence arraySeq) {
      this._sourceIncludes.Add("<functional>");
      this._sourceIncludes.Add("<vector>");
      var elemCpp = this.ElementTypeOf(arraySeq);
      var arrVar = this.Temp("ply_arr");
      var held = this.FormOf(arraySeq.Array) is not { IsShared: true } form ? arrVar : form.MayBeNull ? $"{CppHelpers.Deref}({arrVar})" : $"*{arrVar}";
      if (held.StartsWith(CppHelpers.Deref, StringComparison.Ordinal))
        this.UseHelper(CppHelpers.Deref);
      return $"[{arrVar} = {this.EmitAlone(arraySeq.Array)}]() -> std::vector<{elemCpp}> {{ return {held}; }}";
    }

    private string EmitGenericEquals(IrGenericEquals eq) {
      var l = this.EmitExpr(eq.Left);
      var r = this.EmitExpr(eq.Right);
      if (eq.Left.Type.IsFloat) {
        this._sourceIncludes.Add("<cmath>");
        var lv = this.Temp("ply_el");
        var rv = this.Temp("ply_er");
        return $"[&]() {{ const auto {lv} = {l}; const auto {rv} = {r}; return ({lv} == {rv}) || (std::isnan({lv}) && std::isnan({rv})); }}()";
      }
      if (eq.Left.Type.IsObject && eq is { Left: not IrNull, Right: not IrNull })
        return $"{this.Helper(CppHelpers.ValueEquals)}({CppText.Alone(l)}, {CppText.Alone(r)})";
      return $"({CppText.Compared(l)} == {CppText.Compared(r)})";
    }

    private string EmitGenericCompare(IrGenericCompare cmp) {
      this.UseHelper(CppHelpers.GenericCompare);
      return $"{CppHelpers.GenericCompare}({this.EmitAlone(cmp.Left)}, {this.EmitAlone(cmp.Right)})";
    }

    private string EmitForeignCall(IrForeignCall call) {
      var fn = this._foreignMap[call.Function];
      var pre = new System.Text.StringBuilder();
      var post = new System.Text.StringBuilder();
      var args = new string[call.Arguments.Count];

      for (var i = 0; i < call.Arguments.Count; ++i) {
        var param = fn.Parameters[i];
        var raw = CppText.Alone(this.EmitHeld(call.Arguments[i]));
        args[i] = this.MarshalForeignArg(param, raw, pre, post);
      }

      var rawCall = $"{this.Reach(fn.Symbol)}({string.Join(", ", args)})";
      var marshalledResult = call.Type.Representation == IrType.Void
        ? rawCall
        : this.MarshalForeignResult(call.Type, fn.Result, rawCall);

      if (pre.Length == 0 && post.Length == 0)
        return marshalledResult;

      if (call.Type.Representation == IrType.Void)
        return $"[&]() {{ {pre}{rawCall}; {post}}}()";

      var retVar = this.Temp("ply_fr");
      return $"[&]() {{ {pre}auto {retVar} = {marshalledResult}; {post}return {retVar}; }}()";
    }

    private string MarshalForeignArg(IrForeignParameter param, string expr, System.Text.StringBuilder pre, System.Text.StringBuilder post) {
      var marshal = param.Marshal;
      switch (marshal.Kind) {
        case IrMarshalKind.Blittable:
          if (marshal.NativeSize) {
            this._sourceIncludes.Add("<cstdint>");
            var native = param.Type.Representation == IrType.I64 ? "std::intptr_t" : "std::uintptr_t";
            return $"static_cast<{native}>({expr})";
          }
          return expr;

        case IrMarshalKind.Bool: {
          var cType = this.ForeignCppType(param.Type, marshal, inHeader: false);
          return $"static_cast<{cType}>({CppText.Operand(expr)} ? 1 : 0)";
        }

        case IrMarshalKind.String:
          if (this._isWide)
            return marshal.Encoding == IrStringEncoding.Unicode ? CppText.Member(expr, "c_str()") : $"{this.Utf8(expr, isExact: false)}.c_str()";
          if (marshal.Encoding == IrStringEncoding.Unicode) {
            this.UseHelper(CppHelpers.ToUtf16);
            return $"{CppHelpers.ToUtf16}({expr}).c_str()";
          }
          return CppText.Member(expr, "c_str()");

        case IrMarshalKind.Array:
          return CppText.Member(expr, "data()");

        case IrMarshalKind.ByRef:
          if (!marshal.NativeSize)
            return CppText.Member(expr, "data()");
          this._sourceIncludes.Add("<cstdint>");
          var elem = param.Type.Element!;
          var nativeElem = elem.Representation == IrType.I64 ? "std::intptr_t" : "std::uintptr_t";
          var arrVar = this.Temp("ply_br");
          var valVar = this.Temp("ply_bv");
          pre.Append("auto& ").Append(arrVar).Append(" = ").Append(expr).Append("; ")
            .Append(nativeElem).Append(' ').Append(valVar).Append(" = static_cast<").Append(nativeElem).Append(">(").Append(arrVar).Append("[0]); ");
          if (marshal.Direction != IrMarshalDirection.In)
            post.Append(arrVar).Append("[0] = static_cast<").Append(this.CppType(elem, inHeader: false)).Append(">(").Append(valVar).Append("); ");
          return $"&{valVar}";

        case IrMarshalKind.Struct:
          return expr;

        default:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::intptr_t>({expr})";
      }
    }

    private string MarshalForeignResult(IrType type, IrMarshal marshal, string callExpr) => marshal.Kind switch {
      IrMarshalKind.Bool => $"({callExpr} != 0)",
      IrMarshalKind.Handle => $"static_cast<std::int64_t>({callExpr})",
      IrMarshalKind.Blittable when marshal.NativeSize => $"static_cast<{this.CppType(type, inHeader: false)}>({callExpr})",
      _ => callExpr
    };

    private string UnwrapEnum(IrType type, string expr)
      => type.IsEnum ? $"static_cast<{this.CppType(type.Integral, inHeader: false)}>({expr})" : expr;

    private string WrapEnum(IrType type, string expr)
      => type.IsEnum ? $"static_cast<{this.CppType(type, inHeader: false)}>({expr})" : expr;

    private string FormatScalarConstant(IrType type, long value) {
      if (type.EnumType is { } enumType) {
        var enumName = this._typeNames[enumType];
        if (enumType.MemberOf(value) is { } member && this._enumMembers.TryGetValue(enumType, out var map) && map.TryGetValue(member, out var mname))
          return $"{enumName}::{mname}";
        return $"static_cast<{enumName}>({FormatNumber(enumType.Underlying, value)})";
      }

      if (type.Representation == IrType.Bool)
        return value != 0 ? "true" : "false";

      if (type.Representation == IrType.F32) {
        var bits = unchecked((uint)value);
        var f = BitConverter.UInt32BitsToSingle(bits);
        if (float.IsNaN(f)) {
          this._sourceIncludes.Add("<limits>");
          return "std::numeric_limits<float>::quiet_NaN()";
        }
        if (float.IsPositiveInfinity(f)) {
          this._sourceIncludes.Add("<limits>");
          return "std::numeric_limits<float>::infinity()";
        }
        if (float.IsNegativeInfinity(f)) {
          this._sourceIncludes.Add("<limits>");
          return "(-std::numeric_limits<float>::infinity())";
        }
        if (f == 0f && (bits & 0x80000000u) != 0)
          return "-0.0f";
        var text = f.ToString("G9", CultureInfo.InvariantCulture);
        if (!text.Contains('.') && !text.Contains('E') && !text.Contains('e'))
          text += ".0";
        return text + "f";
      }

      if (type.Representation == IrType.F64) {
        var bits = unchecked((ulong)value);
        var d = BitConverter.UInt64BitsToDouble(bits);
        if (double.IsNaN(d)) {
          this._sourceIncludes.Add("<limits>");
          return "std::numeric_limits<double>::quiet_NaN()";
        }
        if (double.IsPositiveInfinity(d)) {
          this._sourceIncludes.Add("<limits>");
          return "std::numeric_limits<double>::infinity()";
        }
        if (double.IsNegativeInfinity(d)) {
          this._sourceIncludes.Add("<limits>");
          return "(-std::numeric_limits<double>::infinity())";
        }
        if (d == 0d && (bits & 0x8000000000000000UL) != 0)
          return "-0.0";
        var text = d.ToString("G17", CultureInfo.InvariantCulture);
        if (!text.Contains('.') && !text.Contains('E') && !text.Contains('e'))
          text += ".0";
        return text;
      }

      this._sourceIncludes.Add("<cstdint>");
      return FormatIntLiteral(type, value);
    }

    /// <summary>A constant in a place that names its type, where C++ converts the number itself (#3595); an <c>enum class</c> takes none (#4223).</summary>
    private string FormatGiven(IrType type, long value) => !type.IsEnum && IsNarrow(type) ? FormatNumber(type, value) : this.FormatScalarConstant(type, value);

    private static bool IsNarrow(IrType type) => type.Kind is IrTypeKind.I8 or IrTypeKind.U8 or IrTypeKind.I16 or IrTypeKind.U16;

    /// <summary>The literal of an integer, with a cast where C++ has none of its type.</summary>
    private static string FormatIntLiteral(IrType type, long value) => IsNarrow(type) ? $"static_cast<{NarrowName(type)}>({FormatNumber(type, value)})" : FormatNumber(type, value);

    private static string NarrowName(IrType type) => type.Kind switch {
      IrTypeKind.I8 => "std::int8_t",
      IrTypeKind.U8 => "std::uint8_t",
      IrTypeKind.I16 => "std::int16_t",
      _ => "std::uint16_t"
    };

    private static string FormatNumber(IrType type, long value) => type.Kind switch {
      IrTypeKind.I8 or IrTypeKind.I16 => value.ToString(CultureInfo.InvariantCulture),
      IrTypeKind.U8 => $"{(value & 0xFF).ToString(CultureInfo.InvariantCulture)}u",
      IrTypeKind.U16 => $"{(value & 0xFFFF).ToString(CultureInfo.InvariantCulture)}u",
      IrTypeKind.I32 => value == int.MinValue ? "(-2147483647 - 1)" : value.ToString(CultureInfo.InvariantCulture),
      IrTypeKind.U32 => $"{unchecked((uint)value).ToString(CultureInfo.InvariantCulture)}u",
      IrTypeKind.I64 => value == long.MinValue ? "(-9223372036854775807LL - 1)" : $"{value.ToString(CultureInfo.InvariantCulture)}LL",
      _ => $"{unchecked((ulong)value).ToString(CultureInfo.InvariantCulture)}ULL"
    };

    private static bool TryComparisonOperator(IrBinaryOp op, out string symbol) {
      symbol = op switch {
        IrBinaryOp.Equal => "==",
        IrBinaryOp.NotEqual => "!=",
        IrBinaryOp.Less => "<",
        IrBinaryOp.LessOrEqual => "<=",
        IrBinaryOp.Greater => ">",
        IrBinaryOp.GreaterOrEqual => ">=",
        _ => ""
      };
      return symbol.Length > 0;
    }

  }

}
