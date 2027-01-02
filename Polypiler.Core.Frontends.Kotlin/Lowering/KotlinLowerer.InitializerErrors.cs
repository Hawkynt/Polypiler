using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// An exception that leaves the initializer of an object (#3968). The JVM hands it on as the cause of an
/// <c>ExceptionInInitializerError</c>, and every later use of the object throws a <c>NoClassDefFoundError</c>. Both are
/// <c>Error</c>s, which <c>catch (e: Exception)</c> leaves alone, and classes of the module: it has them only where the
/// initializer of one of its objects may throw and the program catches exceptions at all. In one that catches nothing the
/// exception ends the program either way; it keeps its own class there, and the initializer needs no <c>try</c>, which
/// Rust without unwinding could not write around a table that is only filled.
/// </summary>
internal sealed partial class KotlinLowerer {

  private const string InitializerErrorName = "ExceptionInInitializerError";

  private const string MissingClassName = "NoClassDefFoundError";

  /// <summary>The classes of the two errors; <see langword="null"/> where no initializer may throw.</summary>
  private (IrClassType Initializer, IrClassType Missing)? _initializerErrors;

  /// <summary>The containers whose initializer may throw.</summary>
  private readonly HashSet<Container> _mayFail = new(ReferenceEqualityComparer.Instance);

  /// <summary>Finds the objects whose initializer may throw, in a program that catches exceptions, and declares the classes of the errors where there is one.</summary>
  private void DeclareInitializerErrors(KFile program) {
    if (!Catches(program))
      return;

    foreach (var container in this.AllContainers(this._file).Where(container => container.Type is not null))
      if (container.Statics.Any(member => MayThrow(member, container)))
        this._mayFail.Add(container);

    if (this._mayFail.Count == 0)
      return;

    this._initializerErrors = (this.ErrorClass(InitializerErrorName, "cause", IrExceptionClass.Reference, cause => [new IrStrConst(""), cause]),
      this.ErrorClass(MissingClassName, "message", IrType.String, message => [message]));
  }

  /// <summary>Whether a <c>catch</c> or a <c>runCatching</c> stands anywhere below a node.</summary>
  private static bool Catches(KNode node)
    => node is KTry { Catches.Count: > 0 } or KName { Name: "runCatching" } || KotlinAstWalker.Children(node).Any(Catches);

  /// <summary>A class derived from the library's <c>Exception</c> whose constructor hands the library's what it takes.</summary>
  private IrClassType ErrorClass(string name, string parameter, IrType taken, Func<IrExpr, IrExpr[]> handed) {
    var type = new IrClassType(this.TakeName(name)) { IsSealed = true };
    type.Inherit(IrExceptionClass.Exception, []);
    type.Define([]);
    var creator = new IrConstructor(this.TakeName(type.Name + ".ctor"));
    type.DefineMembers([creator], [], [], []);
    var (self, value) = (new IrLocal("this", IrType.Object(type)), new IrLocal(parameter, taken));
    var arguments = handed(new IrLocalRef(value));
    this._tupleConstructors.Add(new IrFunction(creator.Function, true, IrType.Void, [self, value], [],
      new IrBlock([new IrExprStmt(new IrCall(IrExceptionClass.Constructor(IrExceptionClass.Exception, arguments.Length).Function, IrType.Void, [new IrLocalRef(self), .. arguments]))])));
    this._types.Add(type);
    return type;
  }

  /// <summary>Whether a class is one of the two errors.</summary>
  private bool IsInitializerError(IrClassType type)
    => this._initializerErrors is { } errors && (ReferenceEquals(type, errors.Initializer) || ReferenceEquals(type, errors.Missing));

  /// <summary>
  /// The classes a catch clause of an <c>Error</c> selects: of one of the two its own, of <c>Error</c> and <c>LinkageError</c>,
  /// which both derive from, both; <see langword="null"/> for any other name, and in a module whose initializers cannot throw.
  /// </summary>
  private IrClassType[]? SelectedErrors(string name) => this._initializerErrors is not { } errors ? null : name switch {
    InitializerErrorName => [errors.Initializer],
    MissingClassName => [errors.Missing],
    "Error" or "LinkageError" => [errors.Initializer, errors.Missing],
    _ => null
  };

