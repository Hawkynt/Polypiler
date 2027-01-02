using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Polypiler.Core.IR.Interpreter;

namespace Polypiler.Core.IR;

/// <summary>The ways an IR operation can fail at run time.</summary>
public enum IrTrap {

  /// <summary>A division or remainder with a zero divisor.</summary>
  DivideByZero,

  /// <summary>An array access outside the array.</summary>
  IndexOutOfRange,

  /// <summary>
  /// A result that is not a value of its integer type: the smallest signed value divided by -1 (also
  /// as a remainder), a checked operation or conversion that overflows, or an array created with a
  /// negative length.
  /// </summary>
  IntegerOverflow,

  /// <summary>An operation that has no result for its operand: the sign of a NaN.</summary>
  InvalidOperation,

  /// <summary>A range outside its source: a view or a slice that does not lie in it, or a copy into a view too short.</summary>
  ArgumentOutOfRange,

  /// <summary>A field, a method or an array field reached through a reference that names no object.</summary>
  NullReference,

  /// <summary>A reference converted to a class or an interface it names no object of.</summary>
  InvalidCast,

  /// <summary>The value of an optional value that holds none (<see cref="IrUnwrap"/>).</summary>
  MissingValue,

  /// <summary>The value of a key a map does not hold (<see cref="IrCollectionOp.MapGet"/>).</summary>
  KeyNotFound,

  /// <summary>A key added to a map that holds it already (<see cref="IrCollectionOp.MapAdd"/>).</summary>
  DuplicateKey,

  /// <summary>The next step of a checked loop over a collection that changed during it (<see cref="EnumerationMode.Checked"/>).</summary>
  CollectionModified,

  /// <summary>A text that is not a number of the grammar it is parsed by.</summary>
  InvalidFormat,

  /// <summary>A text that names no member of an enum (<see cref="IrIntrinsicOp.EnumParse"/>), for which .NET throws an <c>ArgumentException</c>.</summary>
  UnknownName,

  /// <summary>A read or a write of a host file that was closed (<see cref="IrHostOp.Read"/>), which Python reports as a <c>ValueError</c>.</summary>
  FileClosed,

  /// <summary>A read of a host file opened for writing or a write of one opened for reading, Python's <c>io.UnsupportedOperation</c>.</summary>
  UnsupportedOperation

}

/// <summary>
/// Thrown by <see cref="IrInterpreter.Call(IrModule, string, object[], long)"/> when a call takes more
/// steps than its budget allows, or calls deeper than <see cref="IrInterpreter.BudgetDepth"/>: no
/// exception of the IR, so no catch of the program stops it.
/// </summary>
public sealed class IrBudgetException : Exception {

  /// <summary>Makes the exception.</summary>
  /// <param name="message">What ran out.</param>
  public IrBudgetException(string message) : base(message) { }

}

/// <summary>
/// Thrown by <see cref="IrInterpreter"/> when an exception of the IR leaves the function called: it
/// carries the object thrown, an object of an exception class (<see cref="IrExceptionClass"/>).
/// </summary>
public class IrException : System.Exception {

  /// <summary>Makes the exception for an object thrown.</summary>
  /// <param name="exception">The object, as the interpreter carries it.</param>
  /// <param name="type">Its class.</param>
  /// <param name="message">Its message.</param>
  private protected IrException(object exception, IrClassType type, string message) : base(message) {
    this.Exception = exception;
    this.Class = type;
  }

  /// <summary>The object thrown: an opaque value of the interpreter, as an object crosses the boundary.</summary>
  public object Exception { get; }

  /// <summary>The class of the object thrown.</summary>
  public IrClassType Class { get; }

  /// <summary>Makes the exception for an object the IR throws, which is no trap.</summary>
  internal static IrException Thrown(object exception, IrClassType type, string message) => new(exception, type, message);

}

/// <summary>
/// Thrown by <see cref="IrInterpreter"/> when an operation traps: the throw of an object of the trap's
/// class (<see cref="IrExceptionClass.Of(IrTrap)"/>) whose message is the trap's (<see cref="Describe"/>).
/// </summary>
public sealed class IrTrapException : IrException {

  /// <summary>Creates the exception for a trap.</summary>
  /// <param name="trap">What went wrong.</param>
  public IrTrapException(IrTrap trap) : base(IrInterpreter.NewException(IrExceptionClass.Of(trap), Describe(trap)), IrExceptionClass.Of(trap), Describe(trap)) => this.Trap = trap;

  /// <summary>What went wrong.</summary>
  public IrTrap Trap { get; }

  /// <summary>The message every implementation of the IR reports for a trap.</summary>
  /// <param name="trap">The trap.</param>
  /// <returns>The message, for example <c>divide by zero</c>.</returns>
  public static string Describe(IrTrap trap) => trap switch {
    IrTrap.DivideByZero => "divide by zero",
    IrTrap.IndexOutOfRange => "index out of range",
    IrTrap.InvalidOperation => "invalid operation",
    IrTrap.ArgumentOutOfRange => "argument out of range",
    IrTrap.NullReference => "null reference",
    IrTrap.InvalidCast => "invalid cast",
    IrTrap.MissingValue => "missing value",
    IrTrap.KeyNotFound => "key not found",
    IrTrap.DuplicateKey => "duplicate key",
    IrTrap.CollectionModified => "collection modified",
    IrTrap.InvalidFormat => "invalid format",
    IrTrap.UnknownName => "unknown name",
    IrTrap.FileClosed => "file closed",
    IrTrap.UnsupportedOperation => "unsupported operation",
    _ => "integer overflow"
  };

}

/// <summary>
/// Evaluates the IR directly. Values cross the boundary as the .NET type of the same width and
/// signedness (a <c>u16</c> is accepted as <see cref="ushort"/> or <see cref="char"/> and returned as
/// <see cref="ushort"/>), as <see cref="float"/>, <see cref="double"/> and <see cref="bool"/>, and as
/// one-dimensional arrays of the numeric types; a <c>str</c> crosses as a <see cref="string"/> and an array of
/// them as a <see cref="string"/> array; arrays are passed by reference, so a function can change the caller's array. A struct crosses as
/// an <see cref="object"/> array of the values of its fields in declaration order, each crossing as
/// its own type does; inside, it is a value that every read copies, as <see cref="IrStructNew"/> states.
/// </summary>
public static partial class IrInterpreter {

  /// <summary>
  /// The functions of a module by name and its tables as arrays, kept for as long as the module lives.
  /// A table can be shared between calls because the IR cannot write to it.
  /// </summary>
  private static readonly ConditionalWeakTable<IrModule, Program> _programs = new();

