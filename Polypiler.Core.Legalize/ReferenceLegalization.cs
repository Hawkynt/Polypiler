using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Legalize;

/// <summary>
/// The lowerings of references to storage (ADR 0013 decision 4) for a target that cannot write one:
/// <see cref="PlaceForm"/> writes the place of every reference local, and <see cref="Accessors"/> turns
/// every parameter passed by reference into a box of two closures, one that reads the place and one that
/// writes it. Both keep the semantics the interpreter states: the place is bound once, its array, index
/// and object evaluated and checked where the reference is bound, and an element of a list is checked
/// again at every access.
/// </summary>
public static class ReferenceLegalization {

  /// <summary>The name of the field of a box that reads the place.</summary>
  public const string Get = "get";

  /// <summary>The name of the field of a box that writes the place.</summary>
  public const string Set = "set";

  /// <summary>
  /// The module with every reference local replaced by its place: the array, the index and the object of
  /// the place go into variables where the reference was declared, the place is checked there, and every
  /// read and write through the reference reads and writes the place. Reference parameters stay.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The module without reference locals; the module itself when it has none.</returns>
  public static IrModule PlaceForm(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    if (!module.Functions.Any(function => Locals(function).Any(local => local.IsReference)))
      return module;

    return module with { Functions = [.. module.Functions.Select(function => new Places(function).Function())] };
  }

  /// <summary>
  /// The module without references: <see cref="PlaceForm"/>, then every parameter passed by <c>ref</c> or
  /// <c>out</c> becomes a box - an object of a closure <see cref="Get"/> that reads the place and a closure
  /// <see cref="Set"/> that writes it - and every parameter passed <c>in</c> a closure that reads it. A
  /// call binds the place of its argument in a function it calls at once, which evaluates and checks the
  /// array, the index and the object where the argument stands and returns the box; a variable of the
  /// caller is captured, so the caller and the call share it.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The module without references; the module itself when it has none.</returns>
  public static IrModule Accessors(IrModule module) {
    module = PlaceForm(module);
    if (!module.Functions.Any(function => function.Parameters.Any(parameter => parameter.IsReference)))
      return module;

    var boxes = new Boxes(module);
    var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var lowered = module.Functions.Select(function => new Accessed(function, functions, boxes).Function()).ToList();
    return module with { Functions = [.. lowered, .. boxes.Constructors], Types = [.. module.Types, .. boxes.Classes] };
  }

  /// <summary>The suffix of the implementation of an exported function whose parameters are passed <c>in</c>.</summary>
  public const string Implementation = "Refs";

  /// <summary>
  /// Whether a target without references can write a module through <see cref="Exported"/>: no exported
  /// function takes a parameter by <c>ref</c> or <c>out</c>, which a caller outside the module could only
  /// pass in the target's native form of a reference, which such a target has none of.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The exported functions that take a parameter by <c>ref</c> or <c>out</c>; empty when there is none.</returns>
  public static IReadOnlyList<string> UnexportableReferences(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return [.. module.Functions.Where(function => function.IsPublic && function.Parameters.Any(parameter => parameter.Mode is IrLocalMode.Ref or IrLocalMode.Out)).Select(function => function.Name)];
  }

  /// <summary>
  /// The module for a target without references (ADR 0013 decision 4): every exported function that takes
  /// a parameter <c>in</c> keeps its name and native signature, a value for each such parameter, and calls
  /// a private implementation <c>&lt;name&gt;Refs</c>, which every call inside the module calls directly;
  /// then <see cref="Accessors"/>. The module itself when it has no reference; unchanged when an exported
  /// function takes a parameter by <c>ref</c> or <c>out</c> (<see cref="UnexportableReferences"/>), which
  /// the target refuses by name.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The module without references, or the module itself.</returns>
  public static IrModule Exported(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    if (IrReferences.Of(module).Count == 0 || UnexportableReferences(module).Count > 0)
      return module;

    var taken = new HashSet<string>(module.Functions.Select(function => function.Name), StringComparer.Ordinal);
    var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var function in module.Functions.Where(function => function.IsPublic && function.Parameters.Any(parameter => parameter.IsReference))) {
      var name = function.Name + Implementation;
      for (var index = 2; !taken.Add(name); ++index)
        name = $"{function.Name}{Implementation}{index}";

      renamed[function.Name] = name;
    }

