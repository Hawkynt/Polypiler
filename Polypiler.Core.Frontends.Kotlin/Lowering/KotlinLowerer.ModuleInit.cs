using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The module's initializer (#2579): a property of the file, an object or a companion whose initializer
/// is not static - it creates an object, calls a method, reads a field, needs statements before it,
/// reads such a property, or calls a function that reads or writes a global (#4661) - is a global the
/// initializer of the module assigns, in source order, once every static global has its value (<c>IrModule.Initializer</c>, docs/reference/module-state.md).
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The statements of the module's initializer, in source order.</summary>
  private readonly List<IrStmt> _initialization = [];

  /// <summary>The locals the statements of the module's initializer declare.</summary>
  private readonly List<IrLocal> _initializationLocals = [];

  /// <summary>The globals the module's initializer assigns, which a static initializer cannot read.</summary>
  private readonly HashSet<IrGlobal> _initialized = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Whether a value has to be computed by the module's initializer rather than by a static initializer of its global:
  /// one the IR takes for no static initializer, such as <c>pow</c> or <c>exp</c> (#4226), is too, and one of an object
  /// that may throw (#3968), which has to throw at the first use of the object and not where the module is loaded; an array is made at the start as ever.
  /// So is one of an object that reads what may have changed by then (#4732).
  /// </summary>
  private bool NeedsInitializer(IrExpr value)
    => this._pending.Count > 0 || this.ReadsWhatMayChange(value) || this._initOwner is { } owner && this._mayFail.Contains(owner) && !value.Type.IsArray && !IrPurity.IsPure(value) || !IrVerifier.IsStaticInitializer(value) || IrTree.Nodes(value).Any(node => node is IrNew or IrMethodCall or IrFieldLoad or IrInvoke
      || node is IrGlobalRef { Global: var global } && this._initialized.Contains(global));

  /// <summary>
  /// Whether the value of a property of an object reads what may be another value at the first use of the object than where the
  /// module is loaded (#4732): a <c>var</c> outside of the object, or the elements of an array or a collection there. Its own
  /// statics nothing has written yet, unless statements of the object run before the property.
  /// A property of the file reads a <c>var</c> as the properties above it left it, which the module's initializer may assign (#4979).
  /// </summary>
  private bool ReadsWhatMayChange(IrExpr value) {
    if (this._initOwner is not { } owner)
      return this._initialization.Count > 0 && IrTree.Nodes(value).OfType<IrGlobalRef>().Any(read => read.Global.Mutability == IrGlobalMutability.Mutable);

    return IrTree.Nodes(value).OfType<IrGlobalRef>().Any(read => (this.FollowsStatements || !owner.StaticFields.Contains(read.Global))
      // The array itself as the value is the one array of its global, whatever it holds.
      && (read.Global.Mutability == IrGlobalMutability.Mutable || (read.Type.IsArray || read.Type.IsCollection) && !ReferenceEquals(read, value)));
  }

  /// <summary>
  /// The properties the initializer of the module or of their object assigns in source order (#4661): each whose own initializer
  /// calls a function that reads or writes a global, and each of the file below it that such a function names, which has no value
  /// before its place on the JVM. The functions are lowered after the properties, so an earlier round finds them
  /// (<see cref="FindAssignedInPlace"/>).
  /// </summary>
  public HashSet<KPosition> AssignedInPlace { get; init; } = [];

  /// <summary>The properties with a static initializer, in source order: the global or the constant that holds each, its place, and whether it is one of the file.</summary>
  private readonly List<(object Holder, IrExpr Value, KPosition At, bool OfFile)> _static = [];

  /// <summary>Adds the properties the lowered module shows to be assigned in place to <see cref="AssignedInPlace"/>.</summary>
  /// <param name="module">The module this lowering made.</param>
  /// <returns>Whether there are new ones, so that the files have to be lowered again.</returns>
  public bool FindAssignedInPlace(IrModule module) {
    var calling = this._static.Where(property => property.Holder is IrGlobal && CalledBy(IrTree.Nodes(property.Value)).Any()).ToList();
    if (calling.Count == 0)
      return false;

    var reached = IrVerifier.GlobalsReached(module);
    var functions = module.Functions.ToDictionary(function => function.Name);
    var before = this.AssignedInPlace.Count;
    foreach (var property in calling.Where(property => CalledBy(IrTree.Nodes(property.Value)).Any(call => reached.GetValueOrDefault(call) is { Count: > 0 }))) {
      this.AssignedInPlace.Add(property.At);
      if (property.OfFile) {
        var calls = CalledBy(IrTree.Nodes(property.Value)).ToList();
        var named = ConstantsFrom(calls, functions);
        named.UnionWith(module.Globals.Where(global => calls.Any(call => reached.GetValueOrDefault(call)?.Contains(global.Name) == true)));
        this.AssignedInPlace.UnionWith(this._static.SkipWhile(other => other.At != property.At).Where(other => other.OfFile && named.Contains(other.Holder)).Select(other => other.At));
      }
    }

    return this.AssignedInPlace.Count > before;
  }

  /// <summary>The functions expressions call.</summary>
  private static IEnumerable<string> CalledBy(IEnumerable<IrExpr> nodes) => nodes.Select(node => node switch {
    IrCall call => call.Function,
    IrMethodCall call => call.Method.Function,
    IrNew creation => creation.Constructor.Function,
    _ => null
  }).OfType<string>();

  /// <summary>The constants functions name, directly or through the functions they call.</summary>
  private static HashSet<object> ConstantsFrom(IEnumerable<string> called, Dictionary<string, IrFunction> functions) {
    var named = new HashSet<object>(ReferenceEqualityComparer.Instance);
    var seen = new HashSet<string>();
    var open = new Stack<string>(called);
    while (open.TryPop(out var name))
      if (seen.Add(name) && functions.TryGetValue(name, out var function)) {
        named.UnionWith(IrTree.Nodes(function.Body).OfType<IrConstRef>().Select(reference => reference.Constant));
        foreach (var callee in CalledBy(IrTree.Nodes(function.Body)))
          open.Push(callee);
      }

    return named;
  }

  /// <summary>
  /// Whether statements of the object being lowered run before the property that comes next (#3879): they read
  /// it at its zero and may write a <c>var</c>, whose own initializer has the last word, so its value is assigned
  /// in source order. Only a <c>const val</c> has its value from the start; an array is made once, at the start too.
  /// </summary>
  private bool FollowsStatements => this._initOwner is { } owner && this._objectInits.GetValueOrDefault(owner) is { Statements.Count: > 0 };

  /// <summary>
  /// The global of a property the module's initializer assigns: the statements before the value and the
  /// assignment join the initializer. An array global holds one array for its whole life, so it is created
  /// by its static initializer with the length of the array the value makes, which the initializer copies
  /// in - of a literal such as <c>doubleArrayOf(exp(1.0), 0.0)</c> the count of its elements (#4226); any
  /// other starts at its default.
  /// </summary>
  private IrGlobal InitializedGlobal(string name, IrType type, IrExpr value, KProperty property, IrVisibility visibility = IrVisibility.Public) {
    if (value is IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Type.Element.IsNumeric: true })
      value = new IrLocalRef(this.Bound(value, "table"));

    var statements = new List<IrStmt>();
    this.Flush(statements);
    IrGlobal global;
    if (type.IsArray) {
      var created = value is IrLocalRef { Local: var array } ? statements.OfType<IrDeclare>().FirstOrDefault(declare => declare.Local == array)?.Initializer switch {
        IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } literal => new IrNewArray(literal.Type, new IrConst(IrType.I32, literal.Arguments.Count)),
        var initializer => initializer as IrNewArray
      } : null;
      if (created is not { Type.Element.IsNumeric: true } || this.LengthValue(created.Length, statements) is not { } length)
        throw Refuse(KotlinFrontend.Function, property, $"the initializer of the property '{property.Name}' makes an array whose length is no constant, which the module's initializer cannot copy into its global");

      global = new IrGlobal(name, type, created with { Length = new IrConst(IrType.I32, length) }) { Visibility = visibility, IsVolatile = IsVolatile(property.Annotations) };
      statements.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void,
        [value, new IrConst(IrType.I32, 0), new IrGlobalRef(global), new IrConst(IrType.I32, 0), new IrArrayLength(value)])));
    } else {
      global = new IrGlobal(name, type, StartOf(type)) { Visibility = visibility, IsVolatile = IsVolatile(property.Annotations) };
      // A value that only throws is a statement: C# takes no throw for the right side of an assignment.
      statements.Add(value is IrThrowExpression thrown ? new IrThrow(thrown.Exception) : new IrGlobalAssign(global, value));
    }

    this.Initialize(statements);
    this._initialized.Add(global);
    return global;
  }

  /// <summary>What a global an initializer assigns holds until then: empty text, no value of a nullable, else the zero of its type.</summary>
  private static IrExpr? StartOf(IrType type) => type.IsString ? new IrStrConst("") : type.IsOptional ? new IrNone(type) : null;

  /// <summary>Statements of an initializer: of the object whose statics are being lowered (#3879), else of the module.</summary>
  private void Initialize(List<IrStmt> statements) {
    if (this._initOwner is { } owner) {
      var target = this.InitOf(owner);
      target.Statements.AddRange(statements);
      target.Locals.AddRange(this._locals);
      return;
    }

    this._initialization.AddRange(statements);
    this._initializationLocals.AddRange(this._locals);
  }

  /// <summary>
  /// The initializer of an object, a companion's class or an object with supertypes (#3879): a static
  /// method that runs the statements once, the first time the object is used - a read or a write of a
  /// static, a call of a function, its instance, or for a companion an instance of its class - as Kotlin
  /// initializes it. The flag is set before the statements, so a use while they run goes on with what
  /// is there, as on the JVM.
  /// </summary>
  private sealed class ObjectInit(IrMethod method) {

    public IrMethod Method { get; } = method;

    public List<IrStmt> Statements { get; } = [];

    public List<IrLocal> Locals { get; } = [];

    /// <summary>Whether the statements have run, a static of the class; made once the statics are lowered.</summary>
    public IrGlobal? Flag { get; set; }

    /// <summary>Whether the statements threw (#3968), a static of the class; <see langword="null"/> for an initializer that cannot throw.</summary>
    public IrGlobal? Failed { get; set; }
  }

  /// <summary>The initializers of the objects, by their container.</summary>
  private readonly Dictionary<Container, ObjectInit> _objectInits = new(ReferenceEqualityComparer.Instance);

  /// <summary>The container whose initializer the statics being lowered add their statements to; <see langword="null"/> for the module's.</summary>
  private Container? _initOwner;

  /// <summary>The names of the locals the initializer the statics are lowered into declares so far.</summary>
  private IEnumerable<string> InitLocalNames
    => (this._initOwner is { } owner ? this._objectInits.GetValueOrDefault(owner)?.Locals ?? [] : this._initializationLocals).Select(local => local.Name);

  /// <summary>The containers whose statics are lowered.</summary>
  private readonly HashSet<Container> _staticsLowered = new(ReferenceEqualityComparer.Instance);

  /// <summary>The initializer of a container, declared as a static method of its class at its first use.</summary>
  private ObjectInit InitOf(Container container) {
    if (this._objectInits.TryGetValue(container, out var made))
      return made;

    // A subclass names its own apart, so that it does not hide the one of its superclass.
    var method = new IrMethod(container.Base is null ? "kotlin_initialize" : $"kotlin_initialize_{container.Type!.Name}", this.TakeName($"{container.Type!.Name}.kotlin_initialize"), true);
    container.IrMethods.Add(method);
    return this._objectInits[container] = new ObjectInit(method);
  }

  /// <summary>
  /// Whether a container has an initializer to run: a class of the module with statements to run - or,
  /// before its statics are lowered, with a property or an <c>init</c> block that may give it some.
  /// </summary>
  private bool NeedsInit(Container owner)
    => owner.Type is not null && !ReferenceEquals(owner, this._file)
      && (this._objectInits.TryGetValue(owner, out var init) && init.Statements.Count > 0
        || !this._staticsLowered.Contains(owner) && owner.Statics.Any(member => member is KInit or KProperty { Receiver: null, Initializer: not null }));

  /// <summary>
  /// Whether the code being lowered runs only once a container is initialized: its own members do, but for
  /// those of a superclass of an object with supertypes, whose instance some targets make at load.
  /// </summary>
  private bool IsInitialized(Container container)
    => ReferenceEquals(this._container, container) && (ReferenceEquals(this._initOwner, container) || !this.IsSingletonBase(container));

  /// <summary>
  /// The calls that initialize a container before a use of it (#3879), none where nothing needs it: of its
  /// superclasses from the outermost in, whose statics the JVM initializes before a class's own, then its own.
  /// </summary>
  private List<IrStmt> RunInits(Container owner) {
    var runs = new List<IrStmt>();
    for (var used = owner; used is not null && !this.IsInitialized(used); used = used.Base)
      if (this.NeedsInit(used))
        runs.Insert(0, new IrExprStmt(new IrMethodCall(IrType.Void, this.InitOf(used).Method, null, [])));

    return runs;
  }

  /// <summary>A use of a container, after the initializers it needs (#3879).</summary>
  private IrExpr Initialized(Container owner, IrExpr use)
    => this.RunInits(owner) is { Count: > 0 } runs ? new IrBlockValue(new IrBlock(runs), use) : use;

  /// <summary>A store into a static of a container, after the initializers it needs (#3879).</summary>
  private IrStmt Initialized(Container owner, IrStmt store)
    => this.RunInits(owner) is { Count: > 0 } runs ? new IrBlock([.. runs, store]) : store;

  /// <summary>
  /// The flags of the initializers with statements, statics of their classes, made before the classes'
  /// members are defined. An initializer that gives pure values to the statics of its container alone,
  /// or none at all, joins the module's initializer instead: no use can observe when it runs, so the
  /// object needs no first-use guard and keeps no initializer of its own. It stands first there, as the
  /// initializer of a property of the file may reach the object through a function; a pure value reads
  /// no global, so nothing has to run before it.
  /// </summary>
  private void SealInits() {
    var guarded = this.GuardedInits();
    foreach (var (container, init) in this._objectInits.Where(pair => !guarded.Contains(pair.Value.Method) && PureInit(pair.Key, pair.Value)).ToList()) {
      this._initialization.InsertRange(0, init.Statements);
      container.IrMethods.Remove(init.Method);
      this._objectInits.Remove(container);
    }

    foreach (var (container, init) in this._objectInits.Where(pair => pair.Value.Statements.Count > 0)) {
      init.Flag = this.InitializerFlag(container, "kotlin_initialized");
      if (this._mayFail.Contains(container))
        init.Failed = this.InitializerFlag(container, "kotlin_failed");
    }
  }

  /// <summary>A private flag of an initializer, a static of its class that starts <c>false</c>.</summary>
  private IrGlobal InitializerFlag(Container container, string name) {
    var flag = new IrGlobal(this.TakeName($"{container.Type!.Name}.{name}"), IrType.Bool, new IrConst(IrType.Bool, 0)) {
      Mutability = IrGlobalMutability.Mutable, Visibility = IrVisibility.Private
    };
    this._globals.Add(flag);
    container.StaticFields.Add(flag);
    return flag;
  }

  /// <summary>The initializer methods a statement of the module already calls - a use lowered before the object's statics were sealed, which keeps its guard.</summary>
  private HashSet<IrMethod> GuardedInits() {
    var guarded = new HashSet<IrMethod>(ReferenceEqualityComparer.Instance);
    foreach (var statement in this._initialization.Concat(this._objectInits.Values.SelectMany(init => init.Statements)))
      foreach (var call in IrTree.Nodes(statement).OfType<IrMethodCall>())
        guarded.Add(call.Method);

    return guarded;
  }

  /// <summary>
  /// Whether an object's initializer can run where the module is loaded: it has no statements, or every
  /// statement gives a pure value - of the IR's own table, <see cref="IrPurity.IsPure(IrExpr)"/> - to a
  /// static of the container itself. It then writes the object's own values and nothing else, which no
  /// use can observe but the values; a read of mutable state, a call or any other statement keeps the
  /// object lazy.
  /// </summary>
  private static bool PureInit(Container container, ObjectInit init)
    => init.Statements.All(statement => statement is IrGlobalAssign { Global: var global, Value: var value }
      && container.StaticFields.Contains(global) && IrPurity.IsPure(value));

  /// <summary>
  /// The functions of the initializers of the objects: <c>if (flag) return; flag = true;</c> and the
  /// statements, with a flag of the class; one without statements returns at once, and one that may
  /// throw is <see cref="FailingInitializer"/> (#3968).
  /// </summary>
  private IEnumerable<IrFunction> ObjectInitializers() {
    foreach (var (container, init) in this._objectInits) {
      if (init.Flag is not { } flag) {
        yield return new IrFunction(init.Method.Function, true, IrType.Void, [], [], new IrBlock([new IrReturn(null)]));
        continue;
      }

      if (init.Failed is { } failed) {
        yield return this.FailingInitializer(container, flag, failed, init);
        continue;
      }

      yield return new IrFunction(init.Method.Function, true, IrType.Void, [], [.. init.Locals.Distinct()], new IrBlock([
        new IrIf(new IrGlobalRef(flag), new IrBlock([new IrReturn(null)]), null),
        new IrGlobalAssign(flag, new IrConst(IrType.Bool, 1)),
        .. init.Statements,
        .. init.Statements[^1] is IrThrow ? (IrStmt[])[] : [new IrReturn(null)]
      ]));
    }
  }

  /// <summary>The globals of the <c>const val</c>s of the objects and companions, whose value a length of an array may be computed from.</summary>
  private readonly HashSet<IrGlobal> _constantGlobals = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The value of the length of an array computed from constants alone - a number, a <c>const val</c>, a temporary of one, and
  /// <c>+</c>, <c>-</c>, <c>*</c> of them as <c>Int</c> wraps (#2702); <see langword="null"/> for any other.
  /// </summary>
  private int? LengthValue(IrExpr length, List<IrStmt> statements) => length switch {
    IrConst { Type.Kind: IrTypeKind.I32 } constant => (int)constant.Value,
    IrConstRef { Constant: { Type.Kind: IrTypeKind.I32, Values: [var value] } } => (int)value,
    IrGlobalRef { Global: { Initializer: IrConst { Type.Kind: IrTypeKind.I32 } constant } global } when this._constantGlobals.Contains(global) => (int)constant.Value,
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary when this.LengthValue(binary.Left, statements) is { } left && this.LengthValue(binary.Right, statements) is { } right
      => binary.Op switch { IrBinaryOp.Add => unchecked(left + right), IrBinaryOp.Subtract => unchecked(left - right), _ => unchecked(left * right) },
    // The temporary the length was evaluated into once, before the array.
    IrLocalRef { Local: var local } when statements.OfType<IrDeclare>().FirstOrDefault(declare => declare.Local == local)?.Initializer is { } initializer => this.LengthValue(initializer, statements),
    _ => null
  };

  /// <summary>The module's initializer, a private function nothing calls; <see langword="null"/> where no property needs one.</summary>
  private IrFunction? ModuleInitializer()
    => this._initialization.Count == 0 ? null
      : new IrFunction(this.TakeName("kotlin_initialize"), false, IrType.Void, [], [.. this._initializationLocals.Distinct()], new IrBlock(this._initialization));
}