  /// <summary>
  /// Calls a function of a module that <see cref="IrVerifier"/> accepted, in an instance of the module
  /// of its own: the globals are initialised for this call and forgotten after it.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="function">The name of the function to call.</param>
  /// <param name="arguments">One value per parameter, of the parameter's type.</param>
  /// <returns>The value returned, or <see langword="null"/> for a function that returns nothing.</returns>
  /// <exception cref="ArgumentException">The function does not exist or the arguments do not fit it.</exception>
  /// <exception cref="IrTrapException">An operation trapped, also one of an initializer.</exception>
  /// <exception cref="InvalidOperationException">A write ran without an output sink. Bind one with <see cref="Instantiate(IrModule, Action{string})"/>.</exception>
  public static object? Call(IrModule module, string function, object[] arguments)
    // A module without globals or an initializer needs no instance for each call.
    => module.Globals.Count == 0 && module.Initializer is null
      ? Call(_programs.GetValue(module, Index), [], module, function, arguments)
      : Instantiate(module).Call(function, arguments);


  /// <summary>The deepest a call within a budget may nest calls, which keeps the interpreter well inside the stack of its thread.</summary>
  public const int BudgetDepth = 128;

  /// <summary>
  /// Calls a function of a module without globals within a budget of steps: each statement executed is
  /// one step, and so is each call and each pass of a loop. A compile-time evaluation runs so, and gives up on a call that
  /// needs more.
  /// </summary>
  /// <param name="module">The module, which declares no globals.</param>
  /// <param name="function">The name of the function to call.</param>
  /// <param name="arguments">One value per parameter, of the parameter's type.</param>
  /// <param name="steps">The most steps the call may take.</param>
  /// <returns>The value returned, or <see langword="null"/> for a function that returns nothing.</returns>
  /// <exception cref="ArgumentException">The module has globals, the function does not exist or the arguments do not fit it.</exception>
  /// <exception cref="IrTrapException">An operation trapped.</exception>
  /// <exception cref="IrBudgetException">The call needs more than <paramref name="steps"/> steps, or nests calls deeper than <see cref="BudgetDepth"/>.</exception>
  public static object? Call(IrModule module, string function, object[] arguments, long steps) {
    ArgumentNullException.ThrowIfNull(module);
    if (module.Globals.Count > 0)
      throw new ArgumentException($"The module '{module.Name}' has globals, which a call within a budget does not initialise.", nameof(module));

    return Call(_programs.GetValue(module, Index), [], module, function, arguments, steps);
  }

  /// <summary>A function of the module called with values taken across the boundary, in the globals of an instance.</summary>
  private static object? Call(Program program, Dictionary<IrGlobal, object> globals, IrModule module, string function, object[] arguments, long steps = long.MaxValue, IIrObserver? observer = null, Action<string>? standardOutput = null, IIrHost? host = null) {
    var functions = program.Functions;
    if (!functions.TryGetValue(function, out var target))
      throw new ArgumentException($"The module '{module.Name}' has no function '{function}'.", nameof(function));

    if (arguments.Length != target.Parameters.Count)
      throw new ArgumentException($"'{function}' takes {target.Parameters.Count} arguments, not {arguments.Length}.", nameof(arguments));

    var values = arguments.Select((argument, index) => FromHost(target.Parameters[index], argument)).ToArray();
    var machine = new Machine(program, globals, standardOutput) { Observer = observer, Host = host };
    if (steps != long.MaxValue)
      machine.Limit(steps);

    return ToHost(target.ReturnType, machine.Invoke(target, values));
  }

  private static Program Index(IrModule module) {
    var functions = new Dictionary<string, IrFunction>();
    foreach (var candidate in module.Functions)
      functions[candidate.Name] = candidate;

    var constants = new Dictionary<IrModuleConst, object>(ReferenceEqualityComparer.Instance);
    foreach (var constant in module.Constants)
      constants[constant] = (constant.Type.Element ?? constant.Type).IsString
        ? constant.Type.IsArray ? ArrayOf(IrType.String, [.. constant.Strings]) : constant.Strings[0]
        : constant.Type.Element is { } element
        ? ArrayOf(element, constant.Values.Select(value => Constant(element, value)).ToList())
        : Constant(constant.Type, constant.Values[0]);

    // How the instances of classes are made is kept apart from the initializer, which does not make them (#3967).
    var creations = IrInstances.Creations(module);
    if (creations.Count > 0)
      functions[module.Initializer!] = functions[module.Initializer!] with { Body = new IrBlock([.. functions[module.Initializer!].Body.Statements.Skip(creations.Count)]) };

    return new Program(functions, constants, creations.ToDictionary(creation => creation.Global, creation => creation.Value)) { Streams = module.StandardStreams };
  }

  /// <summary>A constant as the interpreter carries a value of its type.</summary>
  private static object Constant(IrType type, long value) => type.Kind switch {
    // The default of an optional field: none.
    IrTypeKind.Optional => Absent.Default(type),
    IrTypeKind.Bool => value != 0,
    IrTypeKind.F32 => (float)IrOperators.Float(type, value),
    IrTypeKind.F64 => IrOperators.Float(type, value),
    _ => value
  };

  private static Array ArrayOf(IrType element, IReadOnlyList<object> values) {
    var array = Array.CreateInstance(HostType(element), values.Count);
    for (var index = 0; index < values.Count; ++index)
      array.SetValue(ToElement(array.GetType().GetElementType()!, values[index]), index);

    return array;
  }

  /// <summary>
  /// Takes an argument across the boundary. The type is compared exactly: to a pattern such as
  /// <c>is int[]</c> a <c>uint[]</c> would pass as well, and its elements would be read as signed.
  /// </summary>
  private static object FromHost(IrLocal parameter, object argument)
    => Accepted(parameter.Type, argument) ?? throw new ArgumentException($"The argument for '{parameter.Name}' is not a value of {parameter.Type}.", nameof(argument));

  /// <summary>A value of a type taken across the boundary, or <see langword="null"/> when it is none.</summary>
  private static object? Accepted(IrType type, object? value) {
    if (type.IsView || type.IsMemory)
      return AcceptedView(type, value);

    if (type.IsOptional)
      return AcceptedOptional(type, value);

    if (type.IsStream)
      return AcceptedStream(type, value);

    if (type.IsVariant)
      return AcceptedVariant(value);

    if (type.IsUnion)
      return AcceptedUnion(type, value);

    // A string of an encoding is a value of its encoding, well formed when its type says so (#379).
    if (type.IsEncodedString)
      return value is Strings.IrText text && text.Encoding == type.Encoding && (!type.Validated || text.IsWellFormed) ? text : null;

    if (type.Element is { IsVariant: true } && type.IsArray)
      return AcceptedVariants(value);

    // A string is a reference that may be null as an array is (#1370).
    if ((type.IsArray || type.IsString) && value is null)
      return NullReference.Value;

    if (type.IsObject)
      return value is null ? NullReference.Value : value is Instance instance && ReferenceEquals(instance.Type, type.ClassType) ? instance : null;

    if (type.StructType is { } declared)
      return value is object?[] fields && fields.Length == declared.Fields.Count && Fields(declared, fields) is { } accepted ? new Record(accepted) : null;

