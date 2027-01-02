using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>A construct outside the imported subset, refused with a diagnostic at its place.</summary>
internal sealed class KotlinRefusal(DiagnosticDescriptor descriptor, KPosition at, string message) : Exception(message) {

  public DiagnosticDescriptor Descriptor { get; } = descriptor;

  public KPosition At { get; } = at;

}

/// <summary>
/// Lowers a parsed Kotlin file to the IR: the functions and properties of the file in two passes -
/// the signatures first, so that a function may call one declared after it, then the bodies. Every
/// construct is lowered with Kotlin's meaning: an expression has the Kotlin type of its operands
/// (<c>Byte + Byte</c> is an <c>Int</c>, <c>Int + Long</c> a <c>Long</c>), and where the IR's
/// operation means something else the lowering says what Kotlin does - the signed quotient and
/// remainder go through a function of the module that gives the smallest value divided by -1 (and 0
/// as its remainder) where the IR's division would trap.
/// </summary>
internal sealed partial class KotlinLowerer(IReadOnlyList<string> files, string moduleName, IReadOnlyList<KTypeRef>? instances = null) {

  private readonly List<Diagnostic> _diagnostics = [];

  /// <summary>The names the files import.</summary>
  private IReadOnlyList<string> _imports = [];

  /// <summary>The scope of the imports of each source: the nested types its imports name, by their simple names (#4320).</summary>
  private IReadOnlyList<Container> _importScopes = [];

  /// <summary>The source of what is being lowered, whose imports its names are read with.</summary>
  private int _source;

  /// <summary>The name of the module: the file's, with <c>Kt</c> after it where a class of the file has it, as Kotlin names the class of a file.</summary>
  private string _moduleName = moduleName;

  /// <summary>The functions of the file.</summary>
  private Dictionary<string, List<Signature>> _functions => this._file.Functions;

  /// <summary>The properties of the file.</summary>
  private Dictionary<string, Property> _properties => this._file.Properties;
  private readonly List<IrFunction> _lowered = [];
  private readonly List<IrModuleConst> _constants = [];
  private readonly List<IrGlobal> _globals = [];
  private readonly Dictionary<string, IrFunction> _helpers = new(StringComparer.Ordinal);
  private readonly HashSet<string> _irNames = new(StringComparer.Ordinal);

  /// <summary>The names of the properties of the file, taken before those of the functions, as a property keeps its Kotlin name.</summary>
  private readonly Dictionary<KProperty, string> _reserved = new(ReferenceEqualityComparer.Instance);

  /// <summary>What the lowering refused, in source order; empty when the file is in the subset.</summary>
  public IReadOnlyList<Diagnostic> Diagnostics => this._diagnostics;

  /// <summary>A function of the file, an object or a class: its name in the IR, its parameters, their defaults and its result.</summary>
  private sealed record Signature(string Name, string IrName, IReadOnlyList<IrType> Parameters, IReadOnlyList<KExpression?> Defaults, IrType Result, bool IsPublic, KFunction Declaration) {

    /// <summary>The type of the result: where <see cref="Infer"/> is set, inferred from the expression body when first read.</summary>
    public IrType Result {
      get {
        if (this.Infer is { } infer) {
          field = infer(this);
          this.Infer = null;
        }

        return field;
      }
      init;
    } = Result;

    /// <summary>The inference of the result of an expression body without a declared type, until it has run.</summary>
    public Func<Signature, IrType>? Infer { get; set; }

    /// <summary>The file, object or class it is declared in.</summary>
    public Container Owner { get; init; } = null!;

    /// <summary>What it is.</summary>
    public Callable Kind { get; init; } = Callable.Function;

    /// <summary>The method of a class it is the body of.</summary>
    public IrMethod? Method { get; init; }

    /// <summary>The constructor of a class it is the body of.</summary>
    public IrConstructor? Creator { get; init; }

    /// <summary>The type of the receiver of an extension.</summary>
    public IrType? Receiver { get; init; }

