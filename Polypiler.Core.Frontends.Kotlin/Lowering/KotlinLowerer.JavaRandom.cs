using System;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>java.util.Random</c> (#3970): the 48-bit linear congruential generator the JDK's javadoc specifies,
/// a class of the module holding the state, so that a seed gives the JVM's sequence to the bit on every
/// host. The constants and the steps are the javadoc's: a seed is scrambled with <c>0x5DEECE66D</c>,
/// each step multiplies by <c>0x5DEECE66D</c>, adds <c>0xB</c> and keeps 48 bits, and <c>next(bits)</c>
/// is the top <c>bits</c> of them. <c>Random()</c> seeds from the monotonic clock, as the JDK does,
/// mixed with the JDK's first seed uniquifier; its sequence is not specified.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region java.util.Random

  /// <summary>The multiplier of the generator, from the javadoc of <c>java.util.Random</c>.</summary>
  private const long RandomMultiplier = 0x5DEECE66DL;

  /// <summary>The addend of the generator, from the javadoc.</summary>
  private const long RandomAddend = 0xBL;

  /// <summary>The 48 bits the generator keeps.</summary>
  private const long RandomMask = (1L << 48) - 1;

  /// <summary>
  /// What <c>Random()</c> mixes the clock with: the JDK's first seed uniquifier,
  /// <c>8682522807148012L * 1181783497276652981L</c>, wrapped to 64 bits.
  /// </summary>
  private const long RandomUniquifier = 3447679086515839964L;

  /// <summary>The class of the generators, made at the first use.</summary>
  private Container? _javaRandom;

  /// <summary>Whether a type is the class of the generators.</summary>
  private bool IsJavaRandom(IrType type) => this._javaRandom is { } made && type == IrType.Object(made.Type!);

  /// <summary>
  /// Whether <c>Random</c> stands for <c>java.util.Random</c>: imported by its name or with <c>java.util.*</c>,
  /// no class of the program of the name, and no other import that gives the name, which wins over a star.
  /// </summary>
  private bool ImportsJavaRandom()
    => this._imports.Any(import => import is "java.util.Random" or "java.util.*") && this.TypeNamed("Random") is null
      && !this._imports.Any(import => import != "java.util.Random" && (import.EndsWith(".Random", StringComparison.Ordinal) || import.EndsWith(" as Random", StringComparison.Ordinal)));

  /// <summary>Whether a class, an object or a function at the top of the file is named <c>Random</c>.</summary>
  private bool _declaresRandom;

  /// <summary>
  /// Refuses <c>Random</c> where it is a declaration of the file and <c>java.util.Random</c> is imported by
  /// its name: kotlinc takes the import where the arguments fit it, and the file's own where they do not.
  /// A declaration inside a class or a function wins over the import and is no such case.
  /// </summary>
  private void CheckRandomOfTheFile(KNode at) {
    if (!this._declaresRandom || !this._imports.Contains("java.util.Random"))
      return;

    var inner = this.Containers.TakeWhile(container => !ReferenceEquals(container, this._file));
    if (inner.Any(container => container.Nested.ContainsKey("Random") || container.Functions.ContainsKey("Random") || container.Generics.ContainsKey("Random")
        || this.MethodsOf(container, "Random") is not null && this.ThisOf(container) is not null))
      return;

    throw Refuse(KotlinFrontend.Function, at, "'Random' names both the imported java.util.Random and a declaration of the file, which is outside the imported subset; java.util.Random by its full name is in it");
  }

  /// <summary>The type of <c>java.util.Random</c> by its full name or its imported one, or <see langword="null"/>.</summary>
  private IrType? JavaRandomTypeNamed(KTypeRef type) => type.Arguments.Count > 0 ? null : type.Name switch {
    "java.util.Random" => this.JavaRandomType(type),
    "Random" when this.ImportsJavaRandom() => this.JavaRandomType(type),
    _ => null
  };

  /// <summary>The class of the generators: the 48 bits of the state.</summary>
  private Container JavaRandomClass(KNode at) => this._javaRandom ??= this.LibraryClass("Random", [("seed", TypeRef("Long"), IrType.I64)], at, ["seed"]);

  private IrType JavaRandomType(KNode at) => IrType.Object(this.JavaRandomClass(at).Type!);

  private IrExpr RandomSeed(IrExpr random) => new IrFieldLoad(random, this._javaRandom!.Fields[0]);

  private static IrExpr Long(long value) => new IrConst(IrType.I64, value);

  /// <summary>Whether a call is the constructor <c>Random(…)</c> of <c>java.util</c> by the imported name.</summary>
  private bool IsJavaRandomConstructor(string name) => name == "Random" && this.Scope.Find(name) is null && this.ImportsJavaRandom();

  /// <summary><c>Random()</c> and <c>Random(seed)</c>; any other argument list is refused by name.</summary>
  private IrExpr NewJavaRandom(KCall call) {
    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Count > 1 || arguments.Any(argument => argument is KNamedArgument or KSpread))
      throw Refuse(KotlinFrontend.Function, call, $"java.util.Random of {arguments.Count + (call.Trailing is null ? 0 : 1)} arguments is outside the imported subset; it takes none or a Long seed");

    var type = this.JavaRandomType(call);
    IrExpr seed;
    if (arguments.Count == 0)
      seed = Binary(IrBinaryOp.Xor, IrHost.Of(IrHostOp.MonotonicClock), Long(RandomUniquifier));
    else {
      var given = this.Value(this.Expression(arguments[0], IrType.I64));
      if (!given.Type.IsInteger)
        throw Refuse(KotlinFrontend.Function, arguments[0], $"java.util.Random of a {Spelled(given.Type)} is outside the imported subset; its seed is a Long");

      seed = this.Coerce(given, IrType.I64, arguments[0]);
    }

    return new IrNew(type, this._javaRandom!.Type!.Constructors[0], [new IrCall(this.RandomScrambled(), IrType.I64, [seed])]);
  }

  /// <summary>
  /// <c>r.nextInt()</c> and the other members of a generator the subset has, or <see langword="null"/>
  /// for a name it has none of.
  /// </summary>
  private IrExpr? JavaRandomCall(IrExpr receiver, KMember member, KCall call) {
    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    switch (member.Name, arguments.Count) {
      case ("nextInt", 0):
        return new IrCall(this.RandomNext(call), IrType.I32, [receiver, Integer(32)]);
      case ("nextInt", 1):
        return new IrCall(this.RandomBounded(call), IrType.I32, [receiver, this.IntArgument(arguments[0])]);
      case ("nextLong", 0):
        return new IrCall(this.RandomLong(call), IrType.I64, [receiver]);
      case ("nextBoolean", 0):
        return Binary(IrBinaryOp.NotEqual, new IrCall(this.RandomNext(call), IrType.I32, [receiver, Integer(1)]), Integer(0));
      case ("nextFloat", 0):
        return Binary(IrBinaryOp.Divide, new IrConvert(IrType.F32, new IrCall(this.RandomNext(call), IrType.I32, [receiver, Integer(24)])),
          new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, 1 << 24)));
      case ("nextDouble", 0):
        return new IrCall(this.RandomDouble(call), IrType.F64, [receiver]);
      case ("setSeed", 1):
        return new IrCall(this.RandomReseeded(call), IrType.Void, [receiver, this.Coerce(this.Expression(arguments[0], IrType.I64), IrType.I64, arguments[0])]);
      default:
        return null;
    }
  }

  private static KotlinRefusal JavaRandomMemberRefused(KNode at, string name)
    => Refuse(KotlinFrontend.Function, at, $"the member '{name}' of java.util.Random is outside the imported subset");

  /// <summary>A seed as the constructor and <c>setSeed</c> scramble it: <c>(seed ^ 0x5DEECE66D) &amp; (2^48 - 1)</c>.</summary>
  private string RandomScrambled()
    => this.Helper("java random scramble", IrType.I64, [new IrLocal("seed", IrType.I64)], parameters => [
      new IrReturn(Binary(IrBinaryOp.And, Binary(IrBinaryOp.Xor, Local(parameters[0]), Long(RandomMultiplier)), Long(RandomMask)))
    ]);

  /// <summary><c>setSeed(seed)</c>: a call without a value, so that the generator is taken before its seed is computed.</summary>
  private string RandomReseeded(KNode at)
    => this.Helper("java random reseed", IrType.Void, [new IrLocal("random", this.JavaRandomType(at)), new IrLocal("seed", IrType.I64)], parameters => [
      new IrFieldStore(Local(parameters[0]), this._javaRandom!.Fields[0], new IrCall(this.RandomScrambled(), IrType.I64, [Local(parameters[1])]))
    ]);

  /// <summary><c>next(bits)</c>: one step of the generator, the top <c>bits</c> of its 48 as an <c>Int</c>.</summary>
  private string RandomNext(KNode at) {
    var type = this.JavaRandomType(at);
    return this.Helper("java random next", IrType.I32, [new IrLocal("random", type), new IrLocal("bits", IrType.I32)], parameters => {
      var (random, bits) = (Local(parameters[0]), Local(parameters[1]));
      var seed = new IrLocal("seed", IrType.I64);
      return [
        new IrDeclare(seed, Binary(IrBinaryOp.And, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, this.RandomSeed(random), Long(RandomMultiplier)), Long(RandomAddend)), Long(RandomMask))),
        new IrFieldStore(random, this._javaRandom!.Fields[0], Local(seed)),
        new IrReturn(new IrConvert(IrType.I32, Binary(IrBinaryOp.ShiftRightLogical, Local(seed), Binary(IrBinaryOp.Subtract, Integer(48), bits))))
      ];
    });
  }

  /// <summary>
  /// <c>nextInt(bound)</c> as the javadoc has it: a power of two from the top bits, any other bound by
  /// rejecting the draws of the last incomplete stretch; a bound below 1 is the JDK's error.
  /// </summary>
  private string RandomBounded(KNode at) {
    var type = this.JavaRandomType(at);
    return this.Helper("java random bounded", IrType.I32, [new IrLocal("random", type), new IrLocal("bound", IrType.I32)], parameters => {
      var (random, bound) = (Local(parameters[0]), Local(parameters[1]));
      IrExpr Next31() => new IrCall(this.RandomNext(at), IrType.I32, [random, Integer(31)]);
      var (r, m, u) = (new IrLocal("r", IrType.I32), new IrLocal("m", IrType.I32), new IrLocal("u", IrType.I32));
      return [
        new IrIf(Binary(IrBinaryOp.LessOrEqual, bound, Integer(0)), new IrBlock([
          new IrThrow(this.NewException(IrExceptionClass.ArgumentException, new IrStrConst("bound must be positive")))
        ]), null),
        new IrDeclare(r, Next31()),
        new IrDeclare(m, Binary(IrBinaryOp.Subtract, bound, Integer(1))),
        new IrIf(Binary(IrBinaryOp.Equal, Binary(IrBinaryOp.And, bound, Local(m)), Integer(0)), new IrBlock([
          new IrReturn(new IrConvert(IrType.I32, Binary(IrBinaryOp.ShiftRight,
            Binary(IrBinaryOp.Multiply, new IrConvert(IrType.I64, bound), new IrConvert(IrType.I64, Local(r))), Integer(31))))
        ]), null),
        new IrDeclare(u, Local(r)),
        new IrAssign(r, Binary(IrBinaryOp.Remainder, Local(u), bound)),
        new IrWhile(Binary(IrBinaryOp.Less, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Subtract, Local(u), Local(r)), Local(m)), Integer(0)), new IrBlock([
          new IrAssign(u, Next31()),
          new IrAssign(r, Binary(IrBinaryOp.Remainder, Local(u), bound))
        ])),
        new IrReturn(Local(r))
      ];
    });
  }

  /// <summary><c>nextLong()</c>: <c>((long)next(32) &lt;&lt; 32) + next(32)</c>, the first draw the high half.</summary>
  private string RandomLong(KNode at) {
    var type = this.JavaRandomType(at);
    return this.Helper("java random long", IrType.I64, [new IrLocal("random", type)], parameters => {
      var random = Local(parameters[0]);
      var high = new IrLocal("high", IrType.I64);
      return [
        new IrDeclare(high, new IrConvert(IrType.I64, new IrCall(this.RandomNext(at), IrType.I32, [random, Integer(32)]))),
        new IrReturn(Binary(IrBinaryOp.Add, Binary(IrBinaryOp.ShiftLeft, Local(high), Integer(32)), new IrConvert(IrType.I64, new IrCall(this.RandomNext(at), IrType.I32, [random, Integer(32)]))))
      ];
    });
  }

  /// <summary><c>nextDouble()</c>: <c>(((long)next(26) &lt;&lt; 27) + next(27)) * 0x1.0p-53</c>.</summary>
  private string RandomDouble(KNode at) {
    var type = this.JavaRandomType(at);
    return this.Helper("java random double", IrType.F64, [new IrLocal("random", type)], parameters => {
      var random = Local(parameters[0]);
      var high = new IrLocal("high", IrType.I64);
      var bits = Binary(IrBinaryOp.Add, Binary(IrBinaryOp.ShiftLeft, Local(high), Integer(27)), new IrConvert(IrType.I64, new IrCall(this.RandomNext(at), IrType.I32, [random, Integer(27)])));
      return [
        new IrDeclare(high, new IrConvert(IrType.I64, new IrCall(this.RandomNext(at), IrType.I32, [random, Integer(26)]))),
        new IrReturn(Binary(IrBinaryOp.Multiply, new IrConvert(IrType.F64, bits), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1.0 / (1L << 53)))))
      ];
    });
  }

  #endregion
}