    return value is not null && TypeOf(value.GetType()) == Plain(type) ? Internal(value) : null;
  }

  /// <summary>The fields of a struct taken across the boundary, or <see langword="null"/> when one is not a value of its field.</summary>
  private static object[]? Fields(IrStructType type, object?[] values) {
    var fields = new object[values.Length];
    for (var index = 0; index < values.Length; ++index)
      if (Accepted(type.Fields[index].Type, values[index]) is { } field)
        fields[index] = field;
      else
        return null;

    return fields;
  }

  /// <summary>A type with every enum in it replaced by its underlying type: the value of an enum crosses the boundary as that of its underlying type.</summary>
  private static IrType Plain(IrType type) => type.IsArray ? IrType.Array(Plain(type.Element!)) : type.Integral;

  /// <summary>The IR type a .NET type crosses the boundary as, or <see langword="null"/> when it does not.</summary>
  private static IrType? TypeOf(Type host) {
    if (host == typeof(BigInteger))
      return IrType.BigInt;

    if (host.IsSZArray)
      return TypeOf(host.GetElementType()!) is { } element && (element.IsNumeric || element.IsString) ? IrType.Array(element) : null;

    return Type.GetTypeCode(host) switch {
      TypeCode.String => IrType.String,
      TypeCode.Boolean => IrType.Bool,
      TypeCode.SByte => IrType.I8,
      TypeCode.Byte => IrType.U8,
      TypeCode.Int16 => IrType.I16,
      TypeCode.UInt16 or TypeCode.Char => IrType.U16,
      TypeCode.Int32 => IrType.I32,
      TypeCode.UInt32 => IrType.U32,
      TypeCode.Int64 => IrType.I64,
      TypeCode.UInt64 => IrType.U64,
      TypeCode.Single => IrType.F32,
      TypeCode.Double => IrType.F64,
      _ => null
    };
  }

  private static Type HostType(IrType type) => type.Kind switch {
    IrTypeKind.I8 => typeof(sbyte),
    IrTypeKind.U8 => typeof(byte),
    IrTypeKind.I16 => typeof(short),
    IrTypeKind.U16 => typeof(ushort),
    IrTypeKind.I32 => typeof(int),
    IrTypeKind.U32 => typeof(uint),
    IrTypeKind.I64 => typeof(long),
    IrTypeKind.U64 => typeof(ulong),
    IrTypeKind.F32 => typeof(float),
    IrTypeKind.F64 => typeof(double),
    IrTypeKind.String => typeof(string),
    IrTypeKind.Bool => typeof(bool),
    _ => typeof(object)
  };

  /// <summary>A .NET value as the interpreter carries it: every integer as a <see cref="long"/>.</summary>
  private static object Internal(object value) => value switch {
    Array or bool or float or double or BigInteger or Record or string or Instance or Closure or FunctionReference or BoundMethod or NullReference or Absent or ListValue or TableValue or Tagged or Held => value,
    ulong large => (long)large,
    char unit => (long)unit,
    _ => Convert.ToInt64(value, CultureInfo.InvariantCulture)
  };

  /// <summary>A carried value as an element of a .NET array of the given element type: the null reference as .NET's <see langword="null"/> where that type is a reference type, strings among them (#3572).</summary>
  private static object? ToElement(Type host, object value) => value is NullReference && host != typeof(object) && !host.IsValueType ? null : External(host, value);

  /// <summary>An element of a .NET array as a carried value: .NET's <see langword="null"/> as the null reference (#3572).</summary>
  private static object FromElement(object? element) => element is null ? NullReference.Value : Internal(element);

  /// <summary>A carried number as a .NET value of the given type.</summary>
  private static object External(Type host, object value) => Type.GetTypeCode(host) switch {
    TypeCode.SByte => (sbyte)(long)value,
    TypeCode.Byte => (byte)(long)value,
    TypeCode.Int16 => (short)(long)value,
    TypeCode.UInt16 => (ushort)(long)value,
    TypeCode.Char => (char)(long)value,
    TypeCode.Int32 => (int)(long)value,
    TypeCode.UInt32 => (uint)(long)value,
    TypeCode.UInt64 => (ulong)(long)value,
    _ => value
  };

  private static object? ToHost(IrType type, object? value) => value switch {
    Settled settled => Settle(type, settled),
    not null when type.IsOptional => OptionalToHost(type, value),
    Tagged variant => VariantToHost(variant),
    Held union => UnionToHost(type, union),
    object[] elements when type.Element is { IsVariant: true } => VariantsToHost(elements),
    View view => ToArray(view),
    Record record => record.Fields.Select((field, index) => ToHost(type.StructType!.Fields[index].Type, field)).ToArray(),
    NullReference => null,
    null or Array or bool or Instance or Strings.IrText or IrStreamModel => value,
    _ => External(HostType(type), value)
  };

  private sealed record Program(Dictionary<string, IrFunction> Functions, Dictionary<IrModuleConst, object> Constants, Dictionary<IrGlobal, IrExpr> Instances) {

    /// <summary>The encoding of the module's standard streams (<see cref="IrModule.StandardStreams"/>, #3997).</summary>
    public IrTextEncoding Streams { get; init; }

  }

  private sealed partial class Machine(Program program, Dictionary<IrGlobal, object> globals, Action<string>? standardOutput) {

    /// <summary>The steps left: without a budget more than any run takes.</summary>
    private long _steps = long.MaxValue;

    /// <summary>The calls in progress, counted only within a budget.</summary>
    private int _depth;

    private bool _budgeted;

    /// <summary>The run of <see cref="Run"/> this machine executes, with its options, trace and probes; <see langword="null"/> for a call.</summary>
    public RunSession? Session { get; init; }

    /// <summary>The steps left of the budget; below 0 once it ran out.</summary>
    public long StepsLeft => this._steps;

    /// <summary>Sets the budget of the run: the most steps, and calls nested no deeper than <see cref="BudgetDepth"/>.</summary>
    public void Limit(long steps) {
      this._steps = steps;
      this._budgeted = true;
    }

    /// <summary>Takes one step of the budget.</summary>
    private void Step() {
      if (--this._steps < 0)
        throw this.Session?.Abort(InterpreterDiagnostics.Budget, InterpreterDiagnostics.Steps(this.Session.Options.MaxSteps, this.Session.Function))
          ?? new IrBudgetException("The call needs more steps than its budget allows.");
    }

    public object? Invoke(IrFunction function, object[] arguments) {
      if (this.Session is { } session) {
        this.Step();
        var outer = session.Enter(function.Name);
        try {
          return this.Body(function, arguments);
        } finally {
          session.Leave(outer);
        }
      }

      if (!this._budgeted)
        return this.Body(function, arguments);

      this.Step();
      if (++this._depth > BudgetDepth)
        throw new IrBudgetException($"The call nests calls deeper than {BudgetDepth}.");

      try {
        return this.Body(function, arguments);
      } finally {
        --this._depth;
      }
    }