    /// <summary>The class an extension is declared in, whose instance is its second receiver, the dispatch receiver (#4301); <see langword="null"/> for one of the file or an object.</summary>
    public Container? Dispatch { get; init; }

  }

  /// <summary>A static property: of the file and the module object a constant of the module or a global, of another object or a companion a static field.</summary>
  private sealed record Property(IrType Type, IrModuleConst? Constant, IrGlobal? Global, bool Mutable) {

    /// <summary>Whether it is private to its container.</summary>
    public bool IsPrivate { get; init; }

    /// <summary>Whether only its container assigns it: <c>private set</c> (#3568).</summary>
    public bool PrivateSetter { get; init; }

    /// <summary>The function of the getter of a <c>val</c> computed on each read, which has neither a constant nor a global.</summary>
    public Signature? Getter { get; init; }

    /// <summary>The function of the setter of a <c>var</c> without a backing field, which every store calls (#2566).</summary>
    public Signature? Setter { get; init; }

  }

  private void Report(DiagnosticDescriptor descriptor, KPosition at, string message)
    => this._diagnostics.Add(Diagnostic.Create(descriptor, new SourceRange(files[at.Source], at.Line, at.Column, at.Line, at.Column), message));

  private static KotlinRefusal Refuse(DiagnosticDescriptor descriptor, KNode node, string message) => new(descriptor, node.At, message);

  /// <summary>Lowers files together: their declarations are those of one file, in the order of the files.</summary>
  /// <param name="parsed">The parsed files, in the order of the names the lowerer has.</param>
  /// <returns>The module; meaningful only where <see cref="Diagnostics"/> is empty.</returns>
  public IrModule Lower(IReadOnlyList<KFile> parsed) {
    // The objects with supertypes are read last: their classes are known by reference, which the rewriting of inner classes copies.
    parsed = Closeables([.. this.Innered(this.WithSaxExceptions([.. parsed.Select(Undelegated)])).Select(this.Singled)]);
    this.FindUnorderedHashes(parsed);
    foreach (var file in parsed)
      foreach (var declaration in file.Declarations)
        if (declaration switch { KClass type => type.Name, KObject single => single.Name, _ => null } is { } name)
          this._packages.TryAdd(name, file.Package);
    var kotlin = parsed.Count == 1 ? parsed[0]
      : new KFile(parsed[0].Package, [.. parsed.SelectMany(file => file.Imports).Distinct(StringComparer.Ordinal)], [.. parsed.SelectMany(file => file.Declarations)]);
    this._program = kotlin;
    this._container = this._file;
    this._imports = kotlin.Imports;
    this._declaresRandom = kotlin.Declarations.Any(declaration => declaration is KClass { Name: "Random" } or KObject { Name: "Random" } or KFunction { Name: "Random", Receiver: null });
    if (kotlin.Declarations.Any(declaration => declaration is KClass { Name: var name } && name == this._moduleName
        || declaration is KObject { Companion: false, Name: var named, Supertypes.Count: > 0 } && named == this._moduleName))
      this._moduleName += "Kt";

    this.TakeName(this._moduleName);
    foreach (var property in kotlin.Declarations.OfType<KProperty>().Where(property => property.Receiver is null))
      this._reserved.TryAdd(property, this.TakeName(property.Name));

    this.DeclareTypes(kotlin.Declarations, this._file);
    this._importScopes = [.. parsed.Select(this.ImportScope)];
    this._extensionImports = [.. parsed.Select(this.ImportedMembers)];
    this._declaredMembers = MemberNames(kotlin.Declarations).ToHashSet(StringComparer.Ordinal);
    this.DeclareLocalClasses(kotlin.Declarations, this._file);
    this.DeclareInstances(instances ?? []);
    this.Inherit(this._file);
    foreach (var declaration in kotlin.Declarations.Where(declaration => declaration is not (KClass or KObject)))
      this.Guard(declaration, () => this.Declare(declaration));

    this.DeclareFields(this._file);
    foreach (var container in this._file.Nested.Values)
      this.DeclareFunctions(container);

    this.Implement(this._file);
    this.CheckDeclaredKeys();
    this.DeclareSingletons(this._file);
    this.MakeSingletons();

    this.FindWritten(kotlin);
    this.FindSortedMapEscapes(kotlin);
    this.FindEarlierOperands(kotlin, []);
    this.DeclareInitializerErrors(kotlin);
    this.LowerConstantsFirst(kotlin.Declarations);
    foreach (var declaration in kotlin.Declarations)
      if (((declaration as KClass)?.Name ?? (declaration as KObject)?.Name) is { } named)
        this._topLevel.TryAdd(named, declaration);

    foreach (var declaration in kotlin.Declarations)
      this.LowerStaticsOf(declaration);

    this.SealInits();
    this.PlanDefaults();
    this.DefineMembers(this._file);
    var signatures = this.AllContainers(this._file).SelectMany(container => container.Functions.Values.Concat(container.Methods.Values).SelectMany(overloads => overloads)
      // A class refused after the type of a field needed its constructor has one, but not the fields it stores into.
      .Concat(container is { Constructor: { } constructor, Failed: false } ? [constructor] : [])).Concat(this._bodies)
      .Concat(this._extensions.Values.SelectMany(overloads => overloads)).Concat(this._extensionProperties.Values.SelectMany(overloads => overloads))
      // An object expression declares its class while a function is lowered, and lowers its members then.
      .ToList();
    foreach (var signature in signatures)
      this.Guard(signature.Declaration, () => this._lowered.Add(this.LowerFunction(signature)));

    foreach (var overload in this._overloads)
      this.Guard(overload.Of.Declaration, () => this._lowered.Add(this.LowerOverload(overload)));

    this._lowered.AddRange(this.ObjectInitializers());

    this.DefineValues();
    this.PublishEnumProperties();
    var initializer = this.ModuleInitializer();
    var (casing, tables) = this.CaseMappingPart();
    return new IrModule(this._moduleName, [.. this._lowered, .. this._helpers.Values, .. casing, .. this._tupleConstructors, .. initializer is null ? [] : (IrFunction[])[initializer]], [.. this._constants, .. tables]) {
      Globals = this._globals, Types = this._types, Initializer = initializer?.Name,
      Caveats = this._identityHashOrder ? [KotlinFrontend.IdentityHashOrder] : []
    };
  }

