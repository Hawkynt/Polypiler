using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  /// <summary>The factories of the primitive arrays, <c>intArrayOf</c> and its siblings, by name.</summary>
  private static readonly Dictionary<string, IrType> _arrayFactories = new(StringComparer.Ordinal) {
    ["byteArrayOf"] = IrType.I8, ["shortArrayOf"] = IrType.I16, ["intArrayOf"] = IrType.I32, ["longArrayOf"] = IrType.I64,
    ["floatArrayOf"] = IrType.F32, ["doubleArrayOf"] = IrType.F64, ["booleanArrayOf"] = IrType.Bool, ["charArrayOf"] = IrType.U16
  };

  /// <summary>The exception classes of Kotlin and <c>java.lang</c> the subset throws, with the class of the IR's library of each (<c>docs/reference/exceptions.md</c>, "Kotlin").</summary>
  private static readonly Dictionary<string, IrClassType> _exceptions = new(StringComparer.Ordinal) {
    ["Exception"] = IrExceptionClass.Exception, ["RuntimeException"] = IrExceptionClass.Exception, ["Throwable"] = IrExceptionClass.Exception,
    ["ArithmeticException"] = IrExceptionClass.ArithmeticException,
    ["IllegalArgumentException"] = IrExceptionClass.ArgumentException, ["IllegalStateException"] = IrExceptionClass.InvalidOperationException,
    ["UnsupportedOperationException"] = IrExceptionClass.NotSupportedException,
    ["IndexOutOfBoundsException"] = IrExceptionClass.IndexOutOfRangeException, ["ArrayIndexOutOfBoundsException"] = IrExceptionClass.IndexOutOfRangeException,
    ["NullPointerException"] = IrExceptionClass.NullReferenceException, ["ClassCastException"] = IrExceptionClass.InvalidCastException,
    ["NoSuchElementException"] = IrExceptionClass.KeyNotFoundException, ["NumberFormatException"] = IrExceptionClass.FormatException,
    ["IOException"] = IrExceptionClass.IoError
  };

  /// <summary>The functions of <c>kotlin.math</c> the subset has, with the IR operation of each; every one is correctly rounded or exact.</summary>
  private static readonly Dictionary<string, IrIntrinsicOp> _math = new(StringComparer.Ordinal) {
    ["sqrt"] = IrIntrinsicOp.Sqrt, ["floor"] = IrIntrinsicOp.Floor, ["ceil"] = IrIntrinsicOp.Ceiling, ["truncate"] = IrIntrinsicOp.Truncate,
    ["round"] = IrIntrinsicOp.RoundEven
  };

  /// <summary>
  /// The functions of <c>kotlin.math</c> with a tolerance, with the IR operation of each: <c>java.lang.Math</c>'s on a
  /// <c>Double</c>, which the function of a <c>Float</c> calls on the widened value and narrows the result of.
  /// </summary>
  private static readonly Dictionary<string, IrIntrinsicOp> _transcendental = new(StringComparer.Ordinal) {
    ["exp"] = IrIntrinsicOp.Exp, ["expm1"] = IrIntrinsicOp.ExpM1, ["ln"] = IrIntrinsicOp.Log, ["ln1p"] = IrIntrinsicOp.Log1P, ["log10"] = IrIntrinsicOp.Log10,
    ["sin"] = IrIntrinsicOp.Sin, ["cos"] = IrIntrinsicOp.Cos, ["tan"] = IrIntrinsicOp.Tan, ["asin"] = IrIntrinsicOp.Asin, ["acos"] = IrIntrinsicOp.Acos,
    ["atan"] = IrIntrinsicOp.Atan, ["sinh"] = IrIntrinsicOp.Sinh, ["cosh"] = IrIntrinsicOp.Cosh, ["tanh"] = IrIntrinsicOp.Tanh, ["cbrt"] = IrIntrinsicOp.Cbrt
  };

  /// <summary>The functions of two arguments of <c>kotlin.math</c> with a tolerance.</summary>
  private static readonly Dictionary<string, IrIntrinsicOp> _transcendental2 = new(StringComparer.Ordinal) {
    ["hypot"] = IrIntrinsicOp.Hypot, ["atan2"] = IrIntrinsicOp.Atan2
  };

  /// <summary><c>ln(2.0)</c> as <c>java.lang.Math.log</c> gives it, which Kotlin's <c>log2</c> divides by.</summary>
  private const double Ln2 = 0.6931471805599453;

  /// <summary>An operation of <c>java.lang.Math</c> on a <c>Double</c>, for a <c>Float</c> on the widened values and narrowed back, as <c>kotlin.math</c> computes it.</summary>
  private static IrExpr InDouble(IrType type, Func<IReadOnlyList<IrExpr>, IrExpr> operation, params IrExpr[] values) {
    var result = operation([.. values.Select(value => Widen(value, IrType.F64))]);
    return type == IrType.F32 ? new IrConvert(IrType.F32, result) : result;
  }

  /// <summary>A function of <c>kotlin.math</c> with a tolerance or of two arguments; <see langword="null"/> for any other name.</summary>
  private IrExpr? MathFunction(string name, KCall call) {
    var arguments = call.Arguments;
    if (_transcendental.TryGetValue(name, out var op) && arguments.Count == 1) {
      var value = this.FloatArgument(name, arguments[0], null);
      return InDouble(value.Type, values => new IrIntrinsic(op, IrType.F64, values), value);
    }

    if (name == "log2" && arguments.Count == 1) {
      var value = this.FloatArgument(name, arguments[0], null);
      return InDouble(value.Type, values => new IrBinary(IrBinaryOp.Divide, new IrIntrinsic(IrIntrinsicOp.Log, IrType.F64, values), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, Ln2))), value);
    }

    if ((_transcendental2.TryGetValue(name, out op) || name is "min" or "max") && arguments.Count == 2) {
      var first = this.Value(this.Expression(arguments[0], null));
      var second = this.Expression(arguments[1], first.Type);
      if (arguments[0] is KInteger)
        first = this.Coerce(first, second.Type, arguments[0]);

      second = this.Coerce(second, first.Type, arguments[1]);
      if (name is "min" or "max")
        return first.Type.IsNumeric && first.Type != IrType.I8 && first.Type != IrType.I16 && first.Type != IrType.U8 && first.Type != IrType.U16
          ? Extreme(name == "min" ? IrIntrinsicOp.Min : IrIntrinsicOp.Max, first, second)
          : throw Refuse(KotlinFrontend.Scalar, call, $"{name} of {this.An(first)}: kotlin.math takes Int, Long, UInt, ULong, Float and Double");

      if (!first.Type.IsFloat)
        throw Refuse(KotlinFrontend.Scalar, call, $"{name} of {this.An(first)}: kotlin.math takes Float and Double");

      return InDouble(first.Type, values => new IrIntrinsic(op, IrType.F64, values), first, second);
    }

    return null;
  }

  private IrExpr FloatArgument(string name, KExpression argument, IrType? expected) {
    var value = this.Value(this.Expression(argument, expected));
    return value.Type.IsFloat ? value : throw Refuse(KotlinFrontend.Scalar, argument, $"{name} of {this.An(value)}: kotlin.math takes Float and Double");
  }

  private IrExpr Call(KCall call, IrType? expected) {
    switch (call.Callee) {
      case KName name when this.Scope.Find(name.Name) is { Local.Type: var type } variable && SignatureOf(type) is not null:
        return this.Invoke(new IrLocalRef(variable.Local), call);
      case KName name when this.Scope.Find(name.Name) is { Local.Type.IsObject: true } variable:
        return this.OperatorInvoke(new IrLocalRef(variable.Local), call)
          ?? throw Refuse(KotlinFrontend.Function, call, $"the call of '{name.Name}', {this.An(variable.Local.Type)} whose class has no operator function invoke of {call.Arguments.Count + (call.Trailing is null ? 0 : 1)} parameters");
      case KName name when this.Scope.FindFunction(name.Name) is { } local && !this.BuilderOverload(name.Name, local, call):
        return this.LocalCall(local, call);
      case KName name:
        return this.Function(name.Name, call, expected);
      case KMember { Receiver: KName { Name: "kotlin" or "Math" } } or KMember { Receiver: KMember { Receiver: KName { Name: "kotlin" }, Name: "math" } }
      or KMember { Receiver: KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "lang" }, Name: "Math" } }
        when ((KMember)call.Callee).Receiver is not KName { Name: var library } || this.Scope.Find(library) is null && this.TypeNamed(library) is null:
        return this.Function(((KMember)call.Callee).Name, call, expected, mathOnly: true);
      case KMember { Name: "startsWith", Safe: false, Receiver: var receiver } when call.Arguments.Count == 1 && call.Trailing is null && this.HoldsOperatingSystemName(receiver):
        return this.OperatingSystemStarts(call.Arguments[0]);
      case KMember { Name: "toFloat" or "toDouble" } member when member.Receiver is KCall { Callee: KMember { Name: "setScale", Receiver: KCall { Callee: KName { Name: "BigDecimal" } } constructor } } scaled
        && call.Arguments.Count == 0 && call.Trailing is null && this.Scope.Find("BigDecimal") is null && this.TypeNamed("BigDecimal") is null:
        return this.ScaledDecimal(constructor, scaled, member.Name == "toFloat" ? IrType.F32 : IrType.F64);
      case KMember { Name: "getResourceAsStream" } member when call.Arguments is [var resource] && resource is not (KNamedArgument or KSpread) && call.Trailing is null
        && this.ResourceOwner(member.Receiver) is { } owner:
        return this.ClassResource(owner, resource, call);
      case KMember member when this.DiscoveredThrough(member, call) is { } discovered:
        return discovered;
      case KMember member when this.ResultStatic(member, call, expected) is { } made:
        return made;
      case KMember member when this.JavaNioStatic(member, call) is { } nio:
        return nio;
      case KMember member when this.JavaSecurityStatic(member, call) is { } security:
        return security;
      case KMember member when this.JavaStatic(member, call) is { } java:
        return java;
      case KMember { Name: "toEpochMilli" } member when this.EpochMilli(member, call) is { } millis:
        return millis;
      case KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "io" } } member when this.QualifiedJavaIo(member, call) is { } io:
        return io;
      case KMember member when IsQualifiedConcurrentMap(member) && this.JavaIsThePackage:
        return this.ConcurrentConstruction(call, expected);
      case KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "util" }, Name: "Properties" } when this.JavaIsThePackage:
        return this.NewJavaProperties(call);
      case KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "util" }, Name: "Random" } when this.JavaIsThePackage:
        return this.NewJavaRandom(call);
      case KMember member when this.ReceiverInvoke(member, call) is { } invoked:
        return invoked;
      case KMember member:
        return this.Method(member, call, expected);
      default:
        var callee = this.Value(this.Expression(call.Callee, null));
        return SignatureOf(callee.Type) is not null
          ? this.Invoke(callee, call)
          : this.OperatorInvoke(callee, call) ?? throw Refuse(KotlinFrontend.Function, call, "the call of anything but a function, a member or a function value is outside the imported subset");
    }
  }

  /// <summary>
  /// <c>receiver.f(…)</c> of a variable <c>f</c> of a function type whose first parameter takes the
  /// receiver, as a function type with a receiver is called (#2685): <c>f(receiver, …)</c>. A member of
  /// the name wins over it, and it wins over an extension of the file, as kotlinc resolves them;
  /// <see langword="null"/> where the call is none of these.
  /// </summary>
  private IrExpr? ReceiverInvoke(KMember member, KCall call) {
    if (member.Safe || this.Scope.Find(member.Name) is not { Local: var function } || SignatureOf(function.Type) is not { Parameters: [var first, ..] })
      return null;

    var receiver = this.Probe(() => this.Value(this.Expression(member.Receiver, null))).Type;
    if (receiver != first || this.ContainerOf(receiver) is { } owner && (this.MethodsOf(owner, member.Name) is not null || MemberOf(owner, member.Name) is not null))
      return null;

    return this.Invoke(new IrLocalRef(function), call with { Callee = new KName(member.Name) { At = member.At }, Arguments = [member.Receiver, .. call.Arguments] });
  }

  /// <summary>A call of a function by its name: one of the file, an array factory, or a function of the standard library the subset has.</summary>
  private IrExpr Function(string name, KCall call, IrType? expected, bool mathOnly = false) {
    var arguments = call.Arguments;
    var folded = this.Folded(call);
    if (!mathOnly && this.BuilderCall(name, call) is { } member)
      return member;

    if (!mathOnly && this.Scope.Find(name) is null && this.Built(name, call, expected) is { } built)
      return built;

    if (!mathOnly && this.Scope.Find(name) is null && this.BuiltString(name, call) is { } text)
      return text;

    if (!mathOnly && name == ConcurrentMap)
      this.CheckConcurrentMapOfTheFile(call);

    if (!mathOnly && name == "Random")
      this.CheckRandomOfTheFile(call);

    if (!mathOnly && this.ReceiverTakes(name, call, expected)) {
      var own = this.Implicit(name, call)!;
      return this.Method(own, call with { Callee = own }, expected);
    }

    if (!mathOnly && this.ContainerCall(name, folded) is { } called)
      return called;

    if (!mathOnly && this.Scope.Find(name) is null && this.WithCall(name, call) is { } with)
      return with;

    // A property of a function type, called: Counter(val step: (Int) -> Int) { … step(value) … }.
    if (!mathOnly && call.Callee is KName callee && this.PropertyName(callee) is { } property && SignatureOf(property.Type) is not null)
      return this.Invoke(property, call);

    if (!mathOnly && this.ComparatorCall(name, call, expected) is { } comparator)
      return comparator;

    if (!mathOnly && this.LibraryCall(name, call, expected) is { } library)
      return library;

    if (_math.TryGetValue(name, out var op) && arguments.Count == 1) {
      var value = this.Value(this.Expression(arguments[0], null));
      if (!value.Type.IsFloat)
        throw Refuse(KotlinFrontend.Scalar, call, $"{name} of {this.An(value)}: kotlin.math takes Float and Double");

      // java.lang.Math.round, unlike kotlin.math's, gives a Long or an Int: halves go up, NaN is 0 and the rest saturates (#4453).
      if (name == "round" && mathOnly && call.Callee is KMember { Receiver: KName { Name: "Math" } or KMember { Name: "Math" } })
        return new IrConvert(value.Type == IrType.F64 ? IrType.I64 : IrType.I32, new IrIntrinsic(IrIntrinsicOp.RoundHalfUp, value.Type, [value]), IrConversion.Saturate);

      return new IrIntrinsic(op, value.Type, [value]);
    }

    if (name == "abs" && arguments.Count == 1)
      return Absolute(this.Value(this.Expression(arguments[0], null)), call);

    if (this.MathFunction(name, call) is { } math)
      return math;

    if (mathOnly && name is "floorDiv" or "floorMod" && arguments.Count == 2)
      return this.Floored(name == "floorDiv", this.Value(this.Expression(arguments[0], null)), this.Value(this.Expression(arguments[1], null)), call);

    if (mathOnly && name is "toRadians" or "toDegrees" && arguments.Count == 1)
      return this.Angle(name == "toRadians", arguments[0]);

    if (mathOnly)
      throw Refuse(KotlinFrontend.Function, call, $"the function '{name}' of kotlin.math or java.lang.Math is outside the imported subset");

    switch (name) {
      case "String" when arguments.Count is >= 1 and <= 4 && call.Trailing is null && arguments.All(argument => argument is not (KNamedArgument or KSpread)) && this.TypeNamed(name) is null:
        return this.StringOfCodeUnits(arguments, call);
      case "Properties" when this.IsJavaPropertiesConstructor(name):
        return this.NewJavaProperties(call);
      case "Random" when this.IsJavaRandomConstructor(name):
        return this.NewJavaRandom(call);
      case "StringBuilder" when this.IsStringBuilderConstructor(name):
        return this.NewStringBuilder(call);
      case "File" when this.IsJavaFileConstructor(name):
        return this.NewJavaFile(call);
      case "FileInputStream" or "FileOutputStream" or "ByteArrayInputStream" or "ByteArrayOutputStream" when this.IsJavaStreamConstructor(name):
        return this.NewJavaStream(name, call)!;
      case "Regex" when arguments.Count is 1 or 2 && call.Trailing is null && arguments.All(argument => argument is not (KNamedArgument or KSpread)):
        return this.NewRegex(this.Expression(arguments[0], IrType.String), arguments.Count == 2 ? arguments[1] : null, call);
      case "minOf" or "maxOf" when arguments.Count > 2 && arguments.All(argument => argument is not (KNamedArgument or KSpread or KLambda)):
        return this.Extremes(name, arguments, call, expected);
      case "minOf" or "maxOf" when arguments.Count == 2: {
        // A nullable operand is the value it holds, which kotlinc proved by a smart cast: minOf takes no null (#2701).
        var left = this.Value(this.Expression(arguments[0], expected is { IsOptional: true } ? expected.Underlying : expected));
        var right = this.Value(this.Expression(arguments[1], left.Type));
        if (arguments[0] is KInteger)
          left = this.Coerce(left, right.Type, arguments[0]);

        right = this.Coerce(right, left.Type, arguments[1]);
        if (!left.Type.IsNumeric)
          throw Refuse(KotlinFrontend.Scalar, call, $"{name} of {this.An(left)}");

        var extreme = Extreme(name == "minOf" ? IrIntrinsicOp.Min : IrIntrinsicOp.Max, left, right);
        return this.IsChar(left) ? this.Char(extreme) : extreme;
      }
      case "Char" when arguments.Count == 1:
        return this.Char(new IrConvert(IrType.U16, this.Coerce(this.Expression(arguments[0], IrType.I32), IrType.I32, arguments[0])));
      case "require" or "check" when arguments.Count == 1:
        throw Refuse(KotlinFrontend.Function, call, $"{name} is a statement, not a value");
      case "requireNotNull" or "checkNotNull" when arguments.Count == 1 && arguments[0] is not (KNamedArgument or KSpread) && !this.DeclaresFunction(name):
        return this.RequiredValue(call, expected);
      case "ProcessBuilder" when this.TypeNamed(name) is null:
        throw Refuse(KotlinFrontend.Function, call, "java.lang.ProcessBuilder and Process are outside the imported subset: the host of the IR starts no processes");
      case "BigDecimal" when this.TypeNamed(name) is null:
        throw Refuse(KotlinFrontend.Function, call, "java.math.BigDecimal but as BigDecimal(d).setScale(n, RoundingMode.HALF_EVEN).toFloat() or toDouble() is outside the imported subset");
      case "exitProcess" when arguments.Count == 1 && call.Trailing is null && arguments[0] is not (KNamedArgument or KSpread):
        return this.ExitProcess(call, expected);
      case "synchronized" when arguments.Count == 1 && call.Trailing is { } block && arguments[0] is not (KNamedArgument or KSpread):
        return this.Synchronized(arguments[0], block);
      case "error" when arguments.Count == 1:
        return new IrThrowExpression(expected ?? IrType.Void, this.NewException(IrExceptionClass.InvalidOperationException, this.Text(this.Expression(arguments[0], null), arguments[0])));
    }

    if (this.JavaIoException(name, call) is { } io)
      return io;

    if (_exceptions.TryGetValue(name, out var exception) && arguments.Count <= 1)
      return arguments.Count == 0
        ? new IrNew(IrType.Object(exception), IrExceptionClass.Constructor(exception, 0), [])
        : this.NewException(exception, this.Text(this.Expression(arguments[0], IrType.String), arguments[0]));

    if (this.ArrayCall(name, call, expected) is { } array)
      return array;

    if (name is "List" or "MutableList" && arguments.Count == 1 && arguments[0] is not (KNamedArgument or KSpread) && call.Trailing is { } listInitializer && this.TypeNamed(name) is null) {
      var size = this.Coerce(this.Expression(arguments[0], IrType.I32), IrType.I32, arguments[0]);
      return this.FilledList(this.ElementWanted(call, expected, IrTypeKind.List) ?? this.InitializedType(listInitializer), size, listInitializer, call);
    }

    if (_arrayFactories.TryGetValue(name, out var element)) {
      var values = arguments.Select(argument => this.Coerce(this.Expression(argument, element), element, argument)).ToList();
      return new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(element), values);
    }

    if (name.EndsWith("Array", StringComparison.Ordinal) && Scalar(name[..^5]) is { IsNumeric: true } or { Kind: IrTypeKind.Bool } && arguments.Count == 1) {
      var arrayType = this.TypeOf(new KTypeRef(name, [], false) { At = call.At });
      var length = this.Coerce(this.Expression(arguments[0], IrType.I32), IrType.I32, arguments[0]);
      return call.Trailing is { } initializer ? this.Filled(arrayType, length, initializer) : new IrNewArray(arrayType, length);
    }

    if (this.Implicit(name, call) is { } through)
      return this.Method(through, call with { Callee = through }, expected);

    return this.LaterMethodCall(this._container, name, call) ?? throw Refuse(KotlinFrontend.Function, call, $"the function '{name}' is not declared");
  }

  /// <summary>
  /// A call of a function of the file: the overload whose parameters take the arguments, the missing
  /// trailing ones filled with their defaults; the arguments are evaluated in order.
  /// </summary>
  private IrExpr UserCall(string name, List<Signature> overloads, KCall call, IrExpr? receiver) {
    // A trailing lambda is an argument of any function of the program (#4297), its last parameter's (#4353).
    call = this.Folded(call);

    var candidates = overloads.Where(candidate => candidate.Parameters.Count >= Packed(candidate.Declaration.Parameters, call).Arguments.Count).ToList();
    // One candidate is the call: what does not fit it is refused for what it is.
    if (candidates is [var only] && this.Arguments(only, call, receiver, strict: true) is { } fitting)
      return this.Invoke(only, fitting.Receiver, fitting.Values, call);

    foreach (var signature in candidates)
      if (this.Probe(() => this.Arguments(signature, call, receiver)) is not null) {
        var arguments = this.Arguments(signature, call, receiver)!.Value;
        return this.Invoke(signature, arguments.Receiver, arguments.Values, call);
      }

    throw Refuse(KotlinFrontend.Function, call, $"no function '{name}' takes these {call.Arguments.Count} arguments");
  }

  /// <summary>Whether one of the overloads takes the arguments of a call, which are lowered to find out and forgotten.</summary>
  private bool Takes(List<Signature> overloads, KCall call, IrExpr? receiver) {
    call = this.Folded(call);
    return overloads.Any(candidate => candidate.Parameters.Count >= Packed(candidate.Declaration.Parameters, call).Arguments.Count
      && this.Probe(() => this.Arguments(candidate, call, receiver)) is not null);
  }

  /// <summary>
  /// The arguments of a call of a signature in the order of its parameters, and the receiver to call
  /// it on; <see langword="null"/> where they do not fit it. The arguments are evaluated in the order
  /// they stand in, as Kotlin does: where named ones stand out of the order of the parameters, or a
  /// default reads another parameter, each into a temporary first. A default is lowered where its
  /// function is declared, its parameters and receiver bound to the call's.
  /// </summary>
  private (List<IrExpr> Values, IrExpr? Receiver)? Arguments(Signature signature, KCall call, IrExpr? receiver, bool strict = false) {
    var parameters = signature.Declaration.Parameters;
    if (call.Arguments is [.., KLambda last] && this._trailing.Contains(last))
      call = call with { Arguments = Trailed(parameters, call.Arguments.Take(call.Arguments.Count - 1).ToList(), last) };

    call = Packed(parameters, call);
    var given = new KExpression?[signature.Parameters.Count];
    var order = new List<int>();
    for (var position = 0; position < call.Arguments.Count; ++position) {
      var argument = call.Arguments[position];
      var index = position;
      if (argument is KNamedArgument named) {
        index = Enumerable.Range(0, parameters.Count).FirstOrDefault(candidate => parameters[candidate].Name == named.Name, -1);
        if (index < 0)
          return strict ? throw Refuse(KotlinFrontend.Function, named, $"'{signature.Name}' has no parameter '{named.Name}'") : null;

        if (given[index] is not null)
          throw Refuse(KotlinFrontend.Function, named, $"the argument '{named.Name}' is given twice");

        argument = named.Value;
      } else if (order.Where((target, at) => target != at).Any()) {
        throw Refuse(KotlinFrontend.Function, argument, "a positional argument after a named one out of its place");
      }

      // A lambda passed for a function type with a receiver sees the receiver as this.
      given[index] = index < parameters.Count && parameters[index].Type is { IsFunction: true, Receiver: not null } && argument is KLambda received
        ? received with { WithReceiver = true } : argument;
      order.Add(index);
    }

    for (var index = 0; index < given.Length; ++index)
      if (given[index] is null && signature.Defaults[index] is null)
        return null;

    var defaults = Enumerable.Range(0, given.Length).Where(index => given[index] is null).ToList();
    var readers = defaults.Any(index => KotlinAstWalker.Descendants(signature.Defaults[index]!).Any(pair => pair.Node is KName or KCall) || signature.Defaults[index] is KName or KCall);
    var temporaries = readers || order.Where((target, at) => target != at).Any();
    try {
      if (temporaries && receiver is not null)
        receiver = this.Once(receiver, "receiver");

      var values = new IrExpr?[given.Length];
      foreach (var index in order) {
        var value = this.Coerce(this.Expression(given[index]!, signature.Parameters[index]), signature.Parameters[index], given[index]!);
        values[index] = temporaries ? this.Once(value, parameters[index].Name) : value;
      }

      // A default a later one reads is computed once, and so before it is what stands before it (#4303).
      var read = defaults.LastOrDefault(index => defaults.Any(before => before < index && ReadBy(signature.Defaults[index]!).Contains(parameters[before].Name)), -1);
      foreach (var index in defaults) {
        var front = this._pending.Count;
        var value = this.Default(signature, index, values, receiver);
        // The statements a default needs run after the defaults before it.
        if (this._pending.Count > front)
          foreach (var before in defaults.Where(before => before < index && values[before] is not (IrConst or IrLocalRef or IrConstRef or IrStrConst))) {
            var held = this.NewLocal(parameters[before].Name, values[before]!.Type);
            this._pending.Insert(front++, new IrDeclare(held, values[before]));
            values[before] = new IrLocalRef(held);
          }

        values[index] = index < read ? this.Once(value, parameters[index].Name) : value;
      }

      return ([.. values.Select(value => value!)], receiver);
    } catch (KotlinRefusal) when (!strict) {
      return null;
    }
  }

  /// <summary>The trailing lambdas <see cref="Folded"/> made arguments, which <see cref="Arguments"/> binds to the last parameter.</summary>
  private readonly HashSet<KExpression> _trailing = new(ReferenceEqualityComparer.Instance);

  /// <summary>A call with its trailing lambda as its last argument, noted as trailing for <see cref="Arguments"/> (#4353).</summary>
  private KCall Folded(KCall call) {
    if (call.Trailing is not { } trailing)
      return call;

    this._trailing.Add(trailing);
    return call with { Arguments = [.. call.Arguments, trailing], Trailing = null };
  }

  /// <summary>
  /// The arguments of a call with a trailing lambda, which Kotlin binds to the last parameter (#4353): after the others as
  /// they stand, named for the last parameter where they leave out a parameter before it - a default, or a <c>vararg</c>,
  /// which would gather it - so that the parameters between take their defaults.
  /// </summary>
  private static List<KExpression> Trailed(IReadOnlyList<KParameter> parameters, IReadOnlyList<KExpression> others, KExpression trailing) {
    var positional = others.Count(argument => argument is not KNamedArgument);
    var skips = parameters.Count > 0 && (positional < parameters.Count - 1 || parameters.Take(parameters.Count - 1).Any(parameter => parameter.Vararg));
    return skips && !others.Any(argument => argument is KNamedArgument named && named.Name == parameters[^1].Name)
      ? [.. others, new KNamedArgument(parameters[^1].Name, trailing) { At = trailing.At }]
      : [.. others, trailing];
  }

  /// <summary>
  /// A call of a function with a <c>vararg</c> parameter, its arguments for it gathered into one: the
  /// positional ones from its place on, or the one named after it; none is an empty array, never the
  /// default. The parameters after it take named arguments only, as in Kotlin.
  /// </summary>
  private static KCall Packed(IReadOnlyList<KParameter> parameters, KCall call) {
    var at = Enumerable.Range(0, parameters.Count).FirstOrDefault(index => parameters[index].Vararg, -1);
    if (at < 0)
      return call;

    var name = parameters[at].Name;
    if (call.Arguments.OfType<KNamedArgument>().FirstOrDefault(argument => argument.Name == name) is { } named)
      return call with { Arguments = [.. call.Arguments.Select(argument => ReferenceEquals(argument, named) ? new KNamedArgument(name, new KVarargs([named.Value]) { At = named.At }) { At = named.At } : argument)] };

    // Named, the gathered arguments stand where the first of them stood, so they are evaluated there.
    var positional = call.Arguments.TakeWhile(argument => argument is not KNamedArgument).ToList();
    var gathered = new KNamedArgument(name, new KVarargs([.. positional.Skip(at)]) { At = call.At }) { At = call.At };
    return call with { Arguments = [.. positional.Take(at), gathered, .. call.Arguments.Skip(positional.Count)] };
  }

  /// <summary>The type of a parameter of a function: a <c>vararg</c> one the array of its elements, which the IR has of scalars, strings and arrays of scalars (#4322).</summary>
  private IrType ParameterType(KParameter parameter) {
    var type = this.TypeOf(parameter.Type!);
    return parameter.Vararg && type.Element is not ({ IsNumeric: true } or { Kind: IrTypeKind.Bool } or { IsString: true } or { IsArray: true, Element: { IsNumeric: true } or { Kind: IrTypeKind.Bool } })
      ? throw Refuse(KotlinFrontend.Type, parameter, $"a vararg parameter of {this.Spelled(type.Element!)} elements is outside the imported subset")
      : type;
  }

  /// <summary>
  /// The array of a <c>vararg</c> parameter: its single values, and the elements of each spread
  /// array, in the order they stand; every part is evaluated, in order, before the array is filled.
  /// A spread copies, so the callee never writes the caller's array.
  /// </summary>
  private IrExpr Varargs(KVarargs varargs, IrType? expected) {
    if (expected is not { IsArray: true } type)
      throw Refuse(KotlinFrontend.Function, varargs, "the arguments of a vararg parameter whose type is not known");

    var element = type.Element!;
    if (varargs.Parts.All(part => part is not KSpread))
      return new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, [.. varargs.Parts.Select(part => this.Coerce(this.Expression(part, element), element, part))]);

    // A spread of arrayOf(…) alone is that new array, which nothing else holds: the copy Kotlin passes is the same (#4322).
    if (varargs.Parts is [KSpread { Value: KCall { Callee: KName { Name: "arrayOf" }, Trailing: null } made }] && element.IsArray && this.Scope.FindFunction("arrayOf") is null && !this._functions.ContainsKey("arrayOf")) {
      var array = this.Value(this.Expression(made, type));
      return array.Type == type ? array : throw Refuse(KotlinFrontend.Function, varargs.Parts[0], $"a spread of {this.An(array)} into a vararg of {this.Spelled(type)}");
    }

    // The IR makes an array of strings or of arrays only with its elements: they are gathered into a list (#4373).
    if (element.IsString || element.IsArray)
      return this.Gathered(varargs, type);

    var parts = new List<(IrExpr Value, bool Spread)>();
    foreach (var part in varargs.Parts)
      parts.Add(part is KSpread spread ? (this.Copy(this.Spread(spread, type), "spread"), true) : (this.Copy(this.Coerce(this.Expression(part, element), element, part), "part"), false));

    // An array of numbers or truth values is made at its length and filled.
    IrExpr length = new IrConst(IrType.I32, parts.Count(part => !part.Spread));
    foreach (var (value, _) in parts.Where(part => part.Spread))
      length = new IrBinary(IrBinaryOp.Add, length, new IrArrayLength(value));

    var result = this.NewLocal("varargs", type);
    var at = this.NewLocal("position", IrType.I32);
    this._pending.Add(new IrDeclare(result, new IrNewArray(type, length)));
    this._pending.Add(new IrDeclare(at, new IrConst(IrType.I32, 0)));
    IrStmt Step() => new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), new IrConst(IrType.I32, 1)));
    foreach (var (value, spread) in parts) {
      if (!spread) {
        this._pending.Add(new IrStore(new IrLocalRef(result), new IrLocalRef(at), value));
        this._pending.Add(Step());
        continue;
      }

      var index = this.NewLocal("index", IrType.I32);
      this._pending.Add(new IrDeclare(index, new IrConst(IrType.I32, 0)));
      this._pending.Add(new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrArrayLength(value)),
        new IrBlock([new IrStore(new IrLocalRef(result), new IrLocalRef(at), new IrArrayLoad(value, new IrLocalRef(index))), Step()]),
        new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 1)))])));
    }

    return new IrLocalRef(result);
  }

  /// <summary>The array a spread gives a <c>vararg</c> parameter, of the parameter's type.</summary>
  private IrExpr Spread(KSpread spread, IrType type) {
    var array = this.Value(this.Expression(spread.Value, type));
    return array.Type == type ? array : throw Refuse(KotlinFrontend.Function, spread, $"a spread of {this.An(array)} into a vararg of {this.Spelled(type)}");
  }

  /// <summary>
  /// The array of a <c>vararg</c> of strings or of arrays with a spread among its parts (#4373): each single value and
  /// each element of a spread array added in order to a list, which is copied into the array.
  /// </summary>
  /// <remarks>
  /// A spread's elements are read before the next part is evaluated, as the JVM's <c>SpreadBuilder</c> reads them: a later
  /// part that writes the array does not change them. An array of numbers it reads once every part is evaluated.
  /// </remarks>
  private IrExpr Gathered(KVarargs varargs, IrType type) {
    var element = type.Element!;
    var list = this.NewLocal("gathered", IrType.List(element));
    this._pending.Add(new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])));
    IrStmt Add(IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), value]));
    foreach (var part in varargs.Parts) {
      if (part is not KSpread spread) {
        var value = this.Coerce(this.Expression(part, element), element, part);
        this._pending.Add(Add(value));
        continue;
      }

      var array = this.Copy(this.Spread(spread, type), "spread");
      var index = this.NewLocal("index", IrType.I32);
      this._pending.Add(new IrDeclare(index, new IrConst(IrType.I32, 0)));
      this._pending.Add(new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrArrayLength(array)),
        new IrBlock([Add(new IrArrayLoad(array, new IrLocalRef(index)))]),
        new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 1)))])));
    }

    return this.Copy(new IrCollection(IrCollectionOp.ListCopyToArray, type, [new IrLocalRef(list)]), "varargs");
  }

  /// <summary>
  /// A default of a parameter, lowered in the scope of its function: the parameters before it are the call's values,
  /// <c>this</c> its receiver, whose members an extension's sees without it; <paramref name="dispatch"/> is the instance
  /// of the class an extension of a class is called on, by default the one the call's body has (#4301).
  /// </summary>
  private IrExpr Default(Signature signature, int index, IrExpr?[] values, IrExpr? receiver, IrLocal? dispatch = null) {
    var (container, self, scope, extending, extended, around) = (this._container, this._this, this._scope, this._extending, this._extended, this._dispatch);
    var before = this._pending.Count;
    this._dispatch = signature.Dispatch is null ? null : dispatch ?? this.Bound(this.Dispatching(signature.Dispatch)!, "dispatch");
    this._container = signature.Owner;
    // A constant is the receiver as it is: 5.f(), whose default reads it (#4301).
    this._this = receiver is IrLocalRef or IrConst or IrConstRef or IrStrConst ? this.Bound(receiver, "receiver") : null;
    this._extending = signature.Kind == Callable.Extension;
    this._extended = this._extending ? this.ContainerOf(signature.Receiver!) : null;
    this._scope = new Names(null);
    var bound = this._pending.Skip(before).OfType<IrDeclare>().ToList();
    try {
      var initial = signature.Defaults[index]!;
      var read = ReadBy(initial);
      for (var earlier = 0; earlier < index; ++earlier)
        if (read.Contains(signature.Declaration.Parameters[earlier].Name))
          this.Scope.Add(signature.Declaration.Parameters[earlier].Name, new Variable(this.Bound(values[earlier]!, signature.Declaration.Parameters[earlier].Name), false));

      var value = this.Coerce(this.Expression(initial, signature.Parameters[index]), signature.Parameters[index], initial);
      // A receiver bound for a default that does not read it is no variable of the caller.
      foreach (var declare in bound.Where(declare => !this._pending.Skip(before).SelectMany(IrTree.Nodes).Concat(IrTree.Nodes(value)).OfType<IrLocalRef>().Any(reference => ReferenceEquals(reference.Local, declare.Local)))) {
        this._pending.Remove(declare);
        this._locals.Remove(declare.Local);
      }

      return value;
    } finally {
      (this._container, this._this, this._scope, this._extending, this._extended, this._dispatch) = (container, self, scope, extending, extended, around);
    }
  }

  /// <summary>The names a default reads.</summary>
  private static HashSet<string> ReadBy(KExpression initial)
    => KotlinAstWalker.Descendants(initial).Select(pair => pair.Node).Prepend(initial).OfType<KName>().Select(name => name.Name).ToHashSet(StringComparer.Ordinal);

  /// <summary>The local a value is: a variable as it is, any other value in a temporary.</summary>
  private IrLocal Bound(IrExpr value, string name) {
    if (value is IrLocalRef { Local: var local })
      return local;

    var temporary = this.NewLocal(name, value.Type);
    this._pending.Add(new IrDeclare(temporary, value));
    return temporary;
  }

  /// <summary>
  /// <c>maxOf(a, b, c, …)</c> and <c>minOf</c> of three or more numbers (#2694): every value
  /// evaluated in its order, all of one type - that of the first that is no integer literal, the
  /// literals converted to it - and the extreme of the first and the extreme of the rest, as
  /// <c>kotlin.comparisons</c> computes it: a NaN wins, and <c>-0.0</c> is below <c>0.0</c>.
  /// </summary>
  private IrExpr Extremes(string name, IReadOnlyList<KExpression> arguments, KCall call, IrType? expected) {
    var typed = arguments.FirstOrDefault(argument => argument is not KInteger);
    var type = typed is not null ? this.Probe(() => this.Value(this.Expression(typed, expected))).Type
      : this.Probe(() => this.Value(this.Expression(arguments.FirstOrDefault(argument => argument is KInteger { Long: true } or KInteger { Unsigned: true }) ?? arguments[0], null))).Type;
    if (!type.IsNumeric || this.Probe(() => arguments.Any(argument => this.IsChar(this.Value(this.Expression(argument, type))))))
      throw Refuse(KotlinFrontend.Scalar, call, $"{name} of {this.An(type)}");

    var values = arguments.Select(argument => this.Once(this.Coerce(this.Value(this.Expression(argument, type)), type, argument), "value")).ToList();
    var op = name == "minOf" ? IrIntrinsicOp.Min : IrIntrinsicOp.Max;
    var result = values[^1];
    for (var index = values.Count - 2; index >= 0; --index)
      result = Extreme(op, values[index], result);
    return result;
  }

  /// <summary>
  /// The smaller or larger of two values of one type: of 8 or 16 bits computed on 32, which the IR's
  /// operation takes, and converted back, which changes nothing.
  /// </summary>
  private static IrExpr Extreme(IrIntrinsicOp op, IrExpr left, IrExpr right) {
    var type = left.Type;
    if (type.IsFloat || type.IsWideInteger)
      return new IrIntrinsic(op, type, [left, right]);

    var wide = type.IsSigned ? IrType.I32 : IrType.U32;
    return new IrConvert(type, new IrIntrinsic(op, wide, [Widen(left, wide), Widen(right, wide)]));
  }

  /// <summary>A new exception of a class of the IR's library with a message.</summary>
  private IrExpr NewException(IrClassType type, string message) => this.NewException(type, new IrStrConst(message));

  private IrExpr NewException(IrClassType type, IrExpr message)
    => new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, 1), [message]);

  #region Members

  /// <summary>The conversions of the number types, <c>toInt()</c> and its siblings, by name.</summary>
  private static readonly Dictionary<string, IrType> _conversions = new(StringComparer.Ordinal) {
    ["toByte"] = IrType.I8, ["toShort"] = IrType.I16, ["toInt"] = IrType.I32, ["toLong"] = IrType.I64,
    ["toUByte"] = IrType.U8, ["toUShort"] = IrType.U16, ["toUInt"] = IrType.U32, ["toULong"] = IrType.U64,
    ["toFloat"] = IrType.F32, ["toDouble"] = IrType.F64, ["toChar"] = IrType.U16
  };

  /// <summary>A call of a member: a conversion, a bit function, a function of a string or an array.</summary>
  private IrExpr Method(KMember member, KCall call, IrType? expected) {
    this.NoteReadView(member);
    if (this.IsStringFormat(member))
      return this.StringFormat(call);

    // A method of the receiver's class or an extension of the program comes before the library's function of its name (#4493).
    var declared = this.CallsDeclared(member, call);
    if (!declared && this.GeneratedSequence(member, call) is { } sequence)
      return sequence;

    if (!declared && this.ResultLambdaCall(member, call, expected) is { } folded)
      return folded;

    if (!declared && this.HigherOrder(member, call, expected) is { } inlined)
      return inlined;

    if (member.Safe)
      return this.Safe(member.Receiver, receiver => this.Moved(call, call with { Callee = member with { Receiver = receiver, Safe = false } }), expected);

    if (!declared && this.ComparedElements(member, call) is { } compared)
      return compared;

    var arguments = call.Arguments;
    if (member.Receiver is KName { Name: "Double" or "Float" } owner && this.Scope.Find(owner.Name) is null && member.Name == "fromBits" && arguments.Count == 1) {
      var floating = owner.Name == "Double" ? IrType.F64 : IrType.F32;
      var integer = floating == IrType.F64 ? IrType.I64 : IrType.I32;
      return new IrIntrinsic(IrIntrinsicOp.BitsFloat, floating, [this.Coerce(this.Expression(arguments[0], integer), integer, arguments[0])]);
    }

    if (member.Receiver is KSuper super)
      return this.SuperCall(super, member, call);

    if (this.JavaXmlStaticCall(member, call) is { } factory)
      return factory;

    if (this.StaticMemberCall(member, call) is { } staticCall)
      return staticCall;

    var raw = this.Expression(member.Receiver, null);
    // An extension of a nullable type takes the value as it is: fun String?.orBlank().
    if (raw.Type.IsOptional && this.ExtensionCall(raw, member, call) is { } nullableCall)
      return nullableCall;

    if (raw.Type is { IsOptional: true, Underlying.IsString: true } && member.Name == "orEmpty" && arguments.Count == 0)
      return this.OrEmpty(raw);

    if (raw.Type is { IsOptional: true, Underlying: { IsArray: true } or { IsCollection: true } } && member.Name == "orEmpty" && arguments.Count == 0)
      return this.OrEmptyOf(raw);

    if (raw.Type is { IsOptional: true, Underlying.IsString: true } && member.Name is "isNullOrEmpty" or "isNullOrBlank" && arguments.Count == 0) {
      var text = this.Once(raw, "text");
      var unwrapped = new IrUnwrap(text) { IsTested = true };
      return new IrBinary(IrBinaryOp.LogicalOr, new IrIsNone(text), this.StringMember(member.Name == "isNullOrEmpty" ? "isEmpty" : "isBlank", unwrapped, [], call)!);
    }

    // toString() of a character, a number, a boolean or a string is its text in a template; of a nullable one, null where it holds none.
    if (member.Name == "toString" && arguments.Count == 0 && call.Trailing is null && (raw.Type.IsOptional ? raw.Type.Underlying! : raw.Type) is { } primitive
        && (primitive.IsNumeric || primitive.IsString || primitive == IrType.Bool || raw.Type.IsOptional && !this.SurelyHolds(member.Receiver, raw)))
      return this.Text(raw, member);

    // hashCode() and contentHashCode() are functions of Any? and of DoubleArray?: 0 for null (#3514).
    if (!member.Safe && arguments.Count == 0 && call.Trailing is null && raw.Type is { IsOptional: true, Underlying: { } hashed }
        && (member.Name == "hashCode" && (hashed.IsFloat || hashed.IsString) || member.Name == "contentHashCode" && hashed is { IsArray: true, Element.IsFloat: true }))
      return new IrCall(this.NullableHash(member.Name, raw.Type), IrType.I32, [raw]);

    var receiver = this.Narrow(member.Receiver, this.Value(raw), member.Name);
    if (this.ResultValue(receiver.Type) is not null)
      return this.ResultCall(receiver, member, call, expected);

    if (member.Name == "invoke" && SignatureOf(receiver.Type) is not null)
      return this.Invoke(receiver, call);

    if (this.ComparatorMember(receiver, member, call) is { } comparing)
      return comparing;
    if (this.JavaXmlCall(receiver, member, call) is { } xml)
      return xml;

    // compareTo of an enum's entries is the library's, final in every enum class.
    var comparesPrimitives = member.Name == "compareTo" && arguments.Count == 1 && call.Trailing is null;
    if (comparesPrimitives && receiver.Type.IsEnum)
      return this.PrimitiveCompared(receiver, arguments[0], member, call);

    if (this.InstanceMemberCall(receiver, member, call) is { } methodCall)
      return methodCall;

    if (this.ExtensionCall(receiver, member, call) is { } extensionCall)
      return extensionCall;

    var type = receiver.Type;
    if (comparesPrimitives && (type.IsNumeric || type == IrType.Bool))
      return this.PrimitiveCompared(receiver, arguments[0], member, call);

    if (type.IsString && this.StringNumber(member.Name, receiver, arguments) is { } number)
      return number;

    if (_conversions.TryGetValue(member.Name, out var target) && arguments.Count == 0)
      return this.Conversion(receiver, target, member, member.Name == "toChar");

    if (this.IsChar(receiver) && this.CharFunction(member.Name, receiver, call) is { } ofChar)
      return ofChar;

    if (type.IsInteger && !this.IsChar(receiver))
      return this.IntegerMethod(member.Name, receiver, arguments, call);

    if (type.IsFloat)
      return member.Name switch {
        "isNaN" when arguments.Count == 0 => new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [receiver]),
        "isInfinite" when arguments.Count == 0 => new IrIntrinsic(IrIntrinsicOp.IsInfinity, IrType.Bool, [receiver]),
        "isFinite" when arguments.Count == 0 => new IrIntrinsic(IrIntrinsicOp.IsFinite, IrType.Bool, [receiver]),
        "toRawBits" when arguments.Count == 0 => new IrIntrinsic(IrIntrinsicOp.FloatBits, type == IrType.F64 ? IrType.I64 : IrType.I32, [receiver]),
        "toBits" when arguments.Count == 0 => this.CanonicalBits(receiver),
        "hashCode" when arguments.Count == 0 => this.FloatHash(receiver),
        _ => this.FloatMethod(member.Name, receiver, arguments, call)
      };

    if (type.IsString)
      return this.StringMethod(member.Name, receiver, arguments, call);

    if (type.IsArray)
      return this.ArrayMethod(member.Name, receiver, call);

    if (type.IsCollection)
      return this.CollectionMethod(member.Name, receiver, arguments, call);

    throw Refuse(KotlinFrontend.Function, call, $"the member '{member.Name}' of {this.An(type)} is outside the imported subset");
  }

  // java.lang.Math multiplies by DEGREES_TO_RADIANS or RADIANS_TO_DEGREES (#4366), which rounds unlike
  // a division by 180 followed by a product with PI; both constants are copied from the JDK.
  private IrExpr Angle(bool radians, KExpression argument) {
    var value = this.Value(this.Expression(argument, null));
    if (value.Type != IrType.F64)
      throw Refuse(KotlinFrontend.Scalar, argument, $"{(radians ? "toRadians" : "toDegrees")} of {this.An(value)}: java.lang.Math takes a Double");

    return new IrBinary(IrBinaryOp.Multiply, value, Real(radians ? 0.017453292519943295 : 57.29577951308232));
  }

  /// <summary>
  /// The quotient rounded towards negative infinity (<c>Math.floorDiv</c>, <c>floorDiv</c>) or the
  /// remainder with the sign of the divisor (<c>Math.floorMod</c>, <c>mod</c>) of two signed integers,
  /// through a function of the module: the smallest value divided by -1 wraps, a zero divisor throws
  /// <c>ArithmeticException</c>. The quotient has the type of the operands' arithmetic, the remainder
  /// the divisor's, as Kotlin's <c>Long.mod(Int)</c> is an <c>Int</c>.
  /// </summary>
  private IrExpr Floored(bool divide, IrExpr dividend, IrExpr divisor, KNode at) {
    var type = Arithmetic(dividend.Type, divisor.Type) is { IsSigned: true, IsInteger: true } arithmetic && !this.IsChar(dividend) && !this.IsChar(divisor) ? arithmetic
      : throw Refuse(KotlinFrontend.Scalar, at, $"{(divide ? "floorDiv" : "mod")} of {this.An(dividend)} by {this.An(divisor)}: Kotlin floors Int and Long");
    var name = $"kotlin_floor{(divide ? "Div" : "Mod")}_{type}";
    if (!this._helpers.ContainsKey(name)) {
      var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
      var result = new IrLocal(divide ? "quotient" : "remainder", type);
      IrExpr zero = new IrConst(type, 0);
      IrExpr SignsDiffer(IrExpr value) => new IrBinary(IrBinaryOp.Less, new IrBinary(IrBinaryOp.Xor, value, new IrLocalRef(b)), zero);
      var body = new List<IrStmt> {
        new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(b), new IrConst(type, -1)),
          new IrBlock([new IrReturn(divide ? new IrUnary(IrUnaryOp.Negate, new IrLocalRef(a)) : zero)]), null),
        new IrDeclare(result, new IrBinary(divide ? IrBinaryOp.Divide : IrBinaryOp.Remainder, new IrLocalRef(a), new IrLocalRef(b))),
        divide
          ? new IrIf(new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.NotEqual, new IrBinary(IrBinaryOp.Remainder, new IrLocalRef(a), new IrLocalRef(b)), zero), SignsDiffer(new IrLocalRef(a))),
            new IrBlock([new IrAssign(result, new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(result), new IrConst(type, 1)))]), null)
          : new IrIf(new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(result), zero), SignsDiffer(new IrLocalRef(result))),
            new IrBlock([new IrAssign(result, new IrBinary(IrBinaryOp.Add, new IrLocalRef(result), new IrLocalRef(b)))]), null),
        new IrReturn(new IrLocalRef(result))
      };
      this._irNames.Add(name);
      this._helpers[name] = new IrFunction(name, false, type, [a, b], [result], new IrBlock(body));
    }

    IrExpr value = new IrCall(name, type, [Widen(dividend, type), Widen(divisor, type)]);
    return !divide && divisor.Type != type ? new IrConvert(divisor.Type, value) : value;
  }

  /// <summary>
  /// A conversion with Kotlin's meaning: between integers the value modulo 2^width of the target, from
  /// a floating-point number to <c>Int</c>, <c>Long</c>, <c>UInt</c> and <c>ULong</c> truncated and
  /// saturated with a NaN as 0, to <c>Byte</c> and <c>Short</c> through <c>Int</c>, which wraps after
  /// it saturated; a <c>Char</c> is its code unit.
  /// </summary>
  private IrExpr Conversion(IrExpr value, IrType target, KNode at, bool isChar) {
    IrExpr converted;
    if (value.Type.IsFloat && target.IsInteger) {
      converted = target.Bits >= 32
        ? new IrConvert(target, value, IrConversion.Saturate)
        : new IrConvert(target, new IrConvert(target.IsSigned ? IrType.I32 : IrType.U32, value, IrConversion.Saturate));
    } else if (value.Type == target) {
      converted = value;
    } else if (value.Type.IsNumeric && target.IsNumeric) {
      converted = value is IrConst constant && target.IsInteger && constant.Type.IsInteger
        ? new IrConst(target, IrOperators.Wrap(target, constant.Value))
        : new IrConvert(target, value);
    } else {
      throw Refuse(KotlinFrontend.Scalar, at, $"the conversion of {this.An(value)} to {this.Spelled(target)}");
    }

    return isChar ? this.Char(converted) : converted;
  }

  /// <summary>The bit functions of the integer types, which Kotlin has as members: <c>inv</c>, the counts, the rotations, the named forms of the shifts and logic.</summary>
  private IrExpr IntegerMethod(string name, IrExpr receiver, IReadOnlyList<KExpression> arguments, KCall call) {
    var type = receiver.Type;
    IrExpr Argument(IrType argumentType) => this.Coerce(this.Expression(arguments[0], argumentType), argumentType, arguments[0]);
    switch (name) {
      case "inv" when arguments.Count == 0 && type.IsWideInteger:
        return new IrUnary(IrUnaryOp.BitNot, receiver);
      case "inv" when arguments.Count == 0 && !type.IsSigned:
        return new IrConvert(type, new IrUnary(IrUnaryOp.BitNot, Widen(receiver, IrType.U32)));
      case "countOneBits" when arguments.Count == 0 && type.IsWideInteger:
        return new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [receiver]);
      case "countLeadingZeroBits" when arguments.Count == 0 && type.IsWideInteger:
        return new IrIntrinsic(IrIntrinsicOp.LeadingZeroCount, IrType.I32, [receiver]);
      case "countTrailingZeroBits" when arguments.Count == 0 && type.IsWideInteger:
        return new IrIntrinsic(IrIntrinsicOp.TrailingZeroCount, IrType.I32, [receiver]);
      case "rotateLeft" or "rotateRight" when arguments.Count == 1 && type.IsWideInteger:
        return new IrIntrinsic(name == "rotateLeft" ? IrIntrinsicOp.RotateLeft : IrIntrinsicOp.RotateRight, type, [receiver, Argument(IrType.I32)]);
      case "shl" or "shr" or "ushr" or "and" or "or" or "xor" when arguments.Count == 1:
        return this.Operator(receiver, name, this.Expression(arguments[0], name.StartsWith("sh", StringComparison.Ordinal) || name == "ushr" ? IrType.I32 : type), call);
      case "coerceIn" when arguments.Count == 2: {
        var value = this.Once(receiver, "value");
        var low = this.Once(Argument(type), "low");
        var high = this.Once(this.Coerce(this.Expression(arguments[1], type), type, arguments[1]), "high");
        return this.EmptyRangeCheck(low, high, Extreme(IrIntrinsicOp.Max, Extreme(IrIntrinsicOp.Min, value, high), low), call);
      }
      case "coerceIn" when arguments.Count == 1:
        return this.CoerceInRange(receiver, arguments[0], call);
      case "floorDiv" or "mod" when arguments.Count == 1 && type.IsSigned:
        return this.Floored(name == "floorDiv", receiver, this.Value(this.Expression(arguments[0], null)), call);
      case "coerceAtLeast" when arguments.Count == 1:
        return Extreme(IrIntrinsicOp.Max, receiver, Argument(type));
      case "coerceAtMost" when arguments.Count == 1:
        return Extreme(IrIntrinsicOp.Min, receiver, Argument(type));
      case "toString" when arguments.Count == 1 && type.IsSigned:
        return new IrCall(this.RadixText(), IrType.String, [Widen(receiver, IrType.I64), Argument(IrType.I32)]);
      default:
        throw Refuse(KotlinFrontend.Scalar, call, $"the member '{name}' of {this.An(type)} is outside the imported subset");
    }
  }

  /// <summary>
  /// <c>hashCode()</c> of a <c>Float</c> or a <c>Double</c> as the JVM computes it (#3514): <c>floatToIntBits</c>, and of a
  /// <c>Double</c> the bits of <c>doubleToLongBits</c> folded, <c>bits xor (bits ushr 32)</c> - every NaN the canonical one.
  /// A function of the module each, so that the operands before the call are read before the receiver.
  /// </summary>
  private IrExpr FloatHash(IrExpr receiver)
    => new IrCall(receiver.Type == IrType.F32 ? this.SingleHash() : this.DoubleHash(), IrType.I32, [receiver]);

  /// <summary>The function of <c>hashCode()</c> or <c>contentHashCode()</c> of a nullable value: 0 for null, else the value's hash.</summary>
  private string NullableHash(string name, IrType type) => this.Helper($"{name} {type.Underlying} or null", IrType.I32, [new IrLocal("value", type)], parameters => {
    var value = new IrLocalRef(parameters[0]);
    var present = new IrUnwrap(value) { IsTested = true };
    var hash = type.Underlying! switch {
      { IsArray: true } array => new IrCall(this.ArrayContentHash(array), IrType.I32, [present]),
      { IsString: true } => new IrCall(this.StringHash(), IrType.I32, [present]),
      _ => this.FloatHash(present)
    };
    return [new IrReturn(new IrConditional(new IrIsNone(value), Integer(0), hash))];
  });

  /// <summary>The function of <c>Float.hashCode()</c>: the canonical bits.</summary>
  private string SingleHash() => this.Helper("hashCode f32", IrType.I32, [new IrLocal("value", IrType.F32)], parameters => {
    var value = new IrLocalRef(parameters[0]);
    return [
      new IrReturn(new IrConditional(new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [value]),
        new IrConst(IrType.I32, JavaFloatNaN), new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I32, [value])))
    ];
  });

  /// <summary>The function of <c>Double.hashCode()</c>: the canonical bits, their two halves combined by xor.</summary>
  private string DoubleHash() => this.Helper("hashCode f64", IrType.I32, [new IrLocal("value", IrType.F64)], parameters => {
    var bits = new IrLocal("bits", IrType.I64);
    var value = new IrLocalRef(parameters[0]);
    return [
      new IrDeclare(bits, new IrConditional(new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [value]),
        new IrConst(IrType.I64, JavaDoubleNaN), new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I64, [value]))),
      new IrReturn(new IrConvert(IrType.I32, new IrBinary(IrBinaryOp.Xor, new IrLocalRef(bits),
        new IrBinary(IrBinaryOp.ShiftRightLogical, new IrLocalRef(bits), new IrConst(IrType.I32, 32))), IrConversion.Wrap))
    ];
  });

  /// <summary>The bits of Java's NaN of a <c>Float</c>, <c>Float.NaN</c>: the canonical quiet NaN with the sign clear.</summary>
  private const long JavaFloatNaN = 0x7FC00000L;

  /// <summary>The bits of Java's NaN of a <c>Double</c>, <c>Double.NaN</c>.</summary>
  private const long JavaDoubleNaN = 0x7FF8000000000000L;

  /// <summary>
  /// <c>toBits()</c> of a <c>Float</c> or a <c>Double</c>, Java's <c>floatToIntBits</c>: the raw bits,
  /// every NaN collapsed to Java's own (#2724).
  /// </summary>
  private IrExpr CanonicalBits(IrExpr receiver) {
    var value = this.Once(receiver, "value");
    var bits = value.Type == IrType.F64 ? IrType.I64 : IrType.I32;
    return new IrConditional(new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [value]),
      new IrConst(bits, bits == IrType.I64 ? JavaDoubleNaN : JavaFloatNaN), new IrIntrinsic(IrIntrinsicOp.FloatBits, bits, [value]));
  }

  /// <summary>
  /// <c>a.compareTo(b)</c> of numbers, characters, truth values and entries of one enum (#4839): -1, 0 or 1 in the type Kotlin's
  /// operators compare the two in, a NaN above every number and -0.0 below 0.0; of entries the difference of their ordinals. The receiver is read before the argument.
  /// </summary>
  private IrExpr PrimitiveCompared(IrExpr receiver, KExpression argument, KMember member, KCall call) {
    var before = this._pending.Count;
    var isChar = this.IsChar(receiver);
    var other = this.Value(this.Expression(argument, receiver.Type.IsEnum ? receiver.Type : null));
    // A variable the argument may change, or a value whose argument needed statements before it, is held first.
    var changes = KotlinAstWalker.Descendants(argument).Select(pair => pair.Node).Prepend(argument).Any(node => node is KCall or KIf or KWhen or KTry or KPrefix { Operator: "++" or "--" } or KPostfix { Operator: "++" or "--" });
    if (receiver is not IrConst && (this._pending.Count > before || receiver is IrLocalRef && !this.IsSettled(member.Receiver) && changes)) {
      var held = this.NewLocal("compared", receiver.Type);
      this._pending.Insert(before, new IrDeclare(held, receiver));
      receiver = Local(held);
    }

    if (!receiver.Type.IsNumeric || receiver.Type.IsEnum || isChar) {
      if (other.Type != receiver.Type || this.IsChar(other) != isChar)
        throw Refuse(KotlinFrontend.Scalar, argument, $"compareTo of {this.An(receiver)} with {this.An(other)}, which Kotlin does not have");

      return isChar ? new IrCall(this.ValuesCompared(IrType.I32, call), IrType.I32, [Widen(receiver, IrType.I32), Widen(other, IrType.I32)])
        : new IrCall(this.ValuesCompared(receiver.Type, call), IrType.I32, [receiver, other]);
    }

    if (!other.Type.IsNumeric || other.Type.IsEnum || this.IsChar(other))
      throw Refuse(KotlinFrontend.Scalar, argument, $"compareTo of {this.An(receiver)} with {this.An(other)}, which Kotlin does not have");

    var type = receiver.Type.IsFloat || other.Type.IsFloat ? receiver.Type == IrType.F64 || other.Type == IrType.F64 ? IrType.F64 : IrType.F32
      : receiver.Type.IsSigned != other.Type.IsSigned ? throw Refuse(KotlinFrontend.Scalar, argument, $"compareTo of {this.An(receiver)} with {this.An(other)}, which Kotlin does not have")
      : receiver.Type.Bits == 64 || other.Type.Bits == 64 ? receiver.Type.IsSigned ? IrType.I64 : IrType.U64
      : receiver.Type.IsSigned ? IrType.I32 : IrType.U32;
    return new IrCall(this.ValuesCompared(type, call), IrType.I32, [Widen(receiver, type), Widen(other, type)]);
  }

  /// <summary>
  /// The functions of a <c>Float</c> and a <c>Double</c> besides the tests and the bits: <c>pow</c> computed in
  /// <c>Double</c>, the rounding to <c>Int</c> and <c>Long</c> and the coercion into bounds, with the exceptions
  /// Kotlin throws.
  /// </summary>
  private IrExpr FloatMethod(string name, IrExpr receiver, IReadOnlyList<KExpression> arguments, KCall call) {
    var type = receiver.Type;
    IrExpr Argument(int index) => this.Coerce(this.Expression(arguments[index], type), type, arguments[index]);
    switch (name) {
      case "pow" when arguments.Count == 1: {
        var exponent = this.Expression(arguments[0], type);
        if (exponent.Type != IrType.I32)
          exponent = this.Coerce(exponent, type, arguments[0]);

        return InDouble(type, values => new IrIntrinsic(IrIntrinsicOp.Pow, IrType.F64, values), receiver, exponent);
      }
      case "roundToInt" or "roundToLong" when arguments.Count == 0: {
        // kotlin.math: NaN throws; any other value is Math.round, which ties towards positive infinity and saturates.
        var value = this.Once(receiver, "value");
        var target = name == "roundToInt" ? IrType.I32 : IrType.I64;
        var rounded = new IrConvert(target, new IrIntrinsic(IrIntrinsicOp.RoundHalfUp, type, [value]), IrConversion.Saturate);
        return new IrConditional(new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [value]),
          new IrThrowExpression(target, this.NewException(IrExceptionClass.ArgumentException, "Cannot round NaN value.")), rounded);
      }
      case "coerceIn" when arguments.Count == 2: {
        var value = this.Once(receiver, "value");
        var low = this.Once(Argument(0), "low");
        var high = this.Once(Argument(1), "high");
        return this.EmptyRangeCheck(low, high, new IrConditional(new IrBinary(IrBinaryOp.Less, value, low), low,
          new IrConditional(new IrBinary(IrBinaryOp.Greater, value, high), high, value)), call);
      }
      case "coerceAtLeast" or "coerceAtMost" when arguments.Count == 1: {
        var value = this.Once(receiver, "value");
        var bound = this.Once(Argument(0), "bound");
        return new IrConditional(new IrBinary(name == "coerceAtLeast" ? IrBinaryOp.Less : IrBinaryOp.Greater, value, bound), bound, value);
      }
      default:
        throw Refuse(KotlinFrontend.Scalar, call, $"the member '{name}' of {this.An(type)} is outside the imported subset");
    }
  }

  /// <summary>
  /// <c>x.coerceIn(range)</c> of an <c>Int</c> with an <c>IntRange</c> or a <c>Long</c> with a <c>LongRange</c> (#4381):
  /// the range's first where x is below it, its last where x is above it, else x; an empty range throws Kotlin's
  /// <c>IllegalArgumentException</c> naming it. The receiver is evaluated before the range, each once: a variable is
  /// copied where the range may change it, as <c>x.coerceIn(x++..9)</c> does.
  /// </summary>
  private IrExpr CoerceInRange(IrExpr receiver, KExpression at, KCall call) {
    var range = this.Value(this.Expression(at, null));
    if (this.ProgressionElement(range.Type) != receiver.Type)
      throw Refuse(KotlinFrontend.Scalar, at, $"coerceIn of {this.An(receiver)} with {this.An(range)} is outside the imported subset: an Int takes an IntRange, a Long a LongRange");

    var changed = receiver is IrLocalRef && call.Callee is KMember member && !this.IsSettled(member.Receiver) && !OnlyReads(at);
    var value = changed ? new IrLocalRef(this.Frozen(receiver, "value")) : this.Once(receiver, "value");
    var bounds = this.Once(range, "range");
    var container = this.ProgressionOf(range.Type, at);
    var (low, high) = (new IrFieldLoad(bounds, container.Fields[0]), new IrFieldLoad(bounds, container.Fields[1]));
    // The text of a range of step 1, which kotlinc admits here alone, is its ends with ".." between them.
    var message = Concat(Concat(Concat(Concat(new IrStrConst("Cannot coerce value to an empty range: "), this.Text(low, at)), new IrStrConst("..")), this.Text(high, at)), new IrStrConst("."));
    var coerced = new IrConditional(new IrBinary(IrBinaryOp.Less, value, low), low, new IrConditional(new IrBinary(IrBinaryOp.Greater, value, high), high, value));
    return new IrConditional(new IrBinary(IrBinaryOp.Greater, low, high),
      new IrThrowExpression(receiver.Type, this.NewException(IrExceptionClass.ArgumentException, message)), coerced);
  }

  /// <summary>Whether an expression is made of numbers, names, members and operators alone, which change no variable of the function.</summary>
  private static bool OnlyReads(KExpression expression) => expression switch {
    KInteger or KName => true,
    KMember member => OnlyReads(member.Receiver),
    KPrefix { Operator: "-" or "+" } prefix => OnlyReads(prefix.Operand),
    KBinary binary => OnlyReads(binary.Left) && OnlyReads(binary.Right),
    _ => false
  };

  /// <summary>
  /// The coercion of a value into bounds as Kotlin's <c>coerceIn</c> has it: a lower bound above the upper one throws
  /// an <c>IllegalArgumentException</c> whose message names both bounds as the library writes them (#2721); bounds
  /// that are constants in order need no test. The text of a floating-point bound is Java's, which the subset does
  /// not write, so the message of a <c>Float</c> or <c>Double</c> stops before the bounds.
  /// </summary>
  private IrExpr EmptyRangeCheck(IrExpr low, IrExpr high, IrExpr coerced, KNode at) {
    if (low is IrConst { Type.IsFloat: false } first && high is IrConst second && IrOperators.Number(first.Type, first.Value) <= IrOperators.Number(second.Type, second.Value))
      return coerced;

    const string Empty = "Cannot coerce value to an empty range";
    var message = low.Type.IsFloat ? new IrStrConst(Empty + ".")
      : Concat(Concat(Concat(Concat(new IrStrConst(Empty + ": maximum "), this.Text(high, at)), new IrStrConst(" is less than minimum ")), this.Text(low, at)), new IrStrConst("."));
    // The IR compares integers of 32 bits and more; a Byte or a Short is compared widened.
    var narrow = !low.Type.IsFloat && low.Type.Bits < 32;
    return new IrConditional(new IrBinary(IrBinaryOp.Greater, narrow ? Widen(low, IrType.I32) : low, narrow ? Widen(high, IrType.I32) : high),
      new IrThrowExpression(coerced.Type, this.NewException(IrExceptionClass.ArgumentException, message)), coerced);
  }

  /// <summary>The functions of a string the subset has.</summary>
  private IrExpr StringMethod(string name, IrExpr receiver, IReadOnlyList<KExpression> arguments, KCall call) {
    IrExpr Text(int index) => this.Expression(arguments[index], IrType.String) is { Type.IsString: true } text ? text
      : throw Refuse(KotlinFrontend.Memory, arguments[index], $"{name} of a string takes a string here");
    if (this.RegexOfString(name, receiver, arguments, call) is { } regex)
      return regex;

    switch (name) {
      case "startsWith" or "endsWith" when arguments.Count == 1 && this.Probe(() => this.Expression(arguments[0], null)) is { Type: var probed } && probed == IrType.U16: {
        var text = this.Once(receiver, "text");
        var unit = this.CharArgument(arguments[0], name);
        IrExpr at = name == "startsWith" ? Integer(0) : new IrBinary(IrBinaryOp.Subtract, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]), Integer(1));
        return new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.Greater, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]), Integer(0)),
          new IrBinary(IrBinaryOp.Equal, new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, at])), new IrConvert(IrType.I32, unit)));
      }
      case "contains" when arguments.Count == 1 && this.ProbedType(arguments[0]) == IrType.U16:
        return this.StringContains(receiver, this.CharArgument(arguments[0], name), call);
      case "equals" or "startsWith" or "endsWith" or "contains" when arguments.Count == 2:
        return this.Compared(name, receiver, arguments, call);
      case "startsWith" or "endsWith" or "contains" when arguments.Count == 1:
        return new IrIntrinsic(name switch { "startsWith" => IrIntrinsicOp.StrStartsWith, "endsWith" => IrIntrinsicOp.StrEndsWith, _ => IrIntrinsicOp.StrContains }, IrType.Bool, [receiver, Text(0)]);
      case "equals" when arguments.Count == 1:
        return new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [receiver, Text(0)]);
      case "compareTo" when arguments.Count == 1:
        return new IrCall(this.StringCompared(), IrType.I32, [receiver, Text(0)]);
      case "hashCode" when arguments.Count == 0:
        return new IrCall(this.StringHash(), IrType.I32, [receiver]);
      case "substring" when arguments.Count is 1 or 2: {
        var text = this.Once(receiver, "text");
        var start = this.Once(this.Coerce(this.Expression(arguments[0], IrType.I32), IrType.I32, arguments[0]), "start");
        IrExpr end = arguments.Count == 2
          ? this.Coerce(this.Expression(arguments[1], IrType.I32), IrType.I32, arguments[1])
          : new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]);
        return new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, start, new IrBinary(IrBinaryOp.Subtract, end, start)]);
      }
      case "toByteArray" when arguments.Count <= 1:
        return arguments.Count == 0 ? this.Encoded(receiver, Charset.Utf8) : this.EncodedIn(receiver, arguments[0]);
      case "format" when call.Trailing is null:
        // format(locale, args) is an overload of its own.
        return arguments.Count > 0 && this.IsAsciiLocale(arguments[0]) ? this.Formatted(receiver, [.. arguments.Skip(1)], true, call) : this.Formatted(receiver, arguments, false, call);
      case "encodeToByteArray" when arguments.Count == 0:
        return this.Encoded(receiver, Charset.Utf8);
      default:
        return this.StringMember(name, receiver, arguments, call)
          ?? throw Refuse(KotlinFrontend.Memory, call, $"the member '{name}' of a String is outside the imported subset");
    }
  }

  /// <summary><c>array[index]</c>, or the <c>Char</c> of a string at an index.</summary>
  private IrExpr Index(KIndex index) => this.GroupOfMatch(index) ?? this.Index(index, this.Value(this.Expression(index.Receiver, null)));

  /// <summary>An index of a receiver already lowered: an <c>operator fun get</c> of its class, an element of an array, a list, a map or a string.</summary>
  private IrExpr Index(KIndex index, IrExpr receiver) {
    if (this.OperatorIndex(index, receiver) is { } got)
      return got;

    if (index.Rest.Count > 0)
      throw Refuse(KotlinFrontend.Memory, index, $"{index.Rest.Count + 1} indices of {this.An(receiver)}, which takes one");

    if (receiver.Type.IsMap())
      return this.MapValue(receiver, this.Expression(index.Index, receiver.Type.Key), index.Index);

    if (this.IsStringBuilder(receiver.Type))
      return this.BuilderGet(receiver, index.Index, index);

    var position = this.Coerce(this.Expression(index.Index, IrType.I32), IrType.I32, index.Index);
    if (receiver.Type.IsString)
      return this.Char(new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [receiver, position]));

    if (receiver.Type.IsList)
      return this.ListElement(receiver, position);

    if (!receiver.Type.IsArray)
      throw Refuse(KotlinFrontend.Memory, index, $"the index of {this.An(receiver)}");

    var load = new IrArrayLoad(receiver, position);
    return receiver is IrLocalRef or IrConstRef && this.IsCharArray(receiver) ? this.Char(load) : load;
  }

  /// <summary>Whether an array holds characters: a <c>CharArray</c>, which the IR holds as <c>u16[]</c>.</summary>
  private bool IsCharArray(IrExpr array) => array.Type.Element == IrType.U16;

  #endregion

}