    private object? Body(IrFunction function, object[] arguments) {
      // An iterator function runs nothing when it is called: it makes the sequence.
      if (IrSequences.IsIterator(function))
        return this.Sequence(function, arguments);

      // An async function runs to its end when it is called: what it returns, or throws, is the async value.
      if (function.IsAsync)
        return this.Started(function, arguments);

      var frame = new Frame();
      for (var index = 0; index < arguments.Length; ++index) {
        frame.Declare(function.Parameters[index], Parameter(function.Parameters[index], arguments[index]));
        this.Session?.Record(function.Parameters[index], arguments[index]);
      }

      if (this.Run(function.Body, frame) != Flow.Return && function.ReturnType.Representation != IrType.Void)
        throw new InvalidOperationException($"'{function.Name}' ended without returning a value.");

      return frame.Result;
    }

    /// <summary>Executes a statement and says how it ended; a statement other than a block is a step of the budget.</summary>
    private Flow Run(IrStmt statement, Frame frame) {
      if (statement is not IrBlock) {
        this.Session?.Statement = statement;
        this.Step();
      }

      switch (statement) {
        case IrBlock block when this.Observer is { } observer:
          return this.Observed(block, frame, observer);
        case IrBlock block:
          foreach (var inner in block.Statements) {
            var ended = this.Run(inner, frame);
            if (ended != Flow.Next)
              return ended;
          }

          return Flow.Next;
        case IrDeclare declare:
          // Every run of a declaration makes a new variable, which a closure made before keeps apart.
          // An optional declared without a value starts as the first missing value of its type, as a field does.
          frame.Declare(declare.Local, declare.Initializer is not null ? this.Evaluated(declare.Local, declare.Initializer, frame)
            : frame.Locals.GetValueOrDefault(declare.Local)?.Value ?? (declare.Local.Type.IsOptional ? Absent.Default(declare.Local.Type) : null));
          return Flow.Next;
        case IrAssign assign:
          frame.Set(assign.Local, this.Evaluated(assign.Local, assign.Value, frame));
          return Flow.Next;
        case IrGlobalAssign assign:
          globals[assign.Global] = this.Evaluate(assign.Value, frame);
          return Flow.Next;
        case IrRefStore store:
          var through = Through(store.Reference, frame);
          through.Value = this.Evaluate(store.Value, frame);
          return Flow.Next;
        case IrStore store:
          var array = this.Evaluate(store.Array, frame);
          var index = (long)this.Evaluate(store.Index, frame);
          var value = this.Evaluate(store.Value, frame);
          StoreElement(array, index, value);
          return Flow.Next;
        case IrExprStmt expression:
          this.Evaluate(expression.Expression, frame);
          return Flow.Next;
        case IrWriteLine write:
          var textValue = this.Evaluate(write.Value, frame);
          var line = textValue is NullReference ? "" : (string)textValue;
          if (this.Session is { } run)
            run.Trace.Add(new EffectEvent(EffectEvent.StandardOutput, EffectEvent.Write, line));
          else if (standardOutput is null)
            throw new InvalidOperationException("This invocation has no standard output sink.");
          else
            standardOutput(line);

          return Flow.Next;
        case IrFieldStore store when store.Target.Type.IsObject:
          this.StoreObjectField(store, frame);
          return Flow.Next;
        case IrFieldStore store when store.Target.Type.StructType?.Overlay is not null:
          var union = (Record)this.Place(store.Target, frame);
          OverlayStore(union, store.Field, store.Target.Type, this.Evaluate(store.Value, frame));
          return Flow.Next;
        case IrFieldStore store when store.Target.Type.StructType?.Packing is not null:
          PackedFieldStore((Record)this.Place(store.Target, frame), store.Field, store.Target.Type, this.Evaluate(store.Value, frame));
          return Flow.Next;
        case IrFieldStore store:
          var place = (Record)this.Place(store.Target, frame);
          place.Fields[Position(store.Field, store.Target.Type)] = this.Evaluate(store.Value, frame);
          return Flow.Next;
        case IrIf conditional:
          if ((bool)this.Evaluate(conditional.Condition, frame))
            return this.Run(conditional.Then, frame);

          return conditional.Else is null ? Flow.Next : this.Run(conditional.Else, frame);
        case IrWhile loop:
          while (this.Passes(loop.Condition, frame)) {
            var pass = this.Run(loop.Body, frame);
            if (pass is Flow.Break or Flow.Return)
              return pass & Flow.Return;
          }

          return Flow.Next;
        case IrDoWhile loop:
          do {
            var pass = this.Run(loop.Body, frame);
            if (pass is Flow.Break or Flow.Return)
              return pass & Flow.Return;
          } while (this.Passes(loop.Condition, frame));

          return Flow.Next;
        case IrFor loop:
          frame.Renew(loop.PerIteration);
          while (this.Passes(loop.Condition, frame)) {
            var pass = this.Run(loop.Body, frame);
            if (pass is Flow.Break or Flow.Return)
              return pass & Flow.Return;

            frame.Renew(loop.PerIteration);
            this.Run(loop.Step, frame);
          }

          return Flow.Next;
        case IrSwitch choice:
          var selector = (long)this.Evaluate(choice.Value, frame);
          var section = choice.Sections.FirstOrDefault(candidate => candidate.Labels.Contains(selector))
            ?? choice.Sections.FirstOrDefault(candidate => candidate.IsDefault);
          if (section is null)
            return Flow.Next;

          var chosen = this.Run(section.Body, frame);
          return chosen == Flow.Break ? Flow.Next : chosen;
        case IrForEachCollection loop:
          return this.ForEachCollection(loop, frame);
        case IrBreak:
          return Flow.Break;
        case IrContinue:
          return Flow.Continue;
        case IrReturn result:
          frame.Result = result.Value is null ? null : this.Evaluate(result.Value, frame);
          return Flow.Return;
        case IrUsing scope:
          return this.Using(scope, frame);
        case IrMonitor monitor:
          return this.Monitor(monitor, frame);
        case IrAlternativeStmt alternative:
          return this.Alternative(alternative, frame);
        default:
          return this.ExceptionStatement(statement, frame) ?? this.SequenceStatement(statement, frame) ?? throw IrTree.Unknown(statement);
      }
    }