  /// <summary>Runs a step of the lowering, a refusal reported where it stands.</summary>
  private void Guard(KNode node, Action step) {
    var outer = this.EnterSource(node);
    try {
      step();
    } catch (KotlinRefusal refusal) {
      this.Report(refusal.Descriptor, refusal.At, refusal.Message);
    } finally {
      this._source = outer;
    }
  }

  /// <summary>Makes the source a node's names are read in the current one; one the lowering made without a position stays in the source around it.</summary>
  /// <returns>The source before, for the caller to put back.</returns>
  private int EnterSource(KNode node) {
    var outer = this._source;
    var named = ((node as KExpressionStatement)?.Expression ?? node) is KCall call ? call.Callee.NamedIn : node.NamedIn;
    this._source = named ?? (node.At.Line > 0 ? node.At.Source : outer);
    return outer;
  }

  /// <summary>A name of the IR no function, constant or global of the module has yet.</summary>
  private string TakeName(string wanted) {
    var name = wanted;
    for (var suffix = 2; !this._irNames.Add(name); ++suffix)
      name = $"{wanted}_{suffix}";

    return name;
  }

  private void Declare(KDeclaration declaration) {
    switch (declaration) {
      case KUnsupportedDeclaration unsupported:
        throw Refuse(KotlinFrontend.Type, unsupported, $"the {unsupported.Kind} '{unsupported.Name}' is outside the imported subset");
      case KTypeAlias alias when this.CyclicAliases.Contains(alias.Name):
        throw Refuse(KotlinFrontend.Type, alias, $"the typealias '{alias.Name}' stands for itself");
      case KFunction function:
        this.DeclareFunction(function, this._file, instance: false);
        break;
      case KProperty { Receiver: not null } property:
        this.DeclareExtensionProperty(property, this._file);
        break;
    }
  }

