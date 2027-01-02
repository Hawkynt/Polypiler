using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The static functions of <c>java.lang.Integer</c>, <c>java.lang.Long</c> and <c>System.arraycopy</c>
/// that Kotlin code on the JVM calls directly (#2589), as the Java SE API specification defines them:
/// the counts and the order of the bits, the sign, the comparison, and the copy between arrays.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>Whether <c>java</c> at the start of a qualified name is the package: a variable, a property, an object or a class of that name the body sees hides it (#3829).</summary>
  private bool JavaIsThePackage => this.Scope.Find("java") is null && !this.IsValueName("java") && this.TypeNamed("java") is null;

  /// <summary>A call of <c>Integer.f(…)</c>, <c>Long.f(…)</c> or <c>System.arraycopy(…)</c>; <see langword="null"/> where the receiver names no such class.</summary>
  private IrExpr? JavaStatic(KMember member, KCall call) {
    var owner = member.Receiver switch {
      KName { Name: var name } when this.Scope.Find(name) is null && this.TypeNamed(name) is null => name,
      KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "lang" }, Name: var qualified } when this.JavaIsThePackage => qualified,
      _ => null
    };
    if (owner is null || call.Trailing is not null)
      return null;

    var type = owner switch { "Integer" => IrType.I32, "Long" => IrType.I64, _ => null };
    var arguments = call.Arguments;
    if (owner == "System" && member.Name == "arraycopy" && arguments.Count == 5) {
      var source = this.Value(this.Expression(arguments[0], null));
      if (!source.Type.IsArray)
        throw Refuse(KotlinFrontend.Memory, arguments[0], $"System.arraycopy of {this.An(source)}, which is no array");

      var target = this.Value(this.Expression(arguments[2], source.Type));
      if (target.Type != source.Type)
        throw Refuse(KotlinFrontend.Memory, arguments[2], $"System.arraycopy of {this.An(source)} into {this.An(target)}");

      IrExpr Int(int index) => this.Coerce(this.Expression(arguments[index], IrType.I32), IrType.I32, arguments[index]);
      return new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [source, Int(1), target, Int(3), Int(4)]);
    }

    if (owner == "System" && this.SystemMember(member, arguments) is { } system)
      return system;

    if (owner == "Character" && member.Name == "digit" && arguments.Count == 2) {
      // Character.digit(c, radix) (#3566): Kotlin's own digit of the radix, -1 for a radix outside 2..36 as the JDK has it.
      var character = this.Expression(arguments[0], IrType.U16);
      if (!this.IsChar(character))
        throw Refuse(KotlinFrontend.Function, arguments[0], "Character.digit of a code point is outside the imported subset: it takes a Char");

      var unit = this.Once(new IrConvert(IrType.I32, this.Value(character)), "code");
      var radix = this.Once(this.Coerce(this.Expression(arguments[1], IrType.I32), IrType.I32, arguments[1]), "radix");
      var valid = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.GreaterOrEqual, radix, Integer(2)), new IrBinary(IrBinaryOp.LessOrEqual, radix, Integer(36)));
      return new IrConditional(valid, new IrCall(this.Digit(), IrType.I32, [unit, radix]), Integer(-1));
    }

    // The tests of half a code point of two units (#5007): a Char, as the JDK declares them.
    if (owner == "Character" && member.Name is "isHighSurrogate" or "isLowSurrogate" or "isSurrogate" && arguments.Count == 1)
      return SurrogateTest(member.Name, this.Coerce(this.Expression(arguments[0], IrType.U16), IrType.U16, arguments[0]));

    // Character.charCount(codePoint): 2 from U+10000 on, whatever the code point, 1 below.
    if (owner == "Character" && member.Name == "charCount" && arguments.Count == 1)
      return new IrConditional(new IrBinary(IrBinaryOp.GreaterOrEqual, this.Coerce(this.Expression(arguments[0], IrType.I32), IrType.I32, arguments[0]), Integer(0x10000)), Integer(2), Integer(1));

    if (owner == "Character" && member.Name == "toChars" && arguments.Count == 1)
      return new IrCall(this.CodeUnitsOfCodePoint(), IrType.Array(IrType.U16), [this.Coerce(this.Expression(arguments[0], IrType.I32), IrType.I32, arguments[0])]);

    if (type is null)
      return null;

    IrExpr Value(int index) => this.Coerce(this.Expression(arguments[index], type), type, arguments[index]);
    switch (member.Name, arguments.Count) {
      case ("toHexString", 1):
        return new IrCall(this.HexText(type), IrType.String, [Value(0)]);
      case ("numberOfLeadingZeros", 1):
        return new IrIntrinsic(IrIntrinsicOp.LeadingZeroCount, IrType.I32, [Value(0)]);
      case ("numberOfTrailingZeros", 1):
        return new IrIntrinsic(IrIntrinsicOp.TrailingZeroCount, IrType.I32, [Value(0)]);
      case ("bitCount", 1):
        return new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [Value(0)]);
      case ("reverse", 1):
        return new IrIntrinsic(IrIntrinsicOp.BitReverse, type, [Value(0)]);
      case ("signum", 1):
        return new IrIntrinsic(IrIntrinsicOp.Sign, IrType.I32, [Value(0)]);
      case ("rotateLeft" or "rotateRight", 2):
        return new IrIntrinsic(member.Name == "rotateLeft" ? IrIntrinsicOp.RotateLeft : IrIntrinsicOp.RotateRight, type,
          [Value(0), this.Coerce(this.Expression(arguments[1], IrType.I32), IrType.I32, arguments[1])]);
      case ("lowestOneBit", 1): {
        var value = this.Once(Value(0), "value");
        return new IrBinary(IrBinaryOp.And, value, new IrUnary(IrUnaryOp.Negate, value));
      }
      case ("highestOneBit", 1): {
        // 0 has no bit set; otherwise the top bit shifted right past the leading zeros.
        var value = this.Once(Value(0), "value");
        var top = new IrConst(type, type == IrType.I32 ? int.MinValue : long.MinValue);
        return new IrConditional(new IrBinary(IrBinaryOp.Equal, value, new IrConst(type, 0)), new IrConst(type, 0),
          new IrBinary(IrBinaryOp.ShiftRightLogical, top, new IrIntrinsic(IrIntrinsicOp.LeadingZeroCount, IrType.I32, [value])));
      }
      case ("compare", 2): {
        var (left, right) = (this.Once(Value(0), "left"), this.Once(Value(1), "right"));
        return new IrConditional(new IrBinary(IrBinaryOp.Less, left, right), Integer(-1),
          new IrConditional(new IrBinary(IrBinaryOp.Equal, left, right), Integer(0), Integer(1)));
      }
      case ("compareUnsigned", 2): {
        // The values as unsigned numbers of the same bits (#2952): -1 is the largest.
        var unsigned = Unsigned(type);
        var (left, right) = (this.Once(new IrConvert(unsigned, Value(0)), "left"), this.Once(new IrConvert(unsigned, Value(1)), "right"));
        return new IrConditional(new IrBinary(IrBinaryOp.Less, left, right), Integer(-1),
          new IrConditional(new IrBinary(IrBinaryOp.Equal, left, right), Integer(0), Integer(1)));
      }
      case ("divideUnsigned" or "remainderUnsigned", 2): {
        // A zero divisor throws ArithmeticException, as the IR's division by zero does.
        var unsigned = Unsigned(type);
        return new IrConvert(type, new IrBinary(member.Name == "divideUnsigned" ? IrBinaryOp.Divide : IrBinaryOp.Remainder,
          new IrConvert(unsigned, Value(0)), new IrConvert(unsigned, Value(1))));
      }
      default:
        throw Refuse(KotlinFrontend.Function, call, $"the function '{owner}.{member.Name}' of java.lang is outside the imported subset");
    }
  }

  /// <summary>
  /// <c>isHighSurrogate</c>, <c>isLowSurrogate</c> and <c>isSurrogate</c> of a unit (#5007): the top six bits of the unit
  /// name the half, the top five that it is one.
  /// </summary>
  private static IrBinary SurrogateTest(string name, IrExpr unit) {
    var (mask, half) = name switch { "isHighSurrogate" => (0xFC00, 0xD800), "isLowSurrogate" => (0xFC00, 0xDC00), _ => (0xF800, 0xD800) };
    return new(IrBinaryOp.Equal, new IrBinary(IrBinaryOp.And, new IrConvert(IrType.I32, unit), Integer(mask)), Integer(half));
  }

  /// <summary>The unsigned type of the bits of <c>Int</c> or <c>Long</c>.</summary>
  private static IrType Unsigned(IrType type) => type == IrType.I32 ? IrType.U32 : IrType.U64;

  /// <summary>
  /// The members of <c>java.lang.System</c> (#2920) with an equivalent on every host: <c>nanoTime</c> the
  /// monotonic clock, <c>currentTimeMillis</c> the wall clock in whole milliseconds, <c>lineSeparator</c>,
  /// <c>getenv(name)</c> a <c>String?</c>, and <c>getProperty</c> of <c>line.separator</c> and
  /// <c>user.dir</c>, the working directory a program cannot change. Any other property is refused: the
  /// JVM's own values (<c>java.home</c>, <c>user.home</c>) and those a program sets have no equivalent.
  /// <see langword="null"/> where the member is none of these.
  /// </summary>
  private IrExpr? SystemMember(KMember member, IReadOnlyList<KExpression> arguments) {
    switch (member.Name, arguments.Count) {
      case ("nanoTime", 0):
        return IrHost.Of(IrHostOp.MonotonicClock);
      case ("currentTimeMillis", 0):
        return new IrBinary(IrBinaryOp.Divide, IrHost.Of(IrHostOp.WallClock), new IrConst(IrType.I64, 1_000_000));
      case ("lineSeparator", 0):
        return LineSeparator();
      case ("getenv", 1): {
        var value = this.Once(IrHost.Of(IrHostOp.Environment, this.TextArgument(arguments[0], "getenv")), "variable");
        var type = IrType.Optional(IrType.String);
        return new IrConditional(new IrIsNull(value), new IrNone(type), new IrSome(value));
      }
      case ("getProperty", 1) when arguments[0] is KString { Value: "line.separator" }:
        return LineSeparator();
      case ("getProperty", 1) when arguments[0] is KString { Value: "user.dir" }:
        return IrHost.Of(IrHostOp.WorkingDirectory);
      case ("getProperty", _):
        throw Refuse(KotlinFrontend.Function, member, PropertyRefused);
      default:
        return null;
    }
  }

  private const string PropertyRefused = "System.getProperty of anything but \"line.separator\" or \"user.dir\", or of \"os.name\" but as the receiver of startsWith, is outside the imported subset: the JVM's own properties have no equivalent";

  /// <summary>The locals of a <c>val</c> of <c>System.getProperty("os.name")</c>, read only by <c>startsWith</c> (#4085).</summary>
  private readonly HashSet<IrLocal> _operatingSystemNames = [];

  /// <summary>Whether an expression is <c>System.getProperty("os.name")</c> of the JDK's <c>System</c>.</summary>
  private bool IsOperatingSystemName(KExpression expression)
    => expression is KCall { Callee: KMember { Receiver: KName { Name: "System" }, Name: "getProperty" }, Arguments: [KString { Value: "os.name" }], Trailing: null }
      && this.Scope.Find("System") is null && this.TypeNamed("System") is null;

  /// <summary>Whether a receiver of <c>startsWith</c> is the operating system's name: the call itself, or a <c>val</c> holding it, also with <c>!!</c> (#4085).</summary>
  private bool HoldsOperatingSystemName(KExpression receiver) {
    if (this.IsOperatingSystemName(receiver))
      return true;

    var name = receiver is KPostfix { Operator: "!!", Operand: KName forced } ? forced : receiver as KName;
    return name is not null && this.Scope.Find(name.Name) is { } held && this._operatingSystemNames.Contains(held.Local);
  }

  /// <summary>
  /// <c>val os = System.getProperty("os.name")</c> (#4085): the local holds the host's name of the platform, which no
  /// read gives out - a read other than as the receiver of <c>startsWith</c> is refused, as the call is - and
  /// <c>os.startsWith(prefix)</c> is the JVM's answer on the platform, as on the call itself.
  /// </summary>
  private bool DeclareOperatingSystemName(KVariable variable, KExpression initializer, List<IrStmt> into) {
    if (variable.Mutable || !this.IsOperatingSystemName(initializer))
      return false;

    var held = this.NewLocal(variable.Name, IrType.String);
    into.Add(new IrDeclare(held, IrHost.Of(IrHostOp.Platform)));
    this.Scope.Add(variable.Name, new Variable(held, false));
    this._operatingSystemNames.Add(held);
    return true;
  }

  /// <summary>The JVM's <c>line.separator</c>: <c>\r\n</c> on Windows, <c>\n</c> elsewhere.</summary>
  private static IrExpr LineSeparator()
    => new IrConditional(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [IrHost.Of(IrHostOp.Platform), new IrStrConst("windows")]), new IrStrConst("\r\n"), new IrStrConst("\n"));

  /// <summary>
  /// <c>System.getProperty("os.name").startsWith(prefix)</c> of a constant prefix (#2920): whether the JVM's
  /// name of the platform starts with it - <c>Linux</c>, <c>Mac OS X</c>, <c>Windows</c> followed by its
  /// version. A prefix that reaches into the version of Windows is refused, as the host names no version;
  /// on another platform the JVM's name is not known and only the empty prefix holds.
  /// </summary>
  private IrExpr OperatingSystemStarts(KExpression prefixArgument) {
    if (prefixArgument is not KString { Value: var prefix })
      throw Refuse(KotlinFrontend.Function, prefixArgument, "startsWith of System.getProperty(\"os.name\") takes a constant here");

    const string Windows = "Windows";
    if (prefix.StartsWith(Windows, StringComparison.Ordinal) && prefix.Length > Windows.Length)
      throw Refuse(KotlinFrontend.Function, prefixArgument, "startsWith of System.getProperty(\"os.name\") with the version of Windows, which the host does not name, is outside the imported subset");

    IrExpr Truth(bool value) => new IrConst(IrType.Bool, value ? 1 : 0);
    IrExpr On(string platform) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [IrHost.Of(IrHostOp.Platform), new IrStrConst(platform)]);
    return new IrConditional(On("linux"), Truth("Linux".StartsWith(prefix, StringComparison.Ordinal)),
      new IrConditional(On("darwin"), Truth("Mac OS X".StartsWith(prefix, StringComparison.Ordinal)),
        new IrConditional(On("windows"), Truth(Windows.StartsWith(prefix, StringComparison.Ordinal)), Truth(prefix.Length == 0))));
  }


  /// <summary>
  /// <c>exitProcess(status)</c> as a statement (#2920): the host ends the process with the status, and no
  /// <c>finally</c> runs, as <c>System.exit</c> runs none. As a value, which Kotlin types <c>Nothing</c>, it is refused.
  /// </summary>
  private IrExpr ExitProcess(KCall call, IrType? expected) {
    if (expected is not null && expected != IrType.Void)
      throw Refuse(KotlinFrontend.Function, call, "exitProcess as a value is outside the imported subset");

    return IrHost.Of(IrHostOp.Exit, this.Coerce(this.Expression(call.Arguments[0], IrType.I32), IrType.I32, call.Arguments[0]));
  }

  /// <summary>
  /// <c>synchronized(lock) { … }</c> (#2920): the lock evaluated once, then the block inlined, its value the
  /// call's. The IR runs one thread - threads of the JDK (<c>Executors</c>, <c>Thread</c>) are refused - so
  /// no other code can hold the monitor and taking it changes nothing.
  /// </summary>
  private IrExpr Synchronized(KExpression monitor, KLambda block) {
    _ = this.Once(this.Value(this.Expression(monitor, null)), "monitor");
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    var type = this.InferResult(block, [], "synchronized");
    var produced = this.Inline(block, "synchronized", [], type, statements);
    this.Restore(saved, statements);
    return produced is null ? Unit : new IrLocalRef(produced);
  }

  /// <summary>
  /// <c>BigDecimal(d).setScale(n, RoundingMode.HALF_EVEN).toFloat()</c> or <c>toDouble()</c> of a <c>Double</c>
  /// (#2956): the exact value of the double rounded to <c>n</c> decimal places, a tie to the even digit, as
  /// <c>FixedDotNet</c> writes it, then the nearest <c>Float</c> or <c>Double</c> of that decimal, as
  /// <c>BigDecimal.floatValue</c> and <c>doubleValue</c> give it. The result is never a negative zero:
  /// a <c>BigDecimal</c> carries no sign of zero. A NaN or an infinity throws <c>NumberFormatException</c>
  /// "Infinite or NaN", as the constructor does. Any other use of <c>BigDecimal</c> is refused.
  /// </summary>
  private IrExpr ScaledDecimal(KCall constructor, KCall scaled, IrType type) {
    if (constructor.Arguments is not [var argument] || argument is KNamedArgument or KSpread || constructor.Trailing is not null)
      throw Refuse(KotlinFrontend.Function, constructor, "BigDecimal of anything but one Double is outside the imported subset");
    if (scaled.Arguments is not [KInteger { Unsigned: false, Long: false, Value: <= NumberTextOperations.MaxDotNetDigits } digits, KMember { Receiver: KName { Name: "RoundingMode" }, Name: var mode }] || scaled.Trailing is not null)
      throw Refuse(KotlinFrontend.Function, scaled, $"setScale of BigDecimal takes a constant scale of 0 to {NumberTextOperations.MaxDotNetDigits} and a RoundingMode here");
    if (mode != "HALF_EVEN" || this.Scope.Find("RoundingMode") is not null || this.TypeNamed("RoundingMode") is not null)
      throw Refuse(KotlinFrontend.Function, scaled.Arguments[1], $"setScale of BigDecimal with RoundingMode.{mode}, a rounding but RoundingMode.HALF_EVEN, is outside the imported subset");

    var value = this.Value(this.Expression(argument, IrType.F64));
    if (value.Type != IrType.F64)
      throw Refuse(KotlinFrontend.Function, argument, $"BigDecimal of {this.An(value)} is outside the imported subset: it takes a Double here");

    var exact = this.Once(value, "exact");
    this._pending.Add(new IrIf(Not(new IrIntrinsic(IrIntrinsicOp.IsFinite, IrType.Bool, [exact])),
      new IrBlock([new IrThrow(this.NewException(IrExceptionClass.FormatException, "Infinite or NaN"))]), null));
    var rounded = this.Once(Intrinsic(IrIntrinsicOp.ParseDotNet, type, Intrinsic(IrIntrinsicOp.FixedDotNet, IrType.String, exact, Integer((int)digits.Value))), "rounded");
    var zero = new IrConst(type, 0);
    return new IrConditional(new IrBinary(IrBinaryOp.Equal, rounded, zero), zero, rounded);
  }

  /// <summary>
  /// <c>Integer.toHexString</c> and <c>Long.toHexString</c> (#3829): the value read as unsigned, in lower-case
  /// hexadecimal digits without leading zeros, one digit for zero.
  /// </summary>
  private string HexText(IrType type) => this.Helper($"java hex {type}", IrType.String, [new IrLocal("value", type)], parameters => {
    var rest = new IrLocal("rest", type);
    var written = new IrLocal("written", IrType.String);
    IrExpr Digit() {
      var low = new IrBinary(IrBinaryOp.And, Local(rest), new IrConst(type, 15));
      return new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String,
        [new IrStrConst("0123456789abcdef"), type == IrType.I32 ? low : new IrConvert(IrType.I32, low), new IrConst(IrType.I32, 1)]);
    }

    IrStmt Shifted() => new IrAssign(rest, new IrBinary(IrBinaryOp.ShiftRightLogical, Local(rest), new IrConst(IrType.I32, 4)));
    return [
      new IrDeclare(rest, Local(parameters[0])),
      new IrDeclare(written, Digit()),
      Shifted(),
      new IrWhile(new IrBinary(IrBinaryOp.NotEqual, Local(rest), new IrConst(type, 0)), new IrBlock([
        new IrAssign(written, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [Digit(), Local(written)])),
        Shifted()
      ])),
      new IrReturn(Local(written))
    ];
  });

}