    private object Evaluate(IrExpr expression, Frame frame) {
      switch (expression) {
        case IrConst constant:
          return Constant(constant.Type, constant.Value);
        case IrConstRef reference:
          return program.Constants[reference.Constant];
        case IrIntrinsic { Op: IrIntrinsicOp.PackedLoad or IrIntrinsicOp.PackedStore or IrIntrinsicOp.PackedStoreChecked } intrinsic:
          return this.Packed(intrinsic, frame)!;
        case IrIntrinsic intrinsic when IrPointers.IsPointerNode(intrinsic):
          return this.Pointer(intrinsic, frame)!;
        case IrIntrinsic { Op: IrIntrinsicOp.BitCast or IrIntrinsicOp.BitCastValidated or IrIntrinsicOp.PointerReinterpret } intrinsic:
          return this.Overlay(intrinsic, frame);
        case IrIntrinsic { Op: IrIntrinsicOp.StableSort or IrIntrinsicOp.RangeCount } intrinsic:
          return this.SequenceIntrinsic(intrinsic, frame);
        case IrIntrinsic intrinsic:
          return this.Intrinsic(intrinsic, frame)!;
        case IrLocalRef reference:
          var read = frame.Get(reference.Local);
          if (read is null && this.Session is { } reading)
            throw reading.Undef(reference.Local);

          return Copied(read!);
        case IrGlobalRef reference:
          return Copied(globals[reference.Global] is Unmade unmade ? this.Made(reference.Global, unmade) : globals[reference.Global]);
        case IrRef reference:
          return this.Bind(reference.Place, frame);
        case IrRefLoad load:
          return Copied(Through(load.Reference, frame).Value);
        case IrStrConst text:
          return text.Value;
        case IrAlternative alternative:
          return this.Alternative(alternative, frame);
        case IrBigConst big:
          return big.Value;
        case IrUnary unary:
          var operand = this.Evaluate(unary.Operand, frame);
          if (operand is BigInteger exact)
            return IrBigInts.Evaluate(unary.Op, exact);

          if (unary.Type.IsFloat)
            return operand is float single ? (object)-single : -(double)operand;

          return unary.Op switch {
            IrUnaryOp.Negate => IrOperators.Wrap(unary.Type, -(long)operand),
            IrUnaryOp.NegateChecked => Fit(unary.Type, -IrOperators.Number(unary.Type, (long)operand)),
            IrUnaryOp.BitNot => IrOperators.Wrap(unary.Type, ~(long)operand),
            _ => !(bool)operand
          };
        case IrBinary binary:
          return this.Binary(binary, frame);
        case IrConvert conversion:
          return Convert(conversion, this.Evaluate(conversion.Operand, frame));
        case IrConditional choice:
          return this.Evaluate((bool)this.Evaluate(choice.Condition, frame) ? choice.WhenTrue : choice.WhenFalse, frame);
        case IrArrayLoad load:
          var array = this.Evaluate(load.Array, frame);
          return Copied(LoadElement(array, (long)this.Evaluate(load.Index, frame)));
        case IrArrayLength length:
          return (long)((Array)NotNull(this.Evaluate(length.Array, frame))).Length;
        case IrNewArray creation:
          var count = (long)this.Evaluate(creation.Length, frame);
          if (count < 0)
            throw new IrTrapException(IrTrap.IntegerOverflow);

          this.Allocated();
          var created = Array.CreateInstance(HostType(creation.Type.Element!), count);
          if (creation.Type.Element!.StructType is { } element)
            for (var index = 0; index < count; ++index)
              created.SetValue(Default(element), index);
          else if (creation.Type.Element.IsFunction)
            Array.Fill((object[])created, NullReference.Value);
          else if (creation.Type.Element.IsOptional)
            Array.Fill((object[])created, Absent.Default(creation.Type.Element));
          else if (creation.Type.Element.IsVariant)
            Array.Fill((object[])created, EmptyVariant);
          else if (IrUnions.Zero(creation.Type.Element) is { } zeroed)
            Array.Fill((object[])created, new Held(0, ZeroOf(zeroed)));

          return created;
        case IrStructNew creation:
          return new Record([.. creation.Arguments.Select(argument => this.Evaluate(argument, frame))]);
        case IrStructDefault value:
          return Default(value.Type.StructType!);
        case IrFieldLoad load when load.Target.Type.IsObject:
          return this.ObjectField(load, frame);
        case IrFieldLoad load when load.Target.Type.StructType?.Overlay is not null:
          return OverlayField((Record)this.Place(load.Target, frame), load.Field, load.Target.Type);
        case IrFieldLoad load when load.Target.Type.StructType?.Packing is not null:
          return PackedFieldOf((Record)this.Place(load.Target, frame), load.Field, load.Target.Type);
        case IrFieldLoad load:
          return Copied(((Record)this.Place(load.Target, frame)).Fields[Position(load.Field, load.Target.Type)]);
        case IrStructEquals equality:
          var left = this.Evaluate(equality.Left, frame);
          var right = this.Evaluate(equality.Right, frame);
          return equality.Left.Type.IsObject ? SameObject(left, right) : Same(left, right);
        case IrNew creation:
          return creation.Type.ClassType!.IsLibrary ? this.NewLibraryException(creation, frame) : this.New(creation, frame);
        case IrThrowExpression thrown:
          throw this.Throw(thrown.Exception, frame);
        case IrNull:
          return NullReference.Value;
        case IrMethodCall call:
          return this.MethodCall(call, frame);
        case IrTypeTest or IrCast or IrAsCast:
          return this.Conversion(expression, frame);
        case IrReferenceEquals identity:
          var first = this.Evaluate(identity.Left, frame);
          return ReferenceEquals(first, this.Evaluate(identity.Right, frame));
        case IrGenericEquals equality:
          var compared = this.Evaluate(equality.Left, frame);
          return GenericEquals(equality.Left.Type, compared, this.Evaluate(equality.Right, frame));
        case IrGenericCompare order:
          var ordered = this.Evaluate(order.Left, frame);
          return GenericCompare(order.Left.Type, ordered, this.Evaluate(order.Right, frame));
        case IrCall call when this.LibraryConstructor(call, frame):
          return null!;
        case IrCall call:
          var arguments = call.Arguments.Select(argument => this.Evaluate(argument, frame)).ToArray();
          return this.Invoke(program.Functions[call.Function], arguments)!;
        case IrStep step:
          return this.Step(step, frame);
        case IrNone or IrSome or IrIsNone or IrUnwrap or IrCoalesce or IrIsNull or IrBind:
          return this.Optional(expression, frame);
        case IrVariantOf or IrVariantTagOf or IrVariantValue:
          return this.Variant(expression, frame);
        case IrUnionOf or IrUnionTagOf or IrUnionValue:
          return this.Union(expression, frame);
        case IrCollection operation:
          return this.Collection(operation, frame);
        case IrLambda or IrFunctionRef or IrBoundMethod or IrInvoke:
          return this.FunctionValue(expression, frame);
        case IrArraySequence sequence:
          return ArraySequence((Array)NotNull(this.Evaluate(sequence.Array, frame)));
        case IrSequence operation:
          return this.SequenceOperation(operation, frame);
        case IrCursor operation:
          return this.CursorOperation(operation, frame);
        case IrAwait awaited:
          return Awaited((Settled)this.Evaluate(awaited.Operand, frame));
        case IrAsync operation:
          return this.AsyncOperation(operation, frame);
        case IrForeignCall or IrLastError:
          return this.Foreign(expression, frame);
        case IrHost operation:
          return this.HostOperation(operation, frame);
        case IrBlockValue block:
          // The body leaves only by its end or by an exception (the verifier sees to it).
          this.Run(block.Body, frame);
          return this.Evaluate(block.Value, frame);
        default:
          throw IrTree.Unknown(expression);
      }
    }