  /// <summary>
  /// The initializer of an object that may throw. Its flag is taken back where a statement throws, and a second
  /// one remembers the failure, so that a use of an initialized object tests one flag as before. An <c>Error</c> of the
  /// initializer of another object leaves as it is.
  /// </summary>
  private IrFunction FailingInitializer(Container container, IrGlobal flag, IrGlobal failed, ObjectInit init) {
    var errors = this._initializerErrors!.Value;
    IrStmt[] Failed(IrStmt leave) => [new IrGlobalAssign(flag, new IrConst(IrType.Bool, 0)), new IrGlobalAssign(failed, new IrConst(IrType.Bool, 1)), leave];
    var locals = init.Locals.Distinct().ToList();
    var name = "cause";
    for (var suffix = 2; locals.Any(local => local.Name == name); ++suffix)
      name = $"cause_{suffix}";

    var caught = new IrLocal(name, IrExceptionClass.Reference);
    return new IrFunction(init.Method.Function, true, IrType.Void, [], [.. locals, caught], new IrBlock([
      new IrIf(new IrGlobalRef(flag), new IrBlock([new IrReturn(null)]), null),
      new IrIf(new IrGlobalRef(failed), new IrBlock([new IrThrow(new IrNew(IrType.Object(errors.Missing), errors.Missing.Constructors[0],
        [new IrStrConst("Could not initialize class " + this.JvmName(container))]))]), null),
      new IrGlobalAssign(flag, new IrConst(IrType.Bool, 1)),
      new IrTry(new IrBlock([.. init.Statements]), [
        new IrCatch(errors.Initializer, null, null, new IrBlock(Failed(new IrRethrow()))),
        new IrCatch(errors.Missing, null, null, new IrBlock(Failed(new IrRethrow()))),
        new IrCatch(IrExceptionClass.Exception, caught, null, new IrBlock(Failed(new IrThrow(new IrNew(IrType.Object(errors.Initializer), errors.Initializer.Constructors[0], [new IrLocalRef(caught)])))))
      ], null)
    ]));
  }

  /// <summary>The name the JVM gives the class of a container: its package, then the names of the classes around it joined by <c>$</c>.</summary>
  private string JvmName(Container container) {
    var name = container.Name.Replace('.', '$');
    return this._packages.GetValueOrDefault(container.Name.Split('.')[0]) is { Length: > 0 } package ? package + "." + name : name;
  }

  /// <summary>The calls of the library that throw nothing where their arguments do not.</summary>
  private static readonly HashSet<string> _calmCalls = new(StringComparer.Ordinal) {
    "println", "print", "arrayOf", "listOf", "mutableListOf", "arrayListOf", "setOf", "mutableSetOf", "hashSetOf", "linkedSetOf", "emptyList", "emptySet", "emptyMap",
    "mapOf", "mutableMapOf", "hashMapOf", "linkedMapOf", "HashMap", "LinkedHashMap", "HashSet", "LinkedHashSet", "ArrayList", "StringBuilder", "Any"
  };