  /// <summary>
  /// A property of the file: <c>const val</c> and a <c>val</c> of a constant number, truth value or
  /// string, or of an array of constants nothing writes, is a constant of the module; anything else is
  /// a global with its initializer, initialised in source order.
  /// </summary>
  private void LowerProperty(KProperty property, Container container) {
    if (container.Properties.ContainsKey(property.Name))
      throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' is declared twice");

    if (property is { Getter: { } getter, Setter: null, Mutable: false, Initializer: null } && (getter.Body is not null || getter.Expression is not null)) {
      this.StaticGetter(property, getter, container);
      return;
    }

    if (IsComputedVar(property)) {
      this.StaticAccessors(property, container);
      return;
    }

    var type = property.Type is { } declared ? this.TypeOf(declared) : null;
    if (property.Initializer is null && type is not null && container.Type is not null && container.Statics.OfType<KInit>().Any(init => Assigns(init, property.Name))) {
      this.InitAssignedProperty(property, container, type);
      return;
    }

    if (property.Initializer is null)
      throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' has no initializer");

    // kotlinc refuses @Volatile on a val, which a constant would hide.
    if (IsVolatile(property.Annotations) && !property.Mutable)
      throw Refuse(KotlinFrontend.Type, property, $"the val '{property.Name}' is @Volatile, which only a var may be");

    var isPrivate = property.Modifiers.Contains("private");
    this.BeginFunction(null);
    // The locals of every property the module's initializer computes share its function.
    this._localNames.UnionWith(this.InitLocalNames);
    this._container = container;
    var value = this.Expression(property.Initializer, type);
    var isChar = property.Type is { } written ? Unqualified(written.Name) == "Char" : this.IsChar(value);
    type ??= value.Type;
    value = this.Coerce(value, type, property.Initializer);
    var irName = container.Type is { } owner ? this.TakeName($"{owner.Name}.{property.Name}")
      : this._reserved.GetValueOrDefault(property) ?? this.TakeName(property.Name);
    var isConst = property.Modifiers.Contains("const");
    var initialized = this.AssignedInPlace.Contains(property.At) || this.NeedsInitializer(value) || !isConst && !type.IsArray && this.FollowsStatements;
    if (container.Type is null && !property.Mutable && !initialized && this.ConstantOf(irName, type, value, property.Name) is { } constant) {
      // A const val is a constant of the language, any other val a value its callers read where they run (#2601).
      constant = constant with { IsPublic = !isPrivate && !container.IsPrivate, IsValue = !isConst };
      this._constants.Add(constant);
      if (!isConst)
        this._static.Add((constant, value, property.At, true));

      if (isChar)
        this._charStatics.Add(constant);

      container.Properties[property.Name] = new Property(type, constant, null, false) { IsPrivate = isPrivate };
      return;
    }

    // A static field of a class or an object: as visible as the property, private in a private companion object; a val that
    // nothing assigns later read-only, a const val of a number, a truth value or a string a constant (#2601).
    var mutability = property.Mutable || initialized ? IrGlobalMutability.Mutable
      : isConst && value is IrConst { Type.IsNumeric: true } or IrConst { Type.Kind: IrTypeKind.Bool } or IrStrConst ? IrGlobalMutability.Constant
      : IrGlobalMutability.ReadOnly;
    var visibility = isPrivate || this._privateStatics.Contains(property) ? IrVisibility.Private : IrVisibility.Public;
    var global = initialized ? this.InitializedGlobal(irName, type, value, property, visibility) : new IrGlobal(irName, type, value) { Mutability = mutability, Visibility = visibility, IsVolatile = IsVolatile(property.Annotations) };
    if (property.Modifiers.Contains("const"))
      this._constantGlobals.Add(global);

    if (!initialized)
      this._static.Add((global, value, property.At, container.Type is null));

    if (isChar)
      this._charStatics.Add(global);

    this._globals.Add(global);
    container.StaticFields.Add(global);
    container.Properties[property.Name] = new Property(type, null, global, property.Mutable) {
      IsPrivate = isPrivate, PrivateSetter = property.Setter?.Modifiers.Contains("private") == true
    };
  }