    private object? Intrinsic(IrIntrinsic intrinsic, Frame frame) {
      var arguments = intrinsic.Arguments.Select(argument => this.Evaluate(argument, frame)).ToArray();
      if (this.Session?.Evaluator(intrinsic) is { } evaluator)
        return this.Session.Evaluated(intrinsic, evaluator, arguments);

      // Equality of strings is null-safe, as string.Equals and === are: two nulls are equal, null and a string are not (#1370).
      if (intrinsic.Op == IrIntrinsicOp.StrEquals && (arguments[0] is NullReference || arguments[1] is NullReference))
        return arguments[0] is NullReference && arguments[1] is NullReference;

      // A null array or string traps; an element of a new array of function values may be null.
      if (intrinsic.Op != IrIntrinsicOp.ArrayOf)
        Array.ForEach(arguments, argument => NotNull(argument));
      if (IrStreams.Operations.Contains(intrinsic.Op))
        return Streams(intrinsic, arguments);
      if (IsView(intrinsic))
        return Views(intrinsic, arguments);

      switch (intrinsic.Op) {
        case IrIntrinsicOp.ArrayOf:
          this.Allocated();
          return ArrayOf(intrinsic.Type.Element!, arguments);
        case IrIntrinsicOp.ArrayCopy:
          Copy((Array)arguments[0], (long)arguments[1], (Array)arguments[2], (long)arguments[3], (long)arguments[4]);
          return null;
        case IrIntrinsicOp.ArrayFill:
          var filled = (Array)arguments[0];
          for (var index = 0; index < filled.Length; ++index)
            Store(filled, index, arguments[1]);

          return null;
        case IrIntrinsicOp.ArrayClear:
          var cleared = (Array)arguments[0];
          Array.Clear(cleared);
          return null;
        default:
          if (Strings.StringOpcodes.Handles(intrinsic))
            return Strings.StringEvaluators.Evaluate(intrinsic, arguments);
          if (StringOperations.IsString(intrinsic.Op))
            return StringOperations.Evaluate(intrinsic, arguments);
          if (UncheckedStringOperations.IsUnchecked(intrinsic.Op))
            return UncheckedStringOperations.Evaluate(intrinsic, arguments);
          if (NumberTextOperations.IsNumberText(intrinsic.Op))
            return NumberTextOperations.Evaluate(intrinsic, arguments);
          if (intrinsic.Op == IrIntrinsicOp.EnumValues)
            return ArrayOf(intrinsic.Type.Element!, [.. EnumOperations.Values(EnumOperations.Of(intrinsic)).Select(value => (object)value)]);
          if (EnumOperations.IsEnum(intrinsic.Op))
            return EnumOperations.Evaluate(intrinsic, arguments);
          if (RegexOperations.IsRegex(intrinsic.Op))
            return RegexOperations.Evaluate(arguments);
          if (intrinsic.Op == IrIntrinsicOp.RegexExec)
            return RegexRuntime.Exec((string)arguments[0], (string)arguments[1], (int)(long)arguments[2]);
          // The parent of the document node is the one result of XML that is none.
          if (IrXml.IsXml(intrinsic.Op))
            return XmlRuntime.Evaluate(intrinsic.Op, arguments) ?? Absent.Of(IrMissing.None);
          if (IntegerOperations.Evaluates(intrinsic))
            return IntegerOperations.Evaluate(intrinsic, arguments);
          if (FloatOperationTable.TryEvaluate(intrinsic.Op, arguments, out var computed))
            return computed;

          return arguments[0] switch {
            float single => Single(intrinsic.Op, single, arguments),
            double number => Double(intrinsic.Op, number, arguments),
            _ => BitsFloat(intrinsic, (long)arguments[0])
          };
      }
    }

    private static object Single(IrIntrinsicOp op, float value, object[] arguments) => op switch {
      // The arms are of different types; without the first cast the compiler would convert them all to one.
      IrIntrinsicOp.Abs => (object)MathF.Abs(value),
      IrIntrinsicOp.Min => MathF.Min(value, (float)arguments[1]),
      IrIntrinsicOp.Max => MathF.Max(value, (float)arguments[1]),
      IrIntrinsicOp.Sign => Sign(value),
      IrIntrinsicOp.Sqrt => MathF.Sqrt(value),
      IrIntrinsicOp.Floor => MathF.Floor(value),
      IrIntrinsicOp.Ceiling => MathF.Ceiling(value),
      IrIntrinsicOp.Truncate => MathF.Truncate(value),
      IrIntrinsicOp.RoundEven => MathF.Round(value),
      IrIntrinsicOp.RoundAway => MathF.Round(value, MidpointRounding.AwayFromZero),
      IrIntrinsicOp.RoundHalfUp => (float)IrOperators.RoundHalfUp(value),
      _ => (long)BitConverter.SingleToInt32Bits(value)
    };

    private static object Double(IrIntrinsicOp op, double value, object[] arguments) => op switch {
      IrIntrinsicOp.Abs => (object)Math.Abs(value),
      IrIntrinsicOp.Min => Math.Min(value, (double)arguments[1]),
      IrIntrinsicOp.Max => Math.Max(value, (double)arguments[1]),
      IrIntrinsicOp.Sign => Sign(value),
      IrIntrinsicOp.Sqrt => Math.Sqrt(value),
      IrIntrinsicOp.Floor => Math.Floor(value),
      IrIntrinsicOp.Ceiling => Math.Ceiling(value),
      IrIntrinsicOp.Truncate => Math.Truncate(value),
      IrIntrinsicOp.RoundEven => Math.Round(value),
      IrIntrinsicOp.RoundAway => Math.Round(value, MidpointRounding.AwayFromZero),
      IrIntrinsicOp.RoundHalfUp => IrOperators.RoundHalfUp(value),
      IrIntrinsicOp.ToInt32 => IrOperators.ToWord(IrType.I32, value),
      IrIntrinsicOp.ToUint32 => IrOperators.ToWord(IrType.U32, value),
      _ => BitConverter.DoubleToInt64Bits(value)
    };

    /// <summary>The sign of a floating-point number as the IR carries an <c>i32</c>; a NaN has none.</summary>
    private static long Sign(double value)
      => double.IsNaN(value) ? throw new IrTrapException(IrTrap.InvalidOperation) : Math.Sign(value);

    /// <summary>The floating-point number with the bits of an integer: the one operation on an integer that is no integer operation.</summary>
    private static object BitsFloat(IrIntrinsic intrinsic, long value)
      // The arms are of different types; without the cast the compiler would make the float a double.
      => intrinsic.Arguments[0].Type.IsLong ? BitConverter.Int64BitsToDouble(value) : (object)BitConverter.Int32BitsToSingle((int)value);