  /// <summary>
  /// Whether running a static of a container may throw, read from its syntax: everything may but literals, the statics of
  /// the container itself without a getter, locals, arithmetic that wraps, a division by a literal other than 0,
  /// comparisons, lambdas nobody calls here, and the calls of <see cref="_calmCalls"/>. A guess too many costs a
  /// <c>try</c>; one too few would let the exception out as it is.
  /// </summary>
  private bool MayThrow(KNode member, Container container) {
    var locals = new HashSet<string>(StringComparer.Ordinal);
    bool Own(string name) => locals.Contains(name) || container.Statics.Any(other => other is KProperty { Receiver: null, Getter: null, Delegate: null } property && property.Name == name);
    bool Any(IEnumerable<KNode?> nodes) => nodes.Any(node => node is not null && Throws(node));
    bool Throws(KNode node) {
      switch (node) {
        case KInteger or KFloat or KBoolean or KChar or KString or KNull or KLambda or KTypeRef or KFunction or KTypeAlias or KLocalFunction:
          return false;
        case KName { Name: var name }:
          return !Own(name);
        case KTemplate template:
          return Any(template.Parts);
        case KNamedArgument argument:
          return Throws(argument.Value);
        // An operator of a name the program declares may be its function.
        case KBinary { Operator: var op } when FunctionOf(op) is { } function && this._declaredMembers.Contains(function):
        case KPrefix { Operator: var sign } when this._declaredMembers.Contains(UnaryFunctionOf(sign)):
          return true;
        case KPrefix { Operator: "-" or "+" or "!" } prefix:
          return Throws(prefix.Operand);
        case KBinary { Operator: "/" or "%" } division:
          return division.Right is not (KInteger { Value: not 0 } or KFloat) || Throws(division.Left);
        case KBinary { Operator: "+" or "-" or "*" or "<" or "<=" or ">" or ">=" or "==" or "!=" or "===" or "!==" or "&&" or "||" or "shl" or "shr" or "ushr" or "and" or "or" or "xor" or "to" } binary:
          return Throws(binary.Left) || Throws(binary.Right);
        case KMember { Receiver: KName { Name: var type }, Safe: false, Name: "MAX_VALUE" or "MIN_VALUE" or "SIZE_BITS" or "SIZE_BYTES" }:
          return Scalar(type) is null;
        case KCall { Callee: KName { Name: var called } } call when this.TypeNamed(called) is null && !this.DeclaresFunction(called):
          if (_calmCalls.Contains(called) || _arrayFactories.ContainsKey(called))
            return Any(call.Arguments) || called is "ArrayList" or "HashMap" or "LinkedHashMap" or "HashSet" or "LinkedHashSet" or "StringBuilder" && call.Arguments.Count > 0;

          return !(called.EndsWith("Array", StringComparison.Ordinal) && Scalar(called[..^5]) is not null && call.Arguments is [KInteger] && call.Trailing is null);
        case KIf branch:
          return Any([branch.Condition, branch.Then, branch.Else]);
        case KBlock block:
          return Any(block.Statements);
        case KExpressionStatement statement:
          return Throws(statement.Expression);
        case KAssignment { Target: KName target, Operator: "=" or "+=" or "-=" or "*=" } assignment:
          return !Own(target.Name) || Throws(assignment.Value) || assignment.Operator != "=" && FunctionOf(assignment.Operator[..^1]) is { } combining && (this._declaredMembers.Contains(combining) || this._declaredMembers.Contains(combining + "Assign"));
        case KVariable variable:
          locals.Add(variable.Name);
          return variable.Initializer is { } initializer && Throws(initializer);
        case KInit init:
          return Throws(init.Body);
        case KProperty { Delegate: null } property:
          return property.Initializer is { } value && Throws(value);
        default:
          return true;
      }
    }

    return Throws(member);
  }

  /// <summary>
  /// The JVM's class of each exception of the IR's library that stands for one alone. The others stand for several:
  /// an index outside is one of three, an <c>IoError</c> and the plain <c>Exception</c> are whatever the source threw.
  /// </summary>
  private static readonly Dictionary<IrClassType, string> _jvmNames = new(ReferenceEqualityComparer.Instance) {
    [IrExceptionClass.ArithmeticException] = "ArithmeticException", [IrExceptionClass.OverflowException] = "NegativeArraySizeException",
    [IrExceptionClass.NullReferenceException] = "NullPointerException", [IrExceptionClass.InvalidCastException] = "ClassCastException",
    [IrExceptionClass.ArgumentException] = "IllegalArgumentException", [IrExceptionClass.FormatException] = "NumberFormatException",
    [IrExceptionClass.InvalidOperationException] = "IllegalStateException", [IrExceptionClass.NotSupportedException] = "UnsupportedOperationException",
    [IrExceptionClass.KeyNotFoundException] = "NoSuchElementException"
  };

  /// <summary>
  /// <c>e::class.simpleName</c> of an exception: the name of the class it has where the program runs. One whose class of
  /// the IR stands for several of the JVM's throws an <c>UnsupportedOperationException</c> that says so, not a wrong name.
  /// </summary>
  private IrExpr ThrownName(IrExpr exception, IrClassType type) {
    var value = this.Once(exception, "exception");
    var unknown = new IrThrowExpression(IrType.String, this.NewException(IrExceptionClass.NotSupportedException, "the class name of this exception is not known: several classes of the JVM are one here"));
    IrExpr name = unknown;
    // The base classes first, so that the test of the most derived class ends up outermost.
    foreach (var candidate in this.ExceptionOrder().Where(candidate => candidate.DerivesFrom(type)).Reverse()) {
      IrExpr? own = this._initializerErrors is { } errors && this.IsInitializerError(candidate) ? new IrStrConst(ReferenceEquals(candidate, errors.Initializer) ? InitializerErrorName : MissingClassName)
        : _jvmNames.TryGetValue(candidate, out var known) ? new IrStrConst(known)
        : this.ContainerOf(IrType.Object(candidate)) is { } container ? new IrStrConst(container.SimpleName)
        // An argument out of range is no IllegalArgumentException, which its base class stands for.
        : ReferenceEquals(candidate, IrExceptionClass.ArgumentOutOfRangeException) ? unknown
        : null;
      if (own is not null)
        name = ReferenceEquals(candidate, type) ? own : new IrConditional(new IrTypeTest(value, IrType.Object(candidate)), own, name);
    }

    return name;
  }

}