  /// <summary>
  /// A <c>val</c> of the file or an object with a getter and no backing field, <c>val x: Int get() = …</c>:
  /// a function of its container, named after it, that every read calls.
  /// </summary>
  private void StaticGetter(KProperty property, KAccessor getter, Container container) {
    if (property.Type is null && getter.Expression is null)
      throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' has a getter with a block body and no declared type");

    var function = new KFunction(HiddenMark + property.Name, [], property.Type, getter.Body, getter.Expression) {
      // Of the file private, which no entry point of the module is; of an object as visible as the property.
      At = getter.At, Modifiers = ReferenceEquals(container, this._file) || property.Modifiers.Contains("private") ? ["private"] : []
    };
    this.DeclareFunction(function, container, instance: false, stem: "get_" + property.Name);
    var signature = container.Functions[function.Name][0];
    container.Properties[property.Name] = new Property(signature.Result, null, null, false) { IsPrivate = property.Modifiers.Contains("private"), Getter = signature };
  }

  /// <summary>
  /// Whether a property is a <c>var</c> of a declared type without a backing field, a getter and a setter
  /// with bodies and no initializer - what a delegated property is written out to (#2566).
  /// </summary>
  private static bool IsComputedVar(KProperty property)
    => property is { Mutable: true, Initializer: null, Type: not null, Getter: { } getter, Setter: { } setter }
      && (getter.Body is not null || getter.Expression is not null) && (setter.Body is not null || setter.Expression is not null);

  /// <summary>
  /// A computed <c>var</c> of the file or an object (<see cref="IsComputedVar"/>): its getter a function as
  /// <see cref="StaticGetter"/> makes, its setter a function of its container that takes the value, named
  /// <c>set_x</c>, which every store calls.
  /// </summary>
  private void StaticAccessors(KProperty property, Container container) {
    var setter = property.Setter!;
    this.StaticGetter(property, property.Getter!, container);
    var modifiers = ReferenceEquals(container, this._file) || property.Modifiers.Contains("private") ? new List<string> { "private" } : [];
    var parameter = new KParameter(setter.Parameter ?? "value", property.Type, null) { At = setter.At };
    var function = new KFunction(HiddenMark + "set_" + property.Name, [parameter], new KTypeRef("Unit", [], false) { At = setter.At }, setter.Body, setter.Expression) { At = setter.At, Modifiers = modifiers };
    this.DeclareFunction(function, container, instance: false, stem: "set_" + property.Name);
    container.Properties[property.Name] = container.Properties[property.Name] with { Mutable = true, Setter = container.Functions[function.Name][0] };
  }