    /// <summary>
    /// Copies element by element, from the end when the target lies behind the source in the same
    /// array, which is the order that reads every element before it is overwritten.
    /// </summary>
    private static void Copy(Array source, long from, Array target, long to, long length) {
      if (from < 0 || to < 0 || length < 0 || from + length > source.Length || to + length > target.Length)
        throw new IrTrapException(IrTrap.IndexOutOfRange);

      var backwards = ReferenceEquals(source, target) && from < to;
      for (var step = 0L; step < length; ++step) {
        var offset = (int)(backwards ? length - 1 - step : step);
        Store(target, (int)to + offset, Load(source, (int)from + offset));
      }
    }

    /// <summary>
    /// The test of a loop, before each pass: a step of the budget, so that a loop whose body executes no
    /// statement, such as <c>while (true) { }</c>, still ends at the budget.
    /// </summary>
    private bool Passes(IrExpr condition, Frame frame) {
      this.Step();
      return (bool)this.Evaluate(condition, frame);
    }

    /// <summary>The value of an expression a variable is given, recorded for a run that records values.</summary>
    private object Evaluated(IrLocal local, IrExpr value, Frame frame) {
      var result = this.Evaluate(value, frame);
      this.Session?.Record(local, result);
      return result;
    }

    /// <summary>Counts an allocation of a run.</summary>
    private void Allocated() {
      if (this.Session is { } session)
        ++session.Allocations;
    }

    private object Step(IrStep step, Frame frame) {
      object before;
      object after;
      if (step.Target is IrArrayLoad element) {
        var array = this.Evaluate(element.Array, frame);
        var index = (long)this.Evaluate(element.Index, frame);
        before = LoadElement(array, index);
        after = Stepped(step, before);
        StoreElement(array, index, after);
      } else if (step.Target is IrGlobalRef reference) {
        before = globals[reference.Global];
        after = Stepped(step, before);
        globals[reference.Global] = after;
      } else {
        var local = ((IrLocalRef)step.Target).Local;
        before = frame.Get(local);
        after = Stepped(step, before);
        frame.Set(local, after);
        this.Session?.Record(local, after);
      }

      return step.Postfix ? before : after;
    }

    private static object Stepped(IrStep step, object before) {
      var one = step.Increment ? 1 : -1;
      switch (before) {
        case float single:
          return single + one;
        case double number:
          return number + one;
      }

      var result = IrOperators.Number(step.Type, (long)before) + one;
      return step.Trap ? Fit(step.Type, result) : IrOperators.Wrap(step.Type, (long)result);
    }

    private object Binary(IrBinary binary, Frame frame) {
      var first = this.Evaluate(binary.Left, frame);
      switch (binary.Op) {
        case IrBinaryOp.LogicalAnd:
          return (bool)first && (bool)this.Evaluate(binary.Right, frame);
        case IrBinaryOp.LogicalOr:
          return (bool)first || (bool)this.Evaluate(binary.Right, frame);
      }

      var second = this.Evaluate(binary.Right, frame);
      if (first is Held union)
        return UnionEquals(binary.Left.Type, union, (Held)second) == (binary.Op == IrBinaryOp.Equal);

      if (first is bool)
        return binary.Op == IrBinaryOp.Equal ? first.Equals(second) : !first.Equals(second);

      if (first is BigInteger big)
        return IrBigInts.Evaluate(binary.Op, big, second is BigInteger other ? other : (long)second);

      var type = binary.Left.Type;
      if (type.Representation == IrType.F32)
        return Binary(binary.Op, (float)first, (float)second);

      if (type.Representation == IrType.F64)
        return Binary(binary.Op, (double)first, (double)second);

      var left = (long)first;
      var right = (long)second;
      var a = IrOperators.Number(type, left);
      var b = IrOperators.Number(type, right);
      var count = (int)right & (type.Bits - 1);
      switch (binary.Op) {
        case IrBinaryOp.Add:
          return IrOperators.Wrap(type, left + right);
        case IrBinaryOp.Subtract:
          return IrOperators.Wrap(type, left - right);
        case IrBinaryOp.Multiply:
          return IrOperators.Wrap(type, left * right);
        case IrBinaryOp.AddChecked:
          return Fit(type, a + b);
        case IrBinaryOp.SubtractChecked:
          return Fit(type, a - b);
        case IrBinaryOp.MultiplyChecked:
          return Fit(type, a * b);
        case IrBinaryOp.Divide:
          CheckDivision(type, a, b);
          return (long)(a / b);
        case IrBinaryOp.Remainder:
          CheckDivision(type, a, b);
          return (long)(a % b);
        case IrBinaryOp.And:
          return left & right;
        case IrBinaryOp.Or:
          return left | right;
        case IrBinaryOp.Xor:
          return left ^ right;
        case IrBinaryOp.ShiftLeft:
          return IrOperators.Wrap(type, left << count);
        case IrBinaryOp.ShiftRight when type.IsSigned:
          return left >> count;
        case IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical:
          return IrOperators.Wrap(type, (long)(((ulong)left & (ulong.MaxValue >> (64 - type.Bits))) >> count));
        case IrBinaryOp.Equal:
          return a == b;
        case IrBinaryOp.NotEqual:
          return a != b;
        case IrBinaryOp.Less:
          return a < b;
        case IrBinaryOp.LessOrEqual:
          return a <= b;
        case IrBinaryOp.Greater:
          return a > b;
        default:
          return a >= b;
      }
    }

    /// <summary>
    /// An operator on binary32 numbers. C# computes it in binary32, so every result is rounded once,
    /// to binary32, as the IR requires.
    /// </summary>
    private static object Binary(IrBinaryOp op, float left, float right) => op switch {
      IrBinaryOp.Add => left + right,
      IrBinaryOp.Subtract => left - right,
      IrBinaryOp.Multiply => left * right,
      IrBinaryOp.Divide => left / right,
      IrBinaryOp.Remainder => left % right,
      _ => Compare(op, left, right)
    };

    private static object Binary(IrBinaryOp op, double left, double right) => op switch {
      IrBinaryOp.Add => left + right,
      IrBinaryOp.Subtract => left - right,
      IrBinaryOp.Multiply => left * right,
      IrBinaryOp.Divide => left / right,
      IrBinaryOp.Remainder => left % right,
      _ => Compare(op, left, right)
    };

    /// <summary>A comparison of floating-point numbers; a binary32 pair compares the same when widened.</summary>
    private static bool Compare(IrBinaryOp op, double left, double right) => op switch {
      IrBinaryOp.Equal => left == right,
      IrBinaryOp.NotEqual => left != right,
      IrBinaryOp.Less => left < right,
      IrBinaryOp.LessOrEqual => left <= right,
      IrBinaryOp.Greater => left > right,
      _ => left >= right
    };