    if (renamed.Count == 0)
      return Accessors(module);

    var functions = new List<IrFunction>();
    foreach (var function in module.Functions) {
      var body = new Renamer(function, renamed).Function();
      if (!renamed.TryGetValue(function.Name, out var implementation)) {
        functions.Add(body);
        continue;
      }

      functions.Add(body with { Name = implementation, IsPublic = false });
      var parameters = function.Parameters.Select(parameter => new IrLocal(parameter.Name, parameter.Type)).ToList();
      IrExpr call = new IrCall(implementation, function.ReturnType,
        [.. parameters.Select((parameter, index) => function.Parameters[index].IsReference ? new IrRef(new IrLocalRef(parameter)) : (IrExpr)new IrLocalRef(parameter))]);
      IrStmt[] statements = function.ReturnType.Representation == IrType.Void ? [new IrExprStmt(call), new IrReturn(null)] : [new IrReturn(call)];
      functions.Add(function with { Parameters = parameters, Locals = [], Body = new IrBlock(statements) });
    }

    return Accessors(module with { Functions = functions });
  }

  /// <summary>Every variable of a function, those of its lambdas included.</summary>
  private static IEnumerable<IrLocal> Locals(IrFunction function)
    => function.Parameters.Concat(function.Locals).Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Parameters.Concat(lambda.Locals)));

  /// <summary>How a bound place is read and written.</summary>
  /// <param name="Load">Reads the place; itself a place when <paramref name="Direct"/>.</param>
  /// <param name="Store">Writes a value to the place.</param>
  /// <param name="Direct">Whether a field of a struct in the place can be written in it; otherwise the struct is read, changed and written back.</param>
  private sealed record Access(IrExpr Load, Func<IrExpr, IrStmt> Store, bool Direct);

  /// <summary>The variables a binding evaluates the parts of a place into, with their values, and the checks of the place.</summary>
  /// <param name="fresh">Makes a variable.</param>
  /// <param name="keepsViews">Whether a view stays the variable it is, for a binding that is a function, whose parameters are no views.</param>
  private sealed class Binding(Func<string, IrType, IrLocal> fresh, bool keepsViews = false) {

    public List<(IrLocal Variable, IrExpr Value)> Parts { get; } = [];

    public List<IrStmt> Checks { get; } = [];

    public IrLocal Fresh(string name, IrType type) => fresh(name, type);

    /// <summary>An operand of the place, evaluated once: a constant and a view that is kept stay, anything else goes into a variable.</summary>
    public IrExpr Part(IrExpr value, string name) {
      if (value is IrConst || (keepsViews && value.Type.IsView))
        return value;

      var variable = fresh(name, value.Type);
      this.Parts.Add((variable, value));
      return new IrLocalRef(variable);
    }

  }

  /// <summary>Binds a place: its operands, rewritten, go into the binding, and the access reads and writes what they name.</summary>
  /// <param name="place">The place, <see cref="IrReferences.IsPlace"/>.</param>
  /// <param name="binding">Collects the parts and checks.</param>
  /// <param name="operand">Rewrites an operand of the place.</param>
  /// <param name="through">The access of a reference a place passes on.</param>
  private static Access Bind(IrExpr place, Binding binding, Func<IrExpr, IrExpr> operand, Func<IrLocal, Access> through) {
    switch (place) {
      case IrLocalRef reference:
        return new(place, value => new IrAssign(reference.Local, value), true);
      case IrGlobalRef global:
        return new(place, value => new IrGlobalAssign(global.Global, value), true);
      case IrArrayLoad load: {
        var array = binding.Part(operand(load.Array), "array");
        var index = binding.Part(operand(load.Index), "index");
        binding.Checks.Add(new IrExprStmt(new IrArrayLoad(array, index)));
        return new(new IrArrayLoad(array, index), value => new IrStore(array, index, value), true);
      }
      case IrFieldLoad { Target.Type.IsObject: true } load: {
        var target = binding.Part(operand(load.Target), "target");
        binding.Checks.Add(new IrExprStmt(new IrFieldLoad(target, load.Field)));
        return new(new IrFieldLoad(target, load.Field), value => new IrFieldStore(target, load.Field, value), true);
      }
      case IrFieldLoad load:
        return FieldOf(Bind(load.Target, binding, operand, through), load.Field, binding.Fresh);
      case IrCollection { Op: IrCollectionOp.ListGet } element: {
        var list = binding.Part(operand(element.Arguments[0]), "list");
        var index = binding.Part(operand(element.Arguments[1]), "index");
        var get = new IrCollection(IrCollectionOp.ListGet, element.Type, [list, index]);
        binding.Checks.Add(new IrExprStmt(get));
        return new(get, value => new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [list, index, value])), false);
      }
      default:
        return through(((IrRefLoad)place).Reference);
    }
  }

  /// <summary>A field of a struct in a place: written in the place, or read, changed and written back.</summary>
  private static Access FieldOf(Access holder, IrField field, Func<string, IrType, IrLocal> fresh) {
    var load = new IrFieldLoad(holder.Load, field);
    if (holder.Direct)
      return new(load, value => new IrFieldStore(holder.Load, field, value), true);

    return new(load, value => {
      var copy = fresh("copy", holder.Load.Type);
      return new IrBlock([new IrDeclare(copy, holder.Load), new IrFieldStore(new IrLocalRef(copy), field, value), holder.Store(new IrLocalRef(copy))]);
    }, false);
  }

  /// <summary>Names no variable of a function has, with the variables made under them.</summary>
  private sealed class Names(IrFunction function) {

    private readonly HashSet<string> _taken = [.. Locals(function).Select(local => local.Name)];

    public IrLocal Fresh(string name, IrType type) {
      var candidate = name;
      for (var index = 1; !this._taken.Add(candidate); ++index)
        candidate = $"{name}{index}";

      return new IrLocal(candidate, type);
    }

  }

  /// <summary>
  /// A tree rewriter over one function and the lambdas in it: each body keeps the variables it declares in
  /// a list of its own, which the rewriter extends by the variables it makes.
  /// </summary>
  private abstract class Rewriter(IrFunction function) {

    protected Names Names { get; } = new(function);

    /// <summary>The variables of the body being rewritten, its own list.</summary>
    protected List<IrLocal> Declared { get; set; } = [];

    protected IrLocal Fresh(string name, IrType type) {
      var made = this.Names.Fresh(name, type);
      this.Declared.Add(made);
      return made;
    }

    protected IrBlock Block(IrBlock block) => new([.. block.Statements.SelectMany(this.Statement)]);

    /// <summary>A statement; one becomes none, one or several. A block in a block, which <see cref="IrTree.With(IrStmt, IReadOnlyList{IrExpr}, IReadOnlyList{IrBlock})"/> keeps as it is, is rewritten itself.</summary>
    protected virtual IEnumerable<IrStmt> Statement(IrStmt statement)
      => statement is IrBlock block ? [this.Block(block)] : [IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)])];

    protected virtual IrExpr Expression(IrExpr expression) {
      if (expression is IrLambda lambda)
        return this.Lambda(lambda);
      if (expression is IrBlockValue value)
        return new IrBlockValue(this.Block(value.Body), this.Expression(value.Value));

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
    }

    private IrLambda Lambda(IrLambda lambda) {
      var outer = this.Declared;
      this.Declared = [.. lambda.Locals];
      var body = this.Block(lambda.Body);
      var locals = this.Declared;
      this.Declared = outer;
      return lambda with { Locals = [.. locals.Where(local => !local.IsReference)], Body = body };
    }

  }

  /// <summary>The calls of a function with the exported functions they call renamed to their implementations.</summary>
  private sealed class Renamer : Rewriter {

    private readonly IrFunction _function;
    private readonly IReadOnlyDictionary<string, string> _renamed;

    public Renamer(IrFunction function, IReadOnlyDictionary<string, string> renamed) : base(function) => (this._function, this._renamed) = (function, renamed);

    public IrFunction Function() => this._function with { Body = this.Block(this._function.Body) };

    protected override IrExpr Expression(IrExpr expression) {
      var rewritten = base.Expression(expression);
      return rewritten is IrCall call && this._renamed.TryGetValue(call.Function, out var implementation) ? call with { Function = implementation } : rewritten;
    }

  }

  /// <summary>The place form of the reference locals of one function.</summary>
  private sealed class Places : Rewriter {

    private readonly IrFunction _function;
    private readonly Dictionary<IrLocal, Access> _bound = [];

    public Places(IrFunction function) : base(function) => this._function = function;

    public IrFunction Function() {
      this.Declared = [.. this._function.Locals];
      var body = this.Block(this._function.Body);
      return this._function with { Locals = [.. this.Declared.Where(local => !local.IsReference)], Body = body };
    }

    private Access Through(IrLocal reference)
      => this._bound.TryGetValue(reference, out var access) ? access : new(new IrRefLoad(reference), value => new IrRefStore(reference, value), reference.Mode != IrLocalMode.In);

    protected override IEnumerable<IrStmt> Statement(IrStmt statement) {
      switch (statement) {
        case IrDeclare { Local.IsReference: true, Initializer: IrRef reference } declare:
          var binding = new Binding(this.Fresh);
          this._bound[declare.Local] = Bind(reference.Place, binding, this.Expression, this.Through);
          return [.. binding.Parts.Select(part => new IrDeclare(part.Variable, part.Value)), .. binding.Checks];
        case IrRefStore store:
          return [this.Through(store.Reference).Store(this.Expression(store.Value))];
        case IrFieldStore store when IrReferences.Root(store.Target) is { IsReference: true }:
          return [FieldOf(this.Place(store.Target), store.Field, this.Fresh).Store(this.Expression(store.Value))];
        default:
          return base.Statement(statement);
      }
    }

    /// <summary>A struct field chain over a reference, as the access of its place.</summary>
    private Access Place(IrExpr target) => target is IrFieldLoad load ? FieldOf(this.Place(load.Target), load.Field, this.Fresh) : this.Through(((IrRefLoad)target).Reference);

    protected override IrExpr Expression(IrExpr expression) => expression switch {
      IrRefLoad load => this.Through(load.Reference).Load,
      IrRef { Place: var place } when IrReferences.Root(place) is { IsReference: true } => new IrRef(this.Passed(place)),
      _ => base.Expression(expression)
    };

    /// <summary>A place over a reference passed on: the place the reference names, or the reference itself.</summary>
    private IrExpr Passed(IrExpr place) => place switch {
      IrFieldLoad load => new IrFieldLoad(this.Passed(load.Target), load.Field),
      _ => this.Through(((IrRefLoad)place).Reference).Load
    };

  }

  /// <summary>The classes of the boxes, one per type of the place, each with a constructor that takes the two closures.</summary>
  private sealed class Boxes(IrModule module) {

    private readonly Dictionary<IrType, IrClassType> _made = [];
    private readonly List<IrFunction> _constructors = [];
    private readonly HashSet<string> _taken = [.. module.Types.Select(type => type.Name)];
    private readonly HashSet<string> _functions = new(module.Functions.Select(function => function.Name), StringComparer.Ordinal);

    public IEnumerable<IrClassType> Classes => this._made.Values;

    public IEnumerable<IrFunction> Constructors => this._constructors;

    /// <summary>The type of a parameter in place of a reference: a box for <c>ref</c> and <c>out</c>, a closure that reads for <c>in</c>.</summary>
    public IrType Of(IrLocal reference) => reference.Mode == IrLocalMode.In ? Getter(reference.Type) : IrType.Object(this.Box(reference.Type));

    public static IrType Getter(IrType type) => IrType.Function(type);

    public static IrType Setter(IrType type) => IrType.Function(IrType.Void, type);

    public IrClassType Box(IrType type) {
      if (this._made.TryGetValue(type, out var box))
        return box;

      var name = "Reference";
      for (var index = 1; !this._taken.Add(name) || this._functions.Contains(name + ".ctor"); ++index)
        name = $"Reference{index}";

      box = new IrClassType(name);
      var (get, set) = (new IrField(Get, Getter(type), true), new IrField(Set, Setter(type), true));
      box.Define([get, set]);
      var constructor = new IrConstructor(name + ".ctor");
      box.DefineMembers([constructor], [], [], []);
      var self = new IrLocal("this", IrType.Object(box));
      var (getter, setter) = (new IrLocal(Get, get.Type), new IrLocal(Set, set.Type));
      this._constructors.Add(new IrFunction(constructor.Function, false, IrType.Void, [self, getter, setter], [], new IrBlock([
        new IrFieldStore(new IrLocalRef(self), get, new IrLocalRef(getter)),
        new IrFieldStore(new IrLocalRef(self), set, new IrLocalRef(setter)),
        new IrReturn(null)
      ])));
      return this._made[type] = box;
    }

    /// <summary>A new box of the two closures.</summary>
    public IrNew Made(IrType type, IrExpr get, IrExpr set) {
      var box = this.Box(type);
      return new IrNew(IrType.Object(box), box.Constructors[0], [get, set]);
    }

  }

  /// <summary>The accessors of one function: its reference parameters become boxes, and its calls bind their places into boxes.</summary>
  private sealed class Accessed : Rewriter {

    private readonly IrFunction _function;
    private readonly Dictionary<string, IrFunction> _functions;
    private readonly Boxes _boxes;
    private readonly Dictionary<IrLocal, IrLocal> _parameters = [];
    private readonly HashSet<string> _taking;

    /// <summary>The variables an expression gives another value, so that a binding beside it may not read them later.</summary>
    private readonly HashSet<IrLocal> _changing;

    public Accessed(IrFunction function, Dictionary<string, IrFunction> functions, Boxes boxes) : base(function) {
      this._function = function;
      this._functions = functions;
      this._boxes = boxes;
      this._taking = new(functions.Values.Where(callee => callee.Parameters.Any(parameter => parameter.IsReference)).Select(callee => callee.Name), StringComparer.Ordinal);
      this._changing = [.. IrReferences.Bound(function), .. IrTree.Nodes(function.Body).OfType<IrBind>().Select(bind => bind.Local)];
      foreach (var parameter in function.Parameters.Where(parameter => parameter.IsReference))
        this._parameters[parameter] = new IrLocal(parameter.Name, boxes.Of(parameter));
    }

    public IrFunction Function() {
      this.Declared = [.. this._function.Locals];
      var body = this.Block(this._function.Body);
      return this._function with {
        Parameters = [.. this._function.Parameters.Select(parameter => this._parameters.GetValueOrDefault(parameter, parameter))],
        Locals = this.Declared,
        Body = body
      };
    }

    /// <summary>The access of a reference parameter: through the closures of its box.</summary>
    private Access Through(IrLocal reference) {
      var box = new IrLocalRef(this._parameters[reference]);
      var type = reference.Type;
      if (reference.Mode == IrLocalMode.In)
        return new(new IrInvoke(type, box, []), _ => throw new InvalidOperationException("A read-only reference is written."), false);

      var structure = (IrClassType)box.Type.Declaration!;
      return new(new IrInvoke(type, new IrFieldLoad(box, structure.Field(Get)!), []),
        value => new IrExprStmt(new IrInvoke(IrType.Void, new IrFieldLoad(box, structure.Field(Set)!), [value])), false);
    }

    protected override IEnumerable<IrStmt> Statement(IrStmt statement) {
      switch (statement) {
        case IrRefStore store:
          return [this.Through(store.Reference).Store(this.Expression(store.Value))];
        case IrFieldStore store when IrReferences.Root(store.Target) is { IsReference: true }:
          return [FieldOf(this.Place(store.Target), store.Field, this.Fresh).Store(this.Expression(store.Value))];
        default:
          return base.Statement(statement);
      }
    }

    private Access Place(IrExpr target) => target is IrFieldLoad load ? FieldOf(this.Place(load.Target), load.Field, this.Fresh) : this.Through(((IrRefLoad)target).Reference);

    protected override IrExpr Expression(IrExpr expression) => expression switch {
      IrRefLoad load => this.Through(load.Reference).Load,
      IrCall call when this._taking.Contains(call.Function)
        => new IrCall(call.Function, call.Type, [.. call.Arguments.Select((argument, index) => this.Argument(argument, this._functions[call.Function].Parameters[index]))]),
      _ => base.Expression(expression)
    };

    /// <summary>An argument of a call: for a reference parameter the box or the closure of its place.</summary>
    private IrExpr Argument(IrExpr argument, IrLocal parameter) {
      if (!parameter.IsReference)
        return this.Expression(argument);

      // A reference passed on as itself: its box, or the closure that reads it.
      if (argument is IrRef { Place: IrRefLoad { Reference: var passed } }) {
        var own = new IrLocalRef(this._parameters[passed]);
        return parameter.Mode != IrLocalMode.In || passed.Mode == IrLocalMode.In ? own
          : new IrFieldLoad(own, ((IrClassType)own.Type.Declaration!).Field(Get)!);
      }

      // The function of the binding: its parameters are the parts of the place, its body checks the place and makes the closures.
      // No function takes a view (#3873): it captures the variable the view is in, and has the parts in its body where that is none that stays.
      var isWithin = argument is IrRef { Place: IrArrayLoad { Array: { Type.IsView: true } view } } && !(view is IrLocalRef { Local: var held } && !this._changing.Contains(held));
      var outer = this.Declared;
      this.Declared = [];
      var binding = new Binding(this.Fresh, !isWithin);
      var access = argument is IrRef reference
        ? Bind(reference.Place, binding, this.Expression, this.Through)
        : Value(this.Expression(argument), binding);
      var made = this.Closures(access, parameter);
      var inner = this.Declared;
      this.Declared = outer;
      if (binding.Checks.Count == 0 && binding.Parts.Count == 0)
        return made;

      var variables = binding.Parts.Select(part => part.Variable).ToList();
      List<IrLocal> parameters = isWithin ? [] : variables;
      var body = new IrBlock([.. isWithin ? binding.Parts.Select(part => new IrDeclare(part.Variable, part.Value)) : [], .. binding.Checks, new IrReturn(made)]);
      var bind = new IrLambda(IrType.Function(made.Type, [.. parameters.Select(parameter => parameter.Type)]), Captures(body, [.. variables, .. inner]), parameters, inner, body);
      return new IrInvoke(made.Type, bind, [.. isWithin ? [] : binding.Parts.Select(part => part.Value)]);
    }

    /// <summary>A value passed <c>in</c>: a variable of the call's own, which the closure reads.</summary>
    private static Access Value(IrExpr value, Binding binding) {
      var part = binding.Part(value, "value");
      return new(part, _ => throw new InvalidOperationException("A value passed in is written."), true);
    }

    /// <summary>The closure that reads the place, and for <c>ref</c> and <c>out</c> the box with the closure that writes it.</summary>
    private IrExpr Closures(Access access, IrLocal parameter) {
      var type = parameter.Type;
      var getBody = new IrBlock([new IrReturn(access.Load)]);
      var get = new IrLambda(Boxes.Getter(type), Captures(getBody, []), [], [], getBody);
      if (parameter.Mode == IrLocalMode.In)
        return get;

      var value = this.Names.Fresh("value", type);
      var outer = this.Declared;
      this.Declared = [];
      var setBody = new IrBlock([access.Store(new IrLocalRef(value)), new IrReturn(null)]);
      var locals = this.Declared;
      this.Declared = outer;
      var set = new IrLambda(Boxes.Setter(type), Captures(setBody, [value, .. locals]), [value], locals, setBody);
      return this._boxes.Made(type, get, set);
    }

    /// <summary>The variables of the enclosing function a body names, without its own; a lambda in it names what it captures.</summary>
    private static IReadOnlyList<IrLocal> Captures(IrBlock body, IReadOnlyList<IrLocal> own)
      => [.. Named(body).Distinct().Where(local => !own.Contains(local))];

    private static IEnumerable<IrLocal> Named(IrStmt statement) {
      IEnumerable<IrLocal> written = statement switch {
        IrAssign assign => [assign.Local],
        IrDeclare declare => [declare.Local],
        _ => []
      };
      var blocks = statement is IrBlock block ? block.Statements : IrTree.Blocks(statement);
      return written.Concat(IrTree.Expressions(statement).SelectMany(Named)).Concat(blocks.SelectMany(Named));
    }

    private static IEnumerable<IrLocal> Named(IrExpr expression) => expression switch {
      IrLocalRef reference => [reference.Local],
      IrLambda lambda => lambda.Captures,
      IrBind bind => Named(bind.Value).Prepend(bind.Local),
      _ => IrTree.Operands(expression).SelectMany(Named)
    };

  }

}