  /// <summary>The constant of the module a value is, or <see langword="null"/> for a value that is computed.</summary>
  private IrModuleConst? ConstantOf(string name, IrType type, IrExpr value, string declared) => value switch {
    IrConst constant when type.IsNumeric || type == IrType.Bool => new IrModuleConst(name, type, [constant.Value]),
    IrStrConst text => IrModuleConst.OfStrings(name, IrType.String, [text.Value]),
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } array when array.Arguments.All(element => element is IrConst) && type.Element is { IsNumeric: true } or { Kind: IrTypeKind.Bool }
      && !this._written.Contains(declared)
      => new IrModuleConst(name, type, [.. array.Arguments.Cast<IrConst>().Select(element => element.Value)]),
    _ => null
  };

  /// <summary>The names of the properties of the file that some function stores into an element of, which makes them no table.</summary>
  private readonly HashSet<string> _written = new(StringComparer.Ordinal);

  /// <summary>
  /// The properties that are no table: an array the file writes an element of or uses as a value
  /// anywhere but in an index, its size, its indices or as the range of a for loop.
  /// </summary>
  private void FindWritten(KFile kotlin) {
    var properties = kotlin.Declarations.OfType<KProperty>().Concat(this.AllContainers(this._file).Where(container => container.Type is null).SelectMany(container => container.Statics.OfType<KProperty>()))
      .Where(property => property.Receiver is null).Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
    var holders = this.AllContainers(this._file).Where(container => container.Type is null).Select(container => container.Name).ToHashSet(StringComparer.Ordinal);
    // The property an expression names: T, or Tables.T of an object whose properties are the module's (#4810).
    string? Named(KNode? node) => node switch {
      KName name when properties.Contains(name.Name) => name.Name,
      KMember { Receiver: KName { Name: var holder } } member when properties.Contains(member.Name) && holders.Contains(holder) => member.Name,
      _ => null
    };
    foreach (var (node, parent) in WithMembers(kotlin)) {
      var written = node switch {
        KAssignment { Target: KIndex target } => Named(target.Receiver),
        KPrefix { Operator: "++" or "--", Operand: KIndex before } => Named(before.Receiver),
        KPostfix { Operator: "++" or "--", Operand: KIndex after } => Named(after.Receiver),
        _ when parent is KIndex index && ReferenceEquals(index.Receiver, node)
          || parent is KMember { Name: "size" or "indices" or "lastIndex" } member && ReferenceEquals(member.Receiver, node)
          || parent is KFor loop && ReferenceEquals(loop.Range, node) => null,
        _ => Named(node)
      };
      if (written is not null)
        this._written.Add(written);
    }
  }

  /// <summary>
  /// A function: its parameters are values, so a parameter is never written; its body lowered with a
  /// scope of its own. An expression body is the return of its value.
  /// </summary>
  private IrFunction LowerFunction(Signature signature) {
    var outer = this.EnterSource(signature.Declaration);
    try {
      return this.LowerBody(signature);
    } finally {
      this._source = outer;
    }
  }

  /// <summary>A function lowered in the source it is declared in.</summary>
  private IrFunction LowerBody(Signature signature) {
    var function = signature.Declaration;
    var (parameters, own) = this.BindFunction(signature);
    var copied = this._copies.ToList();
    var body = new List<IrStmt>();
    if (signature.Method is { Dispatch: IrDispatch.Abstract }) {
      // The signature of an abstract member, which nothing calls: its body is empty.
    } else if (signature.Method is { } without && this._unimplemented.Contains(without)) {
      body.Add(new IrThrow(this.NewException(IrExceptionClass.InvalidOperationException, $"The abstract {without.Name} has no body.")));
    } else if (signature.Kind == Callable.Constructor) {
      this.ConstructorBody(signature.Owner, this._this!, own, body);
    } else if (function.Expression is { } expression) {
      if (signature.Result == IrType.Void) {
        this.ExpressionStatement(expression, body);
      } else {
        this.Return(expression, body);
      }
    } else {
      this.Block(function.Body!, body);
      if (signature.Result != IrType.Void && !Terminates(body))
        throw Refuse(KotlinFrontend.Control, function, $"the function '{function.Name}' can reach its end without a return");
    }

    if (copied.Count > 0) {
      // The copies of the values taken by reference, written back on every way out of the body.
      var attempt = new IrTry(new IrBlock([.. body]), [], new IrBlock([.. copied.Select(pair => (IrStmt)new IrRefStore(pair.Reference, new IrLocalRef(pair.Copy)))]));
      body = [.. copied.Select(pair => (IrStmt)new IrDeclare(pair.Copy, new IrRefLoad(pair.Reference))), attempt];
    }

    body.InsertRange(0, this._flags.Select(flag => (IrStmt)new IrDeclare(flag, new IrConst(IrType.Bool, 0))));
    var isPublic = signature.IsPublic && signature.Owner is { IsPrivate: false };
    return new IrFunction(signature.IrName, isPublic, signature.Result, parameters, [.. this._locals], this.Synchronized(signature, new IrBlock(body))) {
      Defaults = isPublic ? this._constantDefaults.GetValueOrDefault(signature) ?? [] : []
    };
  }

  /// <summary>The parameters of the function being lowered taken by reference, each with the local the body works on (#2695).</summary>
  private readonly List<(IrLocal Reference, IrLocal Copy)> _copies = [];

  /// <summary>The functions whose result is being inferred, outermost first: one met again is a recursion.</summary>
  private readonly List<Signature> _inferring = [];

  /// <summary>
  /// The result type of an expression body without a declared one: the type of the expression,
  /// lowered aside in a function of its own and forgotten. A function whose expression needs its own
  /// result, directly or through others, is refused, as kotlinc refuses it.
  /// </summary>
  private IrType Inferred(Signature signature) {
    var function = signature.Declaration;
    if (this._inferring.Any(other => ReferenceEquals(other, signature)))
      throw Refuse(KotlinFrontend.Function, function, $"the function '{function.Name}' has an expression body without a declared result type that needs its own result, which kotlinc refuses as well");

    this._inferring.Add(signature);
    try {
      IrType type = IrType.Void;
      this.Aside(() => {
        this.BindFunction(signature);
        type = this.Probe(() => {
          // Of a value and Unit the result is an Any, which is no value of the subset: the function is a statement alone.
          if (function.Expression is KIf { Else: { } otherwise } conditional && new[] { conditional.Then, otherwise }.Any(branch => Last(branch) is { } last && this.GivesUnit(last)))
            return IrType.Void;

          // The body that is the name Unit is lowered where its value is dropped, so a declaration of
          // that name answers first; what no declaration answers stands for Unit.
          var unit = function.Expression is KName { Name: "Unit" };
          var dropping = this._dropping;
          this._dropping = unit;
          try {
            var value = this.Expression(function.Expression!, null);
            if (this.IsChar(value))
              this._charResults.Add(signature);

            return ReferenceEquals(value, Unit) ? IrType.Void : value.Type;
          } finally {
            this._dropping = dropping;
          }
        });
      });
      return type;
    } finally {
      this._inferring.RemoveAt(this._inferring.Count - 1);
    }
  }

  /// <summary>The functions without a declared result type whose expression body is a <c>Char</c>.</summary>
  private readonly HashSet<Signature> _charResults = new(ReferenceEqualityComparer.Instance);

  /// <summary>Starts a function: the receiver and the parameters in scope, all of them and its own.</summary>
  private (List<IrLocal> Parameters, List<IrLocal> Own) BindFunction(Signature signature) {
    var function = signature.Declaration;
    this.BeginFunction(signature);
    this._container = signature.Owner;
    var parameters = new List<IrLocal>();
    if (signature.Kind is Callable.Constructor or Callable.Getter or Callable.DefaultMethod || signature.Method is { IsStatic: false }) {
      this._this = this.NewLocal("this", ReferenceOf(signature.Owner), declare: false);
      parameters.Add(this._this);
    } else if (signature.Kind == Callable.EnumMethod) {
      this._this = this.NewLocal("this", IrType.Enum(signature.Owner.Enum!), declare: false);
      parameters.Add(this._this);
    } else if (signature.Kind == Callable.Extension) {
      if (signature.Dispatch is { } dispatch) {
        this._dispatch = this.NewLocal("dispatch", dispatch.Enum is { } enumeration ? IrType.Enum(enumeration) : ReferenceOf(dispatch), declare: false);
        parameters.Add(this._dispatch);
      }

      this._this = this.NewLocal("this", signature.Receiver!, declare: false);
      this.MarkChar(this._this, function.Receiver);
      parameters.Add(this._this);
      this._extending = true;
      this._extended = this.ContainerOf(signature.Receiver!);
    }

    var own = new List<IrLocal>();
    this._copies.Clear();
    var byReference = this._referenceParameters.GetValueOrDefault(signature);
    for (var index = 0; index < function.Parameters.Count; ++index) {
      var parameter = function.Parameters[index];
      if (byReference?.Contains(parameter.Name) == true) {
        // A value of the function around that a local function assigns: the variable by reference, the body on a copy.
        var reference = this.NewLocal(parameter.Name + "Ref", signature.Parameters[index], declare: false) with { Mode = IrLocalMode.Ref };
        var copy = this.NewLocal(parameter.Name, signature.Parameters[index]);
        this.MarkChar(copy, parameter.Type);
        this._copies.Add((reference, copy));
        this.Scope.Add(parameter.Name, new Variable(copy, true));
        own.Add(reference);
        continue;
      }

      var local = this.NewLocal(parameter.Name, signature.Parameters[index], declare: false);
      // A parameter declared Char is a character, whose distance to another is an Int (#2703).
      this.MarkChar(local, parameter.Type);
      this.Scope.Add(parameter.Name, this.ConstructorVariable(local, signature.Kind == Callable.Constructor ? signature.Owner.Class?.Constructor?.ElementAtOrDefault(index) : null));
      own.Add(local);
    }

    parameters.AddRange(own);
    // A local function calls itself with the values it reads, which are its own parameters.
    if (this._localFunctions.TryGetValue(function, out var itself))
      foreach (var called in itself.Calls.Append(itself))
        this.Scope.AddFunction(called.Signature.Name, called with { Captures = [.. called.Captures.Select(capture => (capture.Parameter, capture.Parameter))] });

    return (parameters, own);
  }

  /// <summary>
  /// The body of a function, held under the monitor of its receiver where the function is <c>@Synchronized</c> and a member
  /// of a class (#2362), as kotlinc's <c>ACC_SYNCHRONIZED</c> holds it (JLS §8.4.3.6). A synchronized function without an
  /// instance keeps its body; its declaration warned that the lock is dropped.
  /// </summary>
  private IrBlock Synchronized(Signature signature, IrBlock body)
    => IsSynchronized(signature.Declaration.Annotations) && signature.Method is { IsStatic: false } && this._this is { Type.IsObject: true } receiver
      ? new IrBlock([new IrMonitor(new IrLocalRef(receiver), body)]) : body;

  /// <summary>
  /// Whether statements never complete normally: they end with a return, a throw, an infinite loop
  /// without a break, or an <c>if</c> whose both branches never complete.
  /// </summary>
  private static bool Terminates(IReadOnlyList<IrStmt> statements) => statements.Count > 0 && statements[^1] switch {
    IrReturn or IrThrow or IrRethrow => true,
    IrIf { Else: { } otherwise } conditional => Terminates(conditional.Then.Statements) && Terminates(otherwise.Statements),
    IrTry attempt => Terminates(attempt.Body.Statements) && attempt.Catches.All(clause => Terminates(clause.Body.Statements)),
    IrWhile { Condition: IrConst { Value: 1 } } loop => !Breaks(loop.Body),
    IrDoWhile { Condition: IrConst { Value: 1 } } loop => !Breaks(loop.Body),
    IrSwitch choice => choice.Sections.Any(section => section.IsDefault) && choice.Sections.All(section => Terminates(section.Body.Statements)),
    _ => false
  };

  /// <summary>Whether statements never reach what follows them: they never complete (<see cref="Terminates"/>), or end with a jump of a loop or an <c>if</c> whose both branches leave.</summary>
  private static bool Leaves(IReadOnlyList<IrStmt> statements) => Terminates(statements) || statements.Count > 0 && statements[^1] switch {
    IrBreak or IrContinue => true,
    IrIf { Else: { } otherwise } conditional => Leaves(conditional.Then.Statements) && Leaves(otherwise.Statements),
    _ => false
  };

  /// <summary>Whether a loop body has a break of the loop itself: one outside every nested loop and switch.</summary>
  private static bool Breaks(IrStmt statement) => statement switch {
    IrBreak => true,
    IrWhile or IrDoWhile or IrFor or IrSwitch => false,
    IrBlock block => block.Statements.Any(Breaks),
    _ => IrTree.Blocks(statement).Any(Breaks)
  };

}