    private static object Convert(IrConvert conversion, object operand) {
      var from = conversion.Operand.Type;
      var to = conversion.Type;
      // A change of the logical type alone changes no bit (ADR 0011).
      if (from.Representation == to.Representation)
        return operand;
      (from, to) = (from.Representation, to.Representation);
      if (operand is bool truth)
        return truth ? 1L : 0L;

      if (from.IsBigInt || to.IsBigInt)
        return ConvertBig(from, to, conversion.Contract, operand);

      if (from.IsFloat) {
        var number = operand is float single ? single : (double)operand;
        if (to == IrType.F32)
          return (float)number;

        if (to == IrType.F64)
          return number;

        return Whole(to, number, conversion.Contract == IrConversion.Trap);
      }

      var value = (long)operand;
      if (to == IrType.F32)
        return from == IrType.U64 ? (float)(ulong)value : (float)value;

      if (to == IrType.F64)
        return from == IrType.U64 ? (double)(ulong)value : (double)value;

      return conversion.Contract == IrConversion.Trap
        ? Fit(to, IrOperators.Number(from, value))
        : IrOperators.Wrap(to, value);
    }

    /// <summary>A conversion from or to the arbitrary-precision integer, as <see cref="IrBigInts"/> states it.</summary>
    private static object ConvertBig(IrType from, IrType to, IrConversion contract, object operand) {
      if (to.IsBigInt)
        return operand switch {
          double number => IrBigInts.FromDouble(number),
          float single => IrBigInts.FromDouble(single),
          _ => IrBigInts.Of(from, (long)operand)
        };

      var value = (BigInteger)operand;
      if (to == IrType.F64)
        return IrBigInts.ToDouble(value);

      return contract == IrConversion.Trap ? IrBigInts.Fit(to, value) : IrBigInts.Wrap(to, value);
    }

    /// <summary>
    /// A floating-point number as an integer: truncated towards zero, and when the truncated number is
    /// not a value of the type either the overflow trap or the nearest value of the type, with a NaN
    /// becoming 0. Both bounds are powers of two, which a double holds exactly.
    /// </summary>
    private static long Whole(IrType type, double number, bool trap) {
      var whole = Math.Truncate(number);
      var low = (double)IrOperators.Minimum(type);
      var limit = (double)(IrOperators.Maximum(type) + 1);
      if (whole >= low && whole < limit)
        return (long)(Int128)whole;

      if (trap)
        throw new IrTrapException(IrTrap.IntegerOverflow);

      return double.IsNaN(number) ? 0 : (long)(number < 0 ? IrOperators.Minimum(type) : IrOperators.Maximum(type));
    }

    /// <summary>The number as a value of the type, or the overflow trap when it is not one.</summary>
    private static long Fit(IrType type, Int128 value) {
      if (value < IrOperators.Minimum(type) || value > IrOperators.Maximum(type))
        throw new IrTrapException(IrTrap.IntegerOverflow);

      return (long)value;
    }

    private static void CheckDivision(IrType type, Int128 dividend, Int128 divisor) {
      if (divisor == 0)
        throw new IrTrapException(IrTrap.DivideByZero);

      if (type.IsSigned && dividend == IrOperators.Minimum(type) && divisor == -1)
        throw new IrTrapException(IrTrap.IntegerOverflow);
    }

    private static int Checked(Array array, long index) {
      if (index < 0 || index >= array.Length)
        throw new IrTrapException(IrTrap.IndexOutOfRange);

      return (int)index;
    }

    private static object Load(Array array, int index) => FromElement(array.GetValue(index));

    private static void Store(Array array, int index, object value)
      => array.SetValue(ToElement(array.GetType().GetElementType()!, value), index);

  }

  /// <summary>
  /// How a statement ended. <see cref="Break"/> and <see cref="Return"/> both end a loop; masking with
  /// <see cref="Return"/> tells the loop's own end apart: a break ends there, a return goes on.
  /// </summary>
  [Flags]
  private enum Flow {
    Next = 0,
    Return = 1,
    Break = 2,
    Continue = 4
  }

  /// <summary>
  /// The variables of one call of a function or a closure. A variable is a cell: a closure shares the
  /// cells it captures with the frame it was made in, so a write through either is seen by both.
  /// </summary>
  private sealed class Frame {

    public Dictionary<IrLocal, Cell> Locals { get; } = [];

    public object? Result { get; set; }

    /// <summary>The cursor the body of an iterator function runs for, which its yields hand their values to; <see langword="null"/> in any other function.</summary>
    public BodyCursor? Cursor { get; init; }

    /// <summary>
    /// The variables the two parts of an alternative left with different values (<see cref="CheckAlternatives"/>),
    /// with how they differ: a read of one before it is written again is a mismatch; <see langword="null"/> while none is.
    /// </summary>
    public Dictionary<IrLocal, string>? Disputed { get; set; }

    public object Get(IrLocal local) {
      this.Touch(local);
      return this.Locals[local].Value!;
    }

    /// <summary>Fails when the variable is disputed: the parts of an alternative left it different and the code reads it.</summary>
    public void Touch(IrLocal local) {
      if (this.Disputed is { } disputed && disputed.TryGetValue(local, out var difference))
        throw new AlternativeMismatchException(difference);
    }

    /// <summary>Writes a variable: the cell it has, or a new one for a variable that has none yet.</summary>
    public void Set(IrLocal local, object value) {
      this.Disputed?.Remove(local);
      if (this.Locals.TryGetValue(local, out var cell))
        cell.Value = value;
      else
        this.Locals[local] = new Cell(value);
    }

    /// <summary>A new variable, in a cell of its own.</summary>
    public void Declare(IrLocal local, object? value) {
      this.Disputed?.Remove(local);
      this.Locals[local] = new Cell(value);
    }

    /// <summary>Gives each variable a new cell that starts with the value of its old one, which a closure made before keeps.</summary>
    public void Renew(IReadOnlyList<IrLocal> variables) {
      foreach (var variable in variables)
        this.Locals[variable] = new Cell(this.Locals[variable].Value);
    }

  }

  /// <summary>
  /// The storage of one variable. Once its address is taken (<see cref="IrIntrinsicOp.AddressOf"/>) the value
  /// lives in an array of one element, which a pointer reads and writes as the variable does.
  /// </summary>
  private sealed class Cell(object? value) {

    private object? _value = value;

    private Array? _box;

    public object? Value {
      get => this._box is null ? this._value : Internal(this._box.GetValue(0)!);
      set {
        if (this._box is null)
          this._value = value;
        else
          this._box.SetValue(External(this._box.GetType().GetElementType()!, value!), 0);
      }
    }

    /// <summary>The array of one element the value lives in from now on, of the host's type for a number type.</summary>
    public Array Box(IrType type) {
      if (this._box is null) {
        this._box = Array.CreateInstance(HostType(type), 1);
        // A local nothing was assigned to yet keeps the zero of its type.
        if (this._value is not null)
          this._box.SetValue(External(this._box.GetType().GetElementType()!, this._value), 0);
      }

      return this._box;
    }

  }

}
