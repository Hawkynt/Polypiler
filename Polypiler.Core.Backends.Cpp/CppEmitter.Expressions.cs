using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>The value of an expression in the form of its place (<see cref="CppForm"/>).</summary>
    private string EmitExpr(IrExpr expression) => IsNew(expression) ? this.Shared(expression, this.EmitValue(expression)) : this.EmitValue(expression);

    /// <summary>An expression as C++ gives it: a new container by value.</summary>
    private string EmitValue(IrExpr expression) {
      if (expression.Type.IsBigInt && FoldedBig(expression) is { } folded)
        return this.BigConstant(folded);

      return expression switch {
        IrConst constant => this.FormatScalarConstant(constant.Type, constant.Value),
        IrStrConst str => this.EmitStringLiteral(str.Value),
        IrConstRef constRef => this._constNames[constRef.Constant],
        IrLocalRef localRef => this.EmitLocalRef(localRef),
        IrGlobalRef globalRef => this._globalNames[globalRef.Global],
        IrUnary unary => this.EmitUnary(unary),
        IrBinary binary => this.EmitBinary(binary),
        IrConvert convert => this.EmitConvert(convert),
        IrConditional cond => this.EmitConditional(cond),
        IrCall call => this.EmitCall(call),
        IrStep step => this.EmitStep(step),
        IrBlockValue { Body: var held } block when held.Statements.All(statement => statement is IrDeclare) => this.EmitHeld(block, held),
        IrBind bind => $"[&]() {{ {this.LocalAccess(bind.Local)} = {this.EmitExpr(bind.Value)}; return {this.LocalAccess(bind.Local)}; }}()",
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
        IrReferenceEquals refEq => $"({this.EmitExpr(refEq.Left)} == {this.EmitExpr(refEq.Right)})",
        IrNone none => $"{this.TypeOf(none)}{{}}",
        IrSome some => this.EmitSome(some),
        IrIsNone isNone => this.EmitIsNone(isNone),
        IrUnwrap unwrap => this.EmitUnwrap(unwrap),
        IrCoalesce coalesce => this.EmitCoalesce(coalesce),
        IrIsNull isNull => this.EmitIsNull(isNull.Value),
        IrCollection collection => this.EmitCollection(collection),
        IrThrowExpression throwExpr => $"[&]() -> {this.TypeOf(throwExpr)} {{ throw {this.EmitExceptionValue(throwExpr.Exception)}; }}()",
        IrTypeTest typeTest => this.EmitTypeTest(typeTest),
        IrCast cast => this.EmitCast(cast),
        IrAsCast asCast => this.EmitAsCast(asCast),
        IrGenericCompare genericCompare => this.EmitGenericCompare(genericCompare),
        IrGenericEquals genericEquals => this.EmitGenericEquals(genericEquals),
        IrLambda lambda => this.EmitLambda(lambda),
        IrInvoke invoke => this.EmitInvoke(invoke),
        IrFunctionRef funcRef => this.EmitFunctionRef(funcRef),
        IrBoundMethod bound => this.EmitBoundMethod(bound),
        IrAwait awaited => $"({this.EmitExpr(awaited.Operand)}).await()",
        IrAsync asyncExpr => this.EmitAsync(asyncExpr),
        IrArraySequence arraySeq => this.EmitArraySequence(arraySeq),
        IrForeignCall foreignCall => this.EmitForeignCall(foreignCall),
        IrUnionOf made => $"{this.TypeOf(made)}(std::in_place_index<{made.Member}>, {this.EmitExpr(made.Value)})",
        IrUnionTagOf tag => this.EmitUnionTag(tag),
        IrUnionValue value => this.EmitUnionValue(value),
        IrHost operation => this.EmitHost(operation),
        _ => this.ReportUnsupportedConstruct(expression.GetType().Name)
      };
    }

    /// <summary>Whether a type is a container or a string, whose <c>null</c> its form decides.</summary>
    private static bool IsHeldApart(IrType type) => CppForm.IsContainer(type) || CppForm.IsText(type);

    private string EmitStringLiteral(string value) {
      this._sourceIncludes.Add("<string>");
      return CppNaming.StringLiteral(value);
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
      // A constructor of a class made in two steps calls the one of its base class or another one of its own.
      if (this._steps.Contains(call.Function)) {
        var owner = this._classFunctionOwners[call.Function];
        return this.EmitWithArguments(call.Function, 1, [.. call.Arguments.Skip(1)], call.Type, arguments => $"this->{this._typeNames[owner]}::{this._twoSteps[owner].Construct}({arguments})");
      }

      return this.EmitWithArguments(call.Function, 0, call.Arguments, call.Type, arguments => $"{this.Reach(this._functionNames[call.Function])}({arguments})");
    }

    private string EmitUnary(IrUnary unary) {
      var operand = this.EmitExpr(unary.Operand);
      var rawType = unary.Type;
      var type = rawType.Integral;
      var cppType = this.CppType(type, inHeader: false);

      string result;
      switch (unary.Op) {
        case IrUnaryOp.LogicalNot:
          return $"(!({operand}))";
        case var op when type.IsBigInt:
          return op == IrUnaryOp.BitNot ? $"(~{operand})" : $"(-{operand})";
        case IrUnaryOp.BitNot:
          result = $"static_cast<{cppType}>(~static_cast<{this.UnsignedCppType(type)}>({this.UnwrapEnum(rawType, operand)}))";
          break;
        case IrUnaryOp.Negate when type.IsFloat:
          return $"(-({operand}))";
        case IrUnaryOp.Negate: {
          var utype = this.UnsignedCppType(type);
          result = $"static_cast<{cppType}>(static_cast<{utype}>(0) - static_cast<{utype}>({this.UnwrapEnum(rawType, operand)}))";
          break;
        }
        default: {
          this.UseHelper(CppHelpers.CheckedNeg);
          result = $"{CppHelpers.CheckedNeg}<{cppType}>({this.UnwrapEnum(rawType, operand)})";
          break;
        }
      }

      return this.WrapEnum(rawType, result);
    }

    private string EmitBinary(IrBinary binary) {
      var left = this.EmitExpr(binary.Left);
      var right = this.EmitExpr(binary.Right);

      if (binary.Op is IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr) {
        var tok = binary.Op == IrBinaryOp.LogicalAnd ? "&&" : "||";
        return $"({left} {tok} {right})";
      }

      return this.EmitBinaryOp(binary, left, right);
    }

    /// <summary>
    /// An expression whose operands are held where it stands (<see cref="CppOperandOrder"/>): a lambda called
    /// in place, whose variables hold them.
    /// </summary>
    private string EmitHeld(IrBlockValue block, IrBlock held) {
      var text = new System.Text.StringBuilder();
      text.Append("[&]() -> ").Append(this.TypeOf(block)).Append(" { ");
      foreach (var declare in held.Statements.Cast<IrDeclare>()) {
        var value = this.HeldValue(declare.Local, declare.Initializer!);
        this._locals[declare.Local] = this.Temp("ply_held");
        text.Append(this.TypeOf(declare.Local)).Append(' ').Append(this._locals[declare.Local]).Append(" = ").Append(value).Append("; ");
      }

      return text.Append("return ").Append(this.EmitExpr(block.Value)).Append("; }()").ToString();
    }

    /// <summary>The first value of a variable; that of the receiver of a call is tested for <c>null</c>.</summary>
    private string HeldValue(IrLocal local, IrExpr value) {
      if (!this._order.Receivers.Contains(local))
        return this.EmitExpr(value);

      this.UseHelper(CppHelpers.NonNull);
      return $"{CppHelpers.NonNull}({this.EmitExpr(value)})";
    }

    /// <summary>The tag of a union: the index of the variant's alternative, as the IR's <c>i32</c>.</summary>
    private string EmitUnionTag(IrUnionTagOf tag) {
      this._sourceIncludes.Add("<cstdint>");
      return $"static_cast<std::int32_t>(({this.EmitExpr(tag.Value)}).index())";
    }

    /// <summary>
    /// The payload of a union: <c>std::get</c> of the member's index where the IR tested the tag, else
    /// <c>ply_union_as</c>, which throws <c>std::bad_cast</c> - the IR's invalid cast in this backend -
    /// for another member where <c>std::get</c> would throw <c>std::bad_variant_access</c>.
    /// </summary>
    private string EmitUnionValue(IrUnionValue value) {
      var variant = this.EmitExpr(value.Value);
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
        return binary.Op == IrBinaryOp.Equal ? this.EmitSame(binary.Left, binary.Right) : $"(!{this.EmitSame(binary.Left, binary.Right)})";
      if (TryComparisonOperator(binary.Op, out var cmp))
        return $"({left} {cmp} {right})";

      var rawType = binary.Type;
      var type = rawType.Integral;
      if (type.IsFloat)
        return this.EmitFloatBinary(binary.Op, left, right);
      if (type.IsBigInt)
        return EmitBigBinary(binary.Op, left, right);

      var cppType = this.CppType(type, inHeader: false);
      var utype = this.UnsignedCppType(type);
      var l = this.UnwrapEnum(rawType, left);
      var r = this.UnwrapEnum(binary.Right.Type, right);

      string result;
      switch (binary.Op) {
        case IrBinaryOp.Add:
          result = $"static_cast<{cppType}>(static_cast<{utype}>({l}) + static_cast<{utype}>({r}))";
          break;
        case IrBinaryOp.Subtract:
          result = $"static_cast<{cppType}>(static_cast<{utype}>({l}) - static_cast<{utype}>({r}))";
          break;
        case IrBinaryOp.Multiply:
          result = $"static_cast<{cppType}>(static_cast<{utype}>({l}) * static_cast<{utype}>({r}))";
          break;
        case IrBinaryOp.AddChecked:
          this.UseHelper(CppHelpers.CheckedAdd);
          result = $"{CppHelpers.CheckedAdd}<{cppType}>({l}, {r})";
          break;
        case IrBinaryOp.SubtractChecked:
          this.UseHelper(CppHelpers.CheckedSub);
          result = $"{CppHelpers.CheckedSub}<{cppType}>({l}, {r})";
          break;
        case IrBinaryOp.MultiplyChecked:
          this.UseHelper(CppHelpers.CheckedMul);
          result = $"{CppHelpers.CheckedMul}<{cppType}>({l}, {r})";
          break;
        case IrBinaryOp.Divide:
          this.UseHelper(CppHelpers.IntDiv);
          result = $"{CppHelpers.IntDiv}<{cppType}>({l}, {r})";
          break;
        case IrBinaryOp.Remainder:
          this.UseHelper(CppHelpers.IntRem);
          result = $"{CppHelpers.IntRem}<{cppType}>({l}, {r})";
          break;
        case IrBinaryOp.And:
          result = $"static_cast<{cppType}>(static_cast<{utype}>({l}) & static_cast<{utype}>({r}))";
          break;
        case IrBinaryOp.Or:
          result = $"static_cast<{cppType}>(static_cast<{utype}>({l}) | static_cast<{utype}>({r}))";
          break;
        case IrBinaryOp.Xor:
          result = $"static_cast<{cppType}>(static_cast<{utype}>({l}) ^ static_cast<{utype}>({r}))";
          break;
        case IrBinaryOp.ShiftLeft: {
          var mask = (type.Bits - 1).ToString(CultureInfo.InvariantCulture);
          result = $"static_cast<{cppType}>(static_cast<{utype}>({l}) << (static_cast<unsigned>({r}) & {mask}u))";
          break;
        }
        case IrBinaryOp.ShiftRight when type.IsSigned: {
          if (this._profile.Standard >= CppStandard.Cpp20) {
            var mask = (type.Bits - 1).ToString(CultureInfo.InvariantCulture);
            result = $"static_cast<{cppType}>(({l}) >> (static_cast<unsigned>({r}) & {mask}u))";
          } else {
            this.UseHelper(CppHelpers.ArithShiftRight);
            result = $"{CppHelpers.ArithShiftRight}<{cppType}>({l}, {r})";
          }
          break;
        }
        default: {
          var mask = (type.Bits - 1).ToString(CultureInfo.InvariantCulture);
          result = $"static_cast<{cppType}>(static_cast<{utype}>({l}) >> (static_cast<unsigned>({r}) & {mask}u))";
          break;
        }
      }

      return this.WrapEnum(rawType, result);
    }

    private string EmitFloatBinary(IrBinaryOp op, string left, string right) {
      if (op == IrBinaryOp.Remainder) {
        this._sourceIncludes.Add("<cmath>");
        return $"std::fmod({left}, {right})";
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

      var operand = this.EmitExpr(convert.Operand);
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
        converted = dst.IsSigned
          ? $"static_cast<{dstCpp}>(static_cast<{this.UnsignedCppType(dst)}>({unwrapped}))"
          : $"static_cast<{dstCpp}>({unwrapped})";
      }

      return this.WrapEnum(dstRaw, converted);
    }

    private string EmitStep(IrStep step) {
      var rawType = step.Type;
      var type = rawType.Integral;
      var cppType = this.CppType(type, inHeader: false);
      var utype = type.IsFloat ? "" : this.UnsignedCppType(type);

      string NextExpr(string cur) {
        if (type.IsFloat)
          return step.Increment ? $"({cur} + {(type.Representation == IrType.F32 ? "1.0f" : "1.0")})" : $"({cur} - {(type.Representation == IrType.F32 ? "1.0f" : "1.0")})";
        var unwrapped = this.UnwrapEnum(rawType, cur);
        string computed;
        if (step.Trap) {
          var helper = step.Increment ? CppHelpers.CheckedAdd : CppHelpers.CheckedSub;
          this.UseHelper(helper);
          computed = $"{helper}<{cppType}>({unwrapped}, static_cast<{cppType}>(1))";
        } else {
          var op = step.Increment ? "+" : "-";
          computed = $"static_cast<{cppType}>(static_cast<{utype}>({unwrapped}) {op} static_cast<{utype}>(1))";
        }
        return this.WrapEnum(rawType, computed);
      }

      if (step.Target is IrLocalRef localRef) {
        var name = this.LocalAccess(localRef.Local);
        return step.Postfix
          ? $"[&]() {{ auto ply_old = {name}; {name} = {NextExpr("ply_old")}; return ply_old; }}()"
          : $"({name} = {NextExpr(name)})";
      }

      var load = (IrArrayLoad)step.Target;
      this.UseHelper(CppHelpers.ArrayAt);
      // The element of an array nothing else holds is stepped before the array ends with the expression.
      var (keep, arr) = this.Kept(load.Array);
      var idx = this.EmitExpr(load.Index);
      return step.Postfix
        ? $"[&]() {{ {keep}auto& ply_el = {CppHelpers.ArrayAt}({arr}, {idx}); auto ply_old = ply_el; ply_el = {NextExpr("ply_old")}; return ply_old; }}()"
        : $"[&]() {{ {keep}auto& ply_el = {CppHelpers.ArrayAt}({arr}, {idx}); ply_el = {NextExpr("ply_el")}; return ply_el; }}()";
    }

    /// <summary>A container kept in a variable where it would end with the expression that makes it, and the container itself.</summary>
    private (string Declaration, string Held) Kept(IrExpr container) {
      if (this.IsPlace(container))
        return ("", this.EmitHeld(container));

      var variable = this.Temp("ply_held");
      return ($"auto {variable} = {this.EmitExpr(container)}; ", this.FormOf(container) is { IsShared: true } ? $"(*{variable})" : variable);
    }

    private string EmitNewArray(IrNewArray array) {
      this.UseHelper(CppHelpers.NewArray);
      var elemCpp = this.ElementTypeOf(array);
      return $"{CppHelpers.NewArray}<{elemCpp}>({this.EmitExpr(array.Length)})";
    }

    private string EmitArrayLength(IrArrayLength length) {
      this._sourceIncludes.Add("<cstdint>");
      return $"static_cast<std::int32_t>(({this.EmitHeld(length.Array)}).size())";
    }

    private string EmitArrayLoad(IrArrayLoad load) {
      this.UseHelper(CppHelpers.ArrayAt);
      return $"{CppHelpers.ArrayAt}({this.EmitHeld(load.Array)}, {this.EmitExpr(load.Index)})";
    }

    private string EmitStructNew(IrStructNew structNew) {
      var st = structNew.Type.StructType!;
      var args = string.Join(", ", structNew.Arguments.Select(this.EmitExpr));
      return $"{this._typeNames[st]}{{{args}}}";
    }

    private string EmitFieldLoad(IrFieldLoad load) {
      if (load.Target.Type.IsObject)
        return this.EmitClassFieldLoad(load);
      return $"({this.EmitExpr(load.Target)}).{this._fieldNames[load.Field]}";
    }

    private string EmitStructEquals(IrStructEquals equals) {
      if (equals.Left.Type.IsObject)
        return this.EmitClassRecordEquals(equals);
      return $"({this.EmitExpr(equals.Left)} == {this.EmitExpr(equals.Right)})";
    }

    private string EmitIntrinsic(IrIntrinsic intrinsic) {
      if (intrinsic.Op == IrIntrinsicOp.StrEquals)
        return this.EmitSame(intrinsic.Arguments[0], intrinsic.Arguments[1]);
      if (intrinsic.Op == IrIntrinsicOp.ArrayOf) {
        this._sourceIncludes.Add("<vector>");
        return $"std::vector<{this.ElementTypeOf(intrinsic)}>{{{string.Join(", ", intrinsic.Arguments.Select(value => this.EmitElement(value, intrinsic)))}}}";
      }

      if (intrinsic.Op == IrIntrinsicOp.StrConcat)
        return "(" + string.Join(" + ", intrinsic.Arguments.Select(this.EmitText)) + ")";

      var args = intrinsic.Arguments.Select(this.EmitHeld).ToArray();
      switch (intrinsic.Op) {
        case IrIntrinsicOp.ArrayCopy:
          this.UseHelper(CppHelpers.ArrayCopy);
          return $"{CppHelpers.ArrayCopy}({args[0]}, {args[1]}, {args[2]}, {args[3]}, {args[4]})";
        case IrIntrinsicOp.ArrayFill:
          this._sourceIncludes.Add("<algorithm>");
          return $"std::fill(({args[0]}).begin(), ({args[0]}).end(), {args[1]})";
        case IrIntrinsicOp.ArrayClear: {
          this._sourceIncludes.Add("<algorithm>");
          var def = this.DefaultValue(intrinsic.Arguments[0].Type.Element!, null);
          return $"std::fill(({args[0]}).begin(), ({args[0]}).end(), {def})";
        }
        case IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig: {
          this.UseHelper(CppHelpers.LoadEndian);
          var little = intrinsic.Op == IrIntrinsicOp.LoadLittle ? "true" : "false";
          var valCpp = this.CppType(intrinsic.Type, inHeader: false);
          return $"{CppHelpers.LoadEndian}<{valCpp}, {little}>({args[0]}, {args[1]})";
        }
        case IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig: {
          this.UseHelper(CppHelpers.StoreEndian);
          var little = intrinsic.Op == IrIntrinsicOp.StoreLittle ? "true" : "false";
          var valCpp = this.CppType(intrinsic.Arguments[2].Type, inHeader: false);
          return $"{CppHelpers.StoreEndian}<{valCpp}, {little}>({args[0]}, {args[1]}, {args[2]})";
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
          return $"{CppHelpers.ParseIntEcma}({args[0]}, {(args.Length > 1 ? args[1] : "0")})";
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
          var cppType = this.CppType(type, inHeader: false);
          var utype = this.UnsignedCppType(type);
          if (this._profile.HasBitHeader) {
            this._sourceIncludes.Add("<bit>");
            var fn = intrinsic.Op == IrIntrinsicOp.RotateLeft ? "std::rotl" : "std::rotr";
            return $"static_cast<{cppType}>({fn}(static_cast<{utype}>({args[0]}), static_cast<int>({args[1]})))";
          }
          var helper = intrinsic.Op == IrIntrinsicOp.RotateLeft ? CppHelpers.Rotl17 : CppHelpers.Rotr17;
          this.UseHelper(helper);
          return $"{helper}<{cppType}>({args[0]}, {args[1]})";
        }

        case IrIntrinsicOp.LeadingZeroCount or IrIntrinsicOp.TrailingZeroCount or IrIntrinsicOp.PopCount: {
          var opType = intrinsic.Arguments[0].Type.Integral;
          var utype = this.UnsignedCppType(opType);
          if (this._profile.HasBitHeader) {
            this._sourceIncludes.Add("<bit>");
            var fn = intrinsic.Op switch {
              IrIntrinsicOp.LeadingZeroCount => "std::countl_zero",
              IrIntrinsicOp.TrailingZeroCount => "std::countr_zero",
              _ => "std::popcount"
            };
            return $"static_cast<std::int32_t>({fn}(static_cast<{utype}>({args[0]})))";
          }
          var helper = intrinsic.Op switch {
            IrIntrinsicOp.LeadingZeroCount => CppHelpers.Clz17,
            IrIntrinsicOp.TrailingZeroCount => CppHelpers.Ctz17,
            _ => CppHelpers.PopCount17
          };
          this.UseHelper(helper);
          return $"{helper}<{utype}>(static_cast<{utype}>({args[0]}))";
        }

        case IrIntrinsicOp.ByteSwap: {
          if (type.Bits == 8)
            return args[0];
          var cppType = this.CppType(type, inHeader: false);
          var utype = this.UnsignedCppType(type);
          if (this._profile.HasByteSwap) {
            this._sourceIncludes.Add("<bit>");
            return $"static_cast<{cppType}>(std::byteswap(static_cast<{utype}>({args[0]})))";
          }
          this.UseHelper(CppHelpers.ByteSwap);
          return $"{CppHelpers.ByteSwap}<{cppType}>({args[0]})";
        }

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
            return $"{CppHelpers.FormatFloat}<{this.CppType(argType, inHeader: false)}, {dotnet}>({args[0]})";
          }
          this._sourceIncludes.Add("<string>");
          return $"std::to_string({args[0]})";
        }

        case IrIntrinsicOp.FixedEcma:
          this.UseHelper(CppHelpers.FormatFloat);
          this.UseHelper(CppHelpers.ToFixed);
          return $"{CppHelpers.ToFixed}({args[0]}, {args[1]})";

        case IrIntrinsicOp.FormatRadix: {
          var (radix, digits, upper, mode) = NumberTextOperations.RadixOf(intrinsic)!.Value;
          var integer = intrinsic.Arguments[0].Type.Integral;
          this.UseHelper(CppHelpers.ToRadix);
          var parameters = radix.ToString(CultureInfo.InvariantCulture);
          if (digits > 1 || upper)
            parameters += ", " + Math.Max(digits, 1).ToString(CultureInfo.InvariantCulture) + (upper ? ", true" : "");
          // Two's complement writes the bits of the type, which are the digits of the unsigned one.
          var value = mode == RadixMode.TwoComplement && integer.IsSigned ? $"static_cast<{this.UnsignedCppType(integer)}>({args[0]})" : args[0];
          return $"{CppHelpers.ToRadix}<{parameters}>({value})";
        }

        case IrIntrinsicOp.FormatBoolDotNet:
          this._sourceIncludes.Add("<string>");
          return $"({args[0]} ? std::string(\"True\") : std::string(\"False\"))";

        case IrIntrinsicOp.FormatBoolEcma:
          this._sourceIncludes.Add("<string>");
          return $"({args[0]} ? std::string(\"true\") : std::string(\"false\"))";

        default:
          return this.ReportUnsupportedIntrinsic(intrinsic.Op);
      }
    }

    private string EmitStringIntrinsic(IrIntrinsic intrinsic, string[] args) {
      string AsString(int index) {
        if (intrinsic.Arguments[index].Type.Representation == IrType.String)
          return args[index];
        this._sourceIncludes.Add("<string>");
        return $"std::string(1, static_cast<char>({args[index]}))";
      }

      switch (intrinsic.Op) {
        case IrIntrinsicOp.StrLength:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::int32_t>(({args[0]}).size())";
        case IrIntrinsicOp.StrCodeUnitAt:
          this.UseHelper(CppHelpers.StrCodeUnitAt);
          return $"{CppHelpers.StrCodeUnitAt}({args[0]}, {args[1]})";
        case IrIntrinsicOp.StrFromCodeUnit:
          this._sourceIncludes.Add("<string>");
          return $"std::string(1, static_cast<char>({args[0]}))";
        case IrIntrinsicOp.StrFromCodeUnits:
          this.UseHelper(CppHelpers.StrFromCodeUnits);
          return args.Length == 1
            ? $"{CppHelpers.StrFromCodeUnits}({args[0]}, 0, static_cast<std::int32_t>(({args[0]}).size()))"
            : $"{CppHelpers.StrFromCodeUnits}({args[0]}, {args[1]}, {args[2]})";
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
          return $"(({args[0]}).find({AsString(1)}) != std::string::npos)";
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
          return $"{CppHelpers.StrTrim}({args[0]}, true, true)";
        case IrIntrinsicOp.StrTrimStart:
          this.UseHelper(CppHelpers.StrTrim);
          return $"{CppHelpers.StrTrim}({args[0]}, true, false)";
        case IrIntrinsicOp.StrTrimEnd:
          this.UseHelper(CppHelpers.StrTrim);
          return $"{CppHelpers.StrTrim}({args[0]}, false, true)";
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
        case IrIntrinsicOp.EnumHasFlag:
          return $"((static_cast<{underlyingCpp}>({args[0]}) & static_cast<{underlyingCpp}>({args[1]})) == static_cast<{underlyingCpp}>({args[1]}))";
        case IrIntrinsicOp.EnumIsDefined: {
          var checks = enumType.Members.Select(m => $"ply_e == {enumName}::{memberNames[m]}");
          return $"[&]() {{ auto ply_e = {args[0]}; return {string.Join(" || ", checks)}; }}()";
        }
        case IrIntrinsicOp.EnumNames:
          this._sourceIncludes.Add("<string>");
          this._sourceIncludes.Add("<vector>");
          return $"std::vector<{this.ElementTypeOf(intrinsic)}>{{{string.Join(", ", enumType.Ordered.Select(m => CppNaming.StringLiteral(m.Name)))}}}";
        case IrIntrinsicOp.EnumValues:
          this._sourceIncludes.Add("<vector>");
          return $"std::vector<{enumName}>{{{string.Join(", ", enumType.Ordered.Select(m => $"{enumName}::{memberNames[m]}"))}}}";
        case IrIntrinsicOp.EnumToString: {
          this._sourceIncludes.Add("<string>");
          var cases = string.Join(" ", enumType.Members.Select(m => $"case {enumName}::{memberNames[m]}: return {CppNaming.StringLiteral(m.Name)};"));
          return $"[&]() -> std::string {{ auto ply_e = {args[0]}; switch (ply_e) {{ {cases} default: return std::to_string(static_cast<{underlyingCpp}>(ply_e)); }} }}()";
        }
        default: {
          this._sourceIncludes.Add("<stdexcept>");
          this._sourceIncludes.Add("<string>");
          var checks = string.Join(" ", enumType.Members.Select(m => $"if (ply_s == {CppNaming.StringLiteral(m.Name)}) return {enumName}::{memberNames[m]};"));
          return $"[&]() -> {enumName} {{ const auto& ply_s = {args[0]}; {checks} throw std::invalid_argument(\"unknown enum member\"); }}()";
        }
      }
    }

    /// <summary>The collection itself, then its indices, keys and elements with exactly the types it has them in.</summary>
    private string[] EmitCollectionArguments(IrCollection collection) {
      var arguments = collection.Arguments;
      if (arguments.Count == 0)
        return [];

      var form = this.FormOf(arguments[0]);
      var isMap = arguments[0].Type.Kind == IrTypeKind.Map;
      return [this.EmitHeld(arguments[0]), .. arguments.Skip(1).Select((value, index)
        => this.EmitTyped(value, value.Type, isMap && index == 0 ? form?.Key : form?.Element))];
    }

    private string EmitCollection(IrCollection collection) {
      if (collection.Op == IrCollectionOp.ListOf) {
        this._sourceIncludes.Add("<vector>");
        return $"std::vector<{this.ElementTypeOf(collection)}>{{{string.Join(", ", collection.Arguments.Select(value => this.EmitElement(value, collection)))}}}";
      }

      var args = this.EmitCollectionArguments(collection);
      switch (collection.Op) {
        case IrCollectionOp.ListNew:
          return $"{this.HeldTypeOf(collection)}{{}}";
        case IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray:
          return $"{this.HeldTypeOf(collection)}({args[0]})";
        case IrCollectionOp.ListCount:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::int32_t>(({args[0]}).size())";
        case IrCollectionOp.ListGet:
          this.UseHelper(CppHelpers.ArrayAt);
          return $"{CppHelpers.ArrayAt}({args[0]}, {args[1]})";
        case IrCollectionOp.ListSet:
          this.UseHelper(CppHelpers.ArrayAt);
          return $"({CppHelpers.ArrayAt}({args[0]}, {args[1]}) = {args[2]})";
        case IrCollectionOp.ListAdd:
          return $"({args[0]}).push_back({args[1]})";
        case IrCollectionOp.ListInsert:
          this.UseHelper(CppHelpers.ListInsert);
          return $"{CppHelpers.ListInsert}({args[0]}, {args[1]}, {args[2]})";
        case IrCollectionOp.ListRemoveAt:
          this.UseHelper(CppHelpers.ListRemoveAt);
          return $"{CppHelpers.ListRemoveAt}({args[0]}, {args[1]})";
        case IrCollectionOp.ListRemoveLast:
          if (collection.Type.IsObject) {
            this.UseHelper(CppHelpers.ListRemoveLastRef);
            return $"{CppHelpers.ListRemoveLastRef}({args[0]})";
          }
          this.UseHelper(CppHelpers.ListRemoveLast);
          return $"{CppHelpers.ListRemoveLast}({args[0]})";
        case IrCollectionOp.ListClear:
          return $"({args[0]}).clear()";
        case IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero:
          this.UseHelper(CppHelpers.ListIndexOf);
          return $"({CppHelpers.ListIndexOf}({args[0]}, {args[1]}) >= 0)";
        case IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict:
          this.UseHelper(CppHelpers.ListIndexOf);
          return $"{CppHelpers.ListIndexOf}({args[0]}, {args[1]})";
        case IrCollectionOp.MapNew or IrCollectionOp.SetNew:
          return $"{this.HeldTypeOf(collection)}{{}}";
        case IrCollectionOp.MapCount or IrCollectionOp.SetCount:
          return $"({args[0]}).count()";
        case IrCollectionOp.MapGet:
          return $"({args[0]}).get({args[1]})";
        case IrCollectionOp.MapTryGet:
          return collection.Type.IsObject
            ? $"({args[0]}).try_get_ref({args[1]})"
            : $"({args[0]}).try_get_opt({args[1]})";
        case IrCollectionOp.MapContainsKey:
          return $"({args[0]}).contains_key({args[1]})";
        case IrCollectionOp.MapPut:
          return $"({args[0]}).put({args[1]}, {args[2]})";
        case IrCollectionOp.MapAdd:
          return $"({args[0]}).add({args[1]}, {args[2]})";
        case IrCollectionOp.MapTryAdd:
          return $"({args[0]}).try_add({args[1]}, {args[2]})";
        case IrCollectionOp.MapRemove or IrCollectionOp.SetRemove:
          return $"({args[0]}).remove({args[1]})";
        case IrCollectionOp.MapClear or IrCollectionOp.SetClear:
          return $"({args[0]}).clear()";
        case IrCollectionOp.SetAdd:
          return $"({args[0]}).add({args[1]})";
        default:
          // SetContains
          return $"({args[0]}).contains({args[1]})";
      }
    }

    private string EmitViewIntrinsic(IrIntrinsic intrinsic, string[] args) {
      switch (intrinsic.Op) {
        case IrIntrinsicOp.ViewOf: {
          this.UseHelper(CppHelpers.ViewOf);
          var dstSpan = this.CppType(intrinsic.Type, inHeader: false);
          return $"{CppHelpers.ViewOf}<{dstSpan}>({string.Join(", ", args)})";
        }
        case IrIntrinsicOp.Slice:
          this.UseHelper(CppHelpers.ViewSlice);
          return $"{CppHelpers.ViewSlice}({string.Join(", ", args)})";
        case IrIntrinsicOp.ViewLength:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::int32_t>(({args[0]}).size())";
        case IrIntrinsicOp.ViewCopy:
          this.UseHelper(CppHelpers.ViewCopy);
          return $"{CppHelpers.ViewCopy}({args[0]}, {args[1]})";
        case IrIntrinsicOp.ViewTryCopy:
          this.UseHelper(CppHelpers.ViewTryCopy);
          return $"{CppHelpers.ViewTryCopy}({args[0]}, {args[1]})";
        case IrIntrinsicOp.ViewFill:
          this._sourceIncludes.Add("<algorithm>");
          return $"std::fill(({args[0]}).begin(), ({args[0]}).end(), {args[1]})";
        case IrIntrinsicOp.ViewEqual:
          this.UseHelper(CppHelpers.ViewEqual);
          return $"{CppHelpers.ViewEqual}({args[0]}, {args[1]})";
        case IrIntrinsicOp.ViewToArray: {
          var elemCpp = this.ElementTypeOf(intrinsic);
          this._sourceIncludes.Add("<vector>");
          return $"std::vector<{elemCpp}>(({args[0]}).begin(), ({args[0]}).end())";
        }
        default: {
          // Reinterpret
          this.UseHelper(CppHelpers.ViewReinterpret);
          var dstSpan = this.CppType(intrinsic.Type, inHeader: false);
          return $"{CppHelpers.ViewReinterpret}<{dstSpan}>({args[0]})";
        }
      }
    }

    private string EmitPointerIntrinsic(IrIntrinsic intrinsic, string[] args) {
      switch (intrinsic.Op) {
        case IrIntrinsicOp.Pin: {
          this.UseHelper(CppHelpers.Pin);
          var elemCpp = this.CppType(intrinsic.Type.Element!, inHeader: false);
          return $"{CppHelpers.Pin}<{elemCpp}>({string.Join(", ", args)})";
        }
        case IrIntrinsicOp.AddressOf:
          return $"(&({args[0]}))";
        case IrIntrinsicOp.PointerAdd:
          this.UseHelper(CppHelpers.PtrAdd);
          return $"{CppHelpers.PtrAdd}({args[0]}, {args[1]})";
        case IrIntrinsicOp.PointerDifference:
          this._sourceIncludes.Add("<cstdint>");
          return $"static_cast<std::int64_t>(({args[0]}) - ({args[1]}))";
        case IrIntrinsicOp.PointerEqual:
          return $"(({args[0]}) == ({args[1]}))";
        case IrIntrinsicOp.PointerNotEqual:
          return $"(({args[0]}) != ({args[1]}))";
        case IrIntrinsicOp.PointerLess:
          return $"(({args[0]}) < ({args[1]}))";
        case IrIntrinsicOp.PointerLessOrEqual:
          return $"(({args[0]}) <= ({args[1]}))";
        case IrIntrinsicOp.PointerGreater:
          return $"(({args[0]}) > ({args[1]}))";
        case IrIntrinsicOp.PointerGreaterOrEqual:
          return $"(({args[0]}) >= ({args[1]}))";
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

    private string EmitInvoke(IrInvoke invoke) {
      if (CppInPlace.Of(invoke) is { } inPlace)
        return $"{this.EmitLambda(inPlace, true)}()";

      this.UseHelper(CppHelpers.NonNullFn);
      if (invoke.Arguments.Count == 0)
        return $"{CppHelpers.NonNullFn}({this.EmitCallee(invoke.Callee, null)})()";

      var callee = this.EmitExpr(invoke.Callee);
      var fnVar = this.Temp("ply_fn");
      var binds = new System.Text.StringBuilder();
      binds.Append("auto ").Append(fnVar).Append(" = ").Append(callee).Append("; ");
      var argVars = new string[invoke.Arguments.Count];
      for (var i = 0; i < invoke.Arguments.Count; ++i) {
        var aVar = this.Temp("ply_a");
        binds.Append("auto ").Append(aVar).Append(" = ").Append(this.EmitExpr(invoke.Arguments[i])).Append("; ");
        argVars[i] = aVar;
      }
      var retPrefix = invoke.Type.Representation == IrType.Void ? "" : "return ";
      return $"[&]() {{ {binds}{retPrefix}{CppHelpers.NonNullFn}({fnVar})({string.Join(", ", argVars)}); }}()";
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
          return $"PlyTask<{this.CppType(arg.Type, inHeader: false, this.FormOf(asyncExpr)?.Element)}>::from_result({this.EmitExpr(arg)})";
        }
        default: {
          this.UseHelper(CppHelpers.WhenAll);
          var args = string.Join(", ", asyncExpr.Arguments.Select(this.EmitExpr));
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
      return $"[{arrVar} = {this.EmitExpr(arraySeq.Array)}]() -> std::vector<{elemCpp}> {{ return {held}; }}";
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
      return $"({l} == {r})";
    }

    private string EmitGenericCompare(IrGenericCompare cmp) {
      this.UseHelper(CppHelpers.GenericCompare);
      return $"{CppHelpers.GenericCompare}({this.EmitExpr(cmp.Left)}, {this.EmitExpr(cmp.Right)})";
    }

    private string EmitForeignCall(IrForeignCall call) {
      var fn = this._foreignMap[call.Function];
      var pre = new System.Text.StringBuilder();
      var post = new System.Text.StringBuilder();
      var args = new string[call.Arguments.Count];

      for (var i = 0; i < call.Arguments.Count; ++i) {
        var param = fn.Parameters[i];
        var raw = this.EmitHeld(call.Arguments[i]);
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
          return $"static_cast<{cType}>(({expr}) ? 1 : 0)";
        }

        case IrMarshalKind.String:
          if (marshal.Encoding == IrStringEncoding.Unicode) {
            this.UseHelper(CppHelpers.ToUtf16);
            return $"{CppHelpers.ToUtf16}({expr}).c_str()";
          }
          return $"({expr}).c_str()";

        case IrMarshalKind.Array:
          return $"({expr}).data()";

        case IrMarshalKind.ByRef:
          if (!marshal.NativeSize)
            return $"({expr}).data()";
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
        return $"static_cast<{enumName}>({FormatIntLiteral(enumType.Underlying, value)})";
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

    private static string FormatIntLiteral(IrType type, long value) => type.Kind switch {
      IrTypeKind.I8 => $"static_cast<std::int8_t>({value.ToString(CultureInfo.InvariantCulture)})",
      IrTypeKind.U8 => $"static_cast<std::uint8_t>({(value & 0xFF).ToString(CultureInfo.InvariantCulture)}u)",
      IrTypeKind.I16 => $"static_cast<std::int16_t>({value.ToString(CultureInfo.InvariantCulture)})",
      IrTypeKind.U16 => $"static_cast<std::uint16_t>({(value & 0xFFFF).ToString(CultureInfo.InvariantCulture)}u)",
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
