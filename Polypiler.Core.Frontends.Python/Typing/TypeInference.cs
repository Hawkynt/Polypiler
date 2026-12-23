using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Resolution;

namespace Polypiler.Core.Frontends.Python.Typing;

/// <summary>
/// Gives every parameter, local, result, attribute and module variable of the import a static type. A
/// parameter has the type of its hint; one without a hint has the type of its default and of the
/// arguments the import's own calls pass. A local, a result and an attribute of a plain class have the
/// type of the values that reach them, whatever a hint says - a hint is a recorded contract, never
/// trusted; a dataclass field has the type of its hint. Two number types join to the wider one (a
/// <c>bool</c> is an <c>int</c>, an <c>int</c> converts to a <c>float</c>); <c>None</c> and a type
/// join to an optional of it; an empty list takes its element type from what is appended or stored.
/// The rules run to a fixed point, so recursion and calls in any order are typed.
/// </summary>
internal sealed class TypeInference(IReadOnlyList<ModuleModel> modules, IReadOnlyDictionary<PyNode, Variable> bound, List<Diagnostic> diagnostics) {

  private readonly HashSet<string> _conflicts = [];

  // The callees of the calls seen: a method read through its class is called there, never held (#1933).
  private readonly HashSet<PyNode> _callees = new(ReferenceEqualityComparer.Instance);
  private bool _changed;
  private ModuleModel _module = null!;

  private Scope ScopeOf(FunctionModel? function) => new(this._module, function, bound);

  private SourceFile File => this._module.File;

  /// <summary>Types the import; every failure adds a diagnostic.</summary>
  public void Run() {
    foreach (var module in modules) {
      this._module = module;
      this.Hints(module);
    }

    if (diagnostics.Count > 0)
      return;

    for (var round = 0; round < 64; ++round) {
      this._changed = false;
      foreach (var module in modules) {
        this._module = module;
        this.ModuleStatements(module);
        this.MainGuard(module);
        foreach (var function in module.AllFunctions)
          this.Infer(function);

        this.Overrides(module);
      }

      // A result only recursion reaches takes its hint, from which the rest follows.
      if (!this._changed)
        foreach (var module in modules) {
          this._module = module;
          foreach (var function in module.AllFunctions.Where(function => function.Returns.Kind == PyKind.Unknown && function.ReturnHint is not null && TypeHints.Of(function.ReturnHint!, module) is not null))
            this.Result(function, Hinted(function, module)!, function.ReturnHint!);
        }

      // A parameter nothing else types, used only as an operand against a float, is one (#1742).
      if (!this._changed)
        foreach (var module in modules) {
          this._module = module;
          foreach (var function in module.AllFunctions)
            foreach (var parameter in FloatUses.Proven(function, module).ToList())
              this.Store(function, parameter, PyType.Float, parameter.Node);
        }

      // A parameter nothing types at all holds whatever a caller passes: a variant computed by Python's
      // semantics table (ADR 0300, #1985), from which the places it reaches follow.
      if (!this._changed)
        foreach (var module in modules) {
          this._module = module;
          foreach (var function in module.AllFunctions)
            foreach (var parameter in function.Parameters.Where(parameter => parameter.Type.Kind == PyKind.Unknown))
              this.Store(function, parameter, PyType.Variant, parameter.Node);

          // A module variable that starts as None and only ever holds None is a variant too (#2011).
          foreach (var global in module.GlobalVariables.Values.Where(global => global.Type.Kind == PyKind.None))
            this.Merge($"{module.Name}.{global.Name}", global.Type, PyType.Variant, global.Node, joined => global.Type = joined);
        }

      if (!this._changed)
        break;
    }

    foreach (var module in modules) {
      this._module = module;
      this.Unknowns(module);
    }
  }

  private static PyType? Hinted(FunctionModel function, ModuleModel module) => TypeHints.Of(function.ReturnHint!, module);

  /// <summary>
  /// A method and its override take the same types (#1933): a call through the base may run either, so
  /// what reaches the parameters of one without a hint reaches the other's, and both give one result.
  /// </summary>
  private void Overrides(ModuleModel module) {
    foreach (var type in module.Classes.Values.Where(type => type is { Kind: ClassKind.Plain, Base: not null }))
      foreach (var method in type.Methods.Values.Where(method => method.Name != "__init__" && !method.IsStatic))
        if (type.Base!.Method(method.Name) is { } overridden && overridden.Arguments.Count() == method.Arguments.Count()) {
          foreach (var (mine, theirs) in method.Arguments.Zip(overridden.Arguments)) {
            if (mine.Hint is null)
              this.Store(method, mine, theirs.Type, method.Node);

            if (theirs.Hint is null)
              this.Store(overridden, theirs, mine.Type, overridden.Node);
          }

          // One rich comparison that declines makes every comparison of its slot one that may (#1946).
          if (ClassCollector.Reflected.ContainsKey(method.Name) && method.Returns.Kind == PyKind.Optional != (overridden.Returns.Kind == PyKind.Optional)) {
            this.Result(method, overridden.Returns, method.Node);
            this.Result(overridden, method.Returns, overridden.Node);
          }
        }
  }

  private void Unknowns(ModuleModel module) {
    foreach (var function in module.AllFunctions) {
      // A parameter nothing types is a variant by now (#1985): what stays unknown is a container's
      // elements, or a local only values of no known type reach.
      foreach (var variable in function.Parameters.Concat(function.Locals.Values).Where(variable => variable.Type.IsIncomplete))
        diagnostics.Add(this.File.At(variable.Node, PythonFrontend.MissingTypeDescriptor,
          $"the type of '{variable.Name}' in '{function.Qualified}' is not known: "
          + (variable.Type.Kind == PyKind.List ? "nothing tells the type of its elements; add a type hint such as 'list[int]'"
            : variable.Type.Kind is PyKind.Dict or PyKind.Set ? $"nothing tells the type of its {(variable.Type.Kind == PyKind.Dict ? "keys and values; add a type hint such as 'dict[str, int]'" : $"elements; add a type hint such as '{(variable.Type.IsFrozen ? "frozenset" : "set")}[int]'")}"
            : "no value of a known type reaches it")));

      if (function.Returns.IsIncomplete && !(function.Returns.Kind == PyKind.Unknown && function.Owner is not null && function.Name == "__init__"))
        diagnostics.Add(this.File.At(function.Node, PythonFrontend.MissingTypeDescriptor, $"the result type of '{function.Qualified}' is not known: it has no return type hint and no return value of a known type"));
    }

    // An override takes and gives what the method it redefines does: a call through the base runs either (#1933).
    foreach (var type in module.Classes.Values.Where(type => type is { Kind: ClassKind.Plain, Base: not null }))
      foreach (var method in type.Methods.Values.Where(method => method.Name != "__init__" && !method.IsStatic))
        if (type.Base!.Method(method.Name) is { } overridden && (method.Returns != overridden.Returns
            || !method.Arguments.Select(parameter => parameter.Type).SequenceEqual(overridden.Arguments.Select(parameter => parameter.Type))))
          diagnostics.Add(this.File.At(method.Node, PythonFrontend.UnsupportedClassDescriptor,
            $"'the override {method.Qualified} of another signature than {overridden.Qualified}' is outside the first Python subset (dataclasses, simple final classes, enums); it is imported by #1933"));

    // A special method Python calls on its own gives what Python takes of it (#1946); a comparison returns a truth value or declines.
    foreach (var type in module.Classes.Values.Where(type => type.Kind == ClassKind.Plain))
      foreach (var method in type.Methods.Values.Where(method => !method.IsStatic && !method.IsProperty && SpecialResult(method) is not null)) {
        var (fits, wanted) = SpecialResult(method)!.Value;
        if (!fits || (ClassCollector.Reflected.ContainsKey(method.Name) && method.EndReachable))
          diagnostics.Add(this.File.At(method.Node, PythonFrontend.UnsupportedClassDescriptor,
            $"'the special method {method.Qualified} returning {(method.EndReachable ? "None" : method.Returns.ToString())} rather than {wanted}' is outside the first Python subset (dataclasses, simple final classes, enums); it is imported by #1946"));
      }

    foreach (var type in module.Classes.Values)
      foreach (var field in type.Fields.Where(field => field.Type.IsIncomplete))
        diagnostics.Add(this.File.At(field.Node, PythonFrontend.MissingTypeDescriptor, $"the type of the attribute '{field.Name}' of '{type.Name}' is not known: no value of a known type is assigned to it"));

    foreach (var deferred in module.Deferred.Where(deferred => deferred.Name is not null && module.DeferredNames[deferred.Name].IsIncomplete).DistinctBy(deferred => deferred.Name))
      diagnostics.Add(this.File.At(deferred.Statement, PythonFrontend.MissingTypeDescriptor, $"the type of the module variable '{deferred.Name}' is not known"));

    foreach (var global in module.GlobalVariables.Values.Where(global => global.Type.IsIncomplete))
      diagnostics.Add(this.File.At(global.Node, PythonFrontend.MissingTypeDescriptor, $"the type of the module variable '{global.Name}' is not known"));
  }

  /// <summary>Whether a special method Python calls itself (#1946) returns what Python takes of it, and what that is; <see langword="null"/> for any other method.</summary>
  private static (bool Fits, string Wanted)? SpecialResult(FunctionModel method) => method.Name switch {
    "__str__" or "__repr__" => (method.Returns.Kind == PyKind.Str, "a str"),
    "__bool__" or "__contains__" => (method.Returns.Kind == PyKind.Bool, "a bool"),
    "__len__" or "__hash__" => (method.Returns.Kind == PyKind.Int, "an int"),
    "__iter__" => (method.Returns.Kind == PyKind.Iterator, "an iterator"),
    _ when ClassCollector.Reflected.ContainsKey(method.Name) => (method.Returns.Kind == PyKind.Bool || method.Returns == PyType.Optional(PyType.Bool), "a bool or NotImplemented"),
    _ => null
  };

  private static IEnumerable<PyNode> Descendants(PyNode statement) {
    foreach (var field in new[] { "body", "orelse", "finalbody" })
      foreach (var inner in statement.Nodes(field))
        foreach (var node in ScopeResolver.Expressions(inner).SelectMany(expression => ScopeResolver.Walk(expression, true)).Concat(Descendants(inner)))
          yield return node;

    foreach (var handler in statement.Nodes("handlers"))
      foreach (var inner in handler.Nodes("body"))
        foreach (var node in ScopeResolver.Expressions(inner).SelectMany(expression => ScopeResolver.Walk(expression, true)).Concat(Descendants(inner)))
          yield return node;

    foreach (var matchCase in statement.Nodes("cases"))
      foreach (var inner in matchCase.Nodes("body"))
        foreach (var node in ScopeResolver.Expressions(inner).SelectMany(expression => ScopeResolver.Walk(expression, true)).Concat(Descendants(inner)))
          yield return node;
  }

  /// <summary>
  /// Types the variables of the comprehensions and lambdas of a module-level expression, which is
  /// evaluated before the functions are typed: from the iterables they take their elements from.
  /// </summary>
  public void ModuleExpression(ModuleModel module, PyNode expression) {
    this._module = module;
    for (var round = 0; round < 16; ++round) {
      this._changed = false;
      this.Expression(null, expression);
      if (!this._changed)
        break;
    }
  }

  /// <summary>The type of a module-level expression, its calls typed first.</summary>
  public PyType ModuleType(ModuleModel module, PyNode expression) {
    this.ModuleExpression(module, expression);
    return ExpressionTypes.Of(expression, this.ScopeOf(null));
  }

  /// <summary>The types of the hints: of parameters, of results and of dataclass fields; a hint the import does not know adds a diagnostic.</summary>
  private void Hints(ModuleModel module) {
    foreach (var function in module.AllFunctions) {
      for (var index = 0; index < function.Parameters.Count; ++index) {
        var parameter = function.Parameters[index];
        if (index == 0 && function.Owner is { } owner && !function.IsStatic) {
          parameter.Type = owner.IsEnum ? PyType.Enum(owner) : PyType.Object(owner);
          continue;
        }

        // The other operand of a rich comparison (#1946), hinted object or not at all: an object of the hierarchy, the one class every comparison of it can take.
        if (index == 1 && function.Owner is { Kind: ClassKind.Plain } && !function.IsStatic && ClassCollector.Reflected.ContainsKey(function.Name)
            && (parameter.Hint is null || (parameter.Hint.Is("Name") && parameter.Hint.Text("id") == "object" && !module.Classes.ContainsKey("object")))) {
          parameter.Type = PyType.Object(function.Owner!.Lineage.Last());
          continue;
        }

        if (parameter.Hint is null)
          continue;

        if (TypeHints.Of(parameter.Hint, module) is { } type && type.Kind is not (PyKind.None or PyKind.Iterator))
          parameter.Type = type;
        else
          diagnostics.Add(module.File.At(parameter.Hint, PythonFrontend.MissingTypeDescriptor, $"the type hint '{module.File.Quote(parameter.Hint)}' of '{parameter.Name}' is not supported; supported are {TypeHints.Supported}"));
      }

      if (function.ReturnHint is { } returns && TypeHints.Of(returns, module) is null)
        diagnostics.Add(module.File.At(returns, PythonFrontend.MissingTypeDescriptor, $"the return type hint '{module.File.Quote(returns)}' of '{function.Qualified}' is not supported; supported are {TypeHints.Supported} and None"));
    }

    foreach (var type in module.Classes.Values.Where(type => type.Kind is ClassKind.Dataclass or ClassKind.NamedTuple))
      foreach (var field in type.Fields) {
        var hint = field.Node.Node("annotation")!;
        if (TypeHints.Field(hint, module) is { } hinted && hinted.Kind is not (PyKind.None or PyKind.Iterator))
          field.Type = hinted;
        else
          diagnostics.Add(module.File.At(hint, PythonFrontend.MissingTypeDescriptor, $"the type hint '{module.File.Quote(hint)}' of the field '{field.Name}' of '{type.Name}' is not supported; supported are {TypeHints.Supported}"));
      }

    // A class attribute has the type of its literal (#1933); one shadowed below keeps it.
    foreach (var type in module.Classes.Values)
      foreach (var attribute in type.ClassAttributes) {
        attribute.Type = ExpressionTypes.Of(attribute.Value, this.ScopeOf(null));
        if (type.Base?.ClassAttribute(attribute.Name) is { } shadowed && shadowed.Type != attribute.Type)
          diagnostics.Add(module.File.At(attribute.Node, PythonFrontend.MixedKindsDescriptor,
            $"'{type.Name}.{attribute.Name}' holds values of the types {shadowed.Type} and {attribute.Type}, which no type of the import holds both of"));
      }

    // The constructor of a dataclass takes its fields, of their types.
    foreach (var type in module.Classes.Values.Where(type => type.Kind is ClassKind.Dataclass or ClassKind.NamedTuple && type.Method("__init__") is null))
      foreach (var (field, parameter) in type.Fields.Zip(type.InitParameters))
        parameter.Type = field.Type;
  }

  /// <summary>The module's statements: the types of what its names and its globals are assigned, and of the defaults of its functions.</summary>
  private void ModuleStatements(ModuleModel module) {
    var scope = this.ScopeOf(null);
    foreach (var statement in module.Statements) {
      if (statement.Is("FunctionDef")) {
        var function = module.Functions[statement.Text("name")!];
        foreach (var parameter in function.Parameters.Where(parameter => parameter.Default is not null && parameter.Hint is null))
          this.Store(function, parameter, ExpressionTypes.Of(parameter.Default!, scope), parameter.Default!);

        continue;
      }

      if (statement.Kind is "AugAssign" or "ClassDef")
        continue;

      var value = statement.Node("value")!;
      // A name the initializer gives its value (#2028) has the type of its values, which the calls in them pass their arguments to.
      if (module.Deferred.Where(deferred => deferred.Statement == statement).Select(deferred => deferred.Name).FirstOrDefault() is { } deferred) {
        this.Expression(null, value);
        if (module.GlobalVariables.TryGetValue(deferred, out var rebound)) {
          // A function value functions rebind through global (#2066): the variable's type, every value it holds joined.
          this.Merge($"{module.Name}.{deferred}", rebound.Type, ExpressionTypes.Of(value, scope), statement, joined => rebound.Type = joined);
          module.DeferredNames[deferred] = rebound.Type;
          continue;
        }

        this.Deferred(deferred, ExpressionTypes.Of(value, scope), statement);
        continue;
      }

      foreach (var target in Collector.Assigned(statement)) {
        var type = statement.Is("Assign") && statement.Nodes("targets")[0].Is("Tuple")
          ? ExpressionTypes.Of(value, scope) is { Kind: PyKind.Tuple } tuple && tuple.Items.Count > Index(statement, target) ? tuple.Items[Index(statement, target)] : PyType.Unknown
          : ExpressionTypes.Of(value, scope);
        if (module.GlobalVariables.TryGetValue(target.Text("id")!, out var global))
          this.Merge($"{module.Name}.{global.Name}", global.Type, type, target, joined => global.Type = joined);
      }
    }

    foreach (var function in module.AllFunctions.Where(function => function.Parent is not null || function.Owner is not null))
      foreach (var parameter in function.Parameters.Where(parameter => parameter.Default is not null && parameter.Hint is null))
        this.Store(function, parameter, ExpressionTypes.Of(parameter.Default!, this.ScopeOf(function.Parent)), parameter.Default!);
  }

  /// <summary>
  /// The calls under the module's <c>if __name__ == "__main__":</c>: the block is not translated, but
  /// what it passes the functions of the import is what they are called with, as any other call (#1738).
  /// A name the block assigns is no module variable, so an argument that reads one passes nothing.
  /// </summary>
  private void MainGuard(ModuleModel module) {
    var scope = this.ScopeOf(null);
    foreach (var statement in module.MainGuard.SelectMany(guard => guard.Nodes("body")))
      foreach (var call in ScopeResolver.Expressions(statement).SelectMany(expression => ScopeResolver.Walk(expression, true)).Concat(Descendants(statement)).Where(node => node.Is("Call")))
        this.Arguments(call, scope);
  }

  private static int Index(PyNode statement, PyNode target) {
    var elements = statement.Nodes("targets")[0].Nodes("elts");
    for (var index = 0; index < elements.Count; ++index)
      if (ReferenceEquals(elements[index], target))
        return index;

    return 0;
  }

  private void Infer(FunctionModel function) {
    // A yield anywhere makes a generator, a return before it included: that return ends the generator and adds nothing to its elements (#1973).
    function.IsGenerator |= ScopeResolver.ContainsYield(function.Body);
    foreach (var statement in function.Body)
      this.Statement(function, statement);

    if (function.EndReachable && !function.IsGenerator)
      this.Result(function, PyType.None, function.Node);

    // A rich comparison that only ever declines (#1946) still gives an optional truth value.
    if (function is { Owner.Kind: ClassKind.Plain, EndReachable: false, Returns.Kind: PyKind.None } && ClassCollector.Reflected.ContainsKey(function.Name))
      this.Result(function, PyType.Optional(PyType.Bool), function.Node);

    if (function.IsGenerator && function.Returns.Kind == PyKind.Unknown && function.ReturnHint is { } hint && TypeHints.Of(hint, this._module) is { Kind: PyKind.Iterator } hinted)
      this.Result(function, hinted, hint);
  }

  private void Statement(FunctionModel function, PyNode statement) {
    // A nested function is typed as a function of its own.
    if (statement.Is("FunctionDef"))
      return;

    var scope = this.ScopeOf(function);
    foreach (var expression in ScopeResolver.Expressions(statement))
      this.Expression(function, expression);

    switch (statement.Kind) {
      case "Assign":
        this.Assign(function, statement.Nodes("targets"), statement.Node("value")!);
        break;
      case "AnnAssign" when statement.Node("value") is { } value:
        // A hint completes a value whose own type is incomplete, an empty list: it is the one thing that tells its elements.
        var own = ExpressionTypes.Of(value, scope);
        // A list hinted to hold optional values holds variants (#2139); a list of values a variant holds is that list.
        if (own.Kind == PyKind.List && TypeHints.Of(statement.Node("annotation")!, this._module) is { Kind: PyKind.List, Element.Kind: PyKind.Variant } variants
          && (own.IsIncomplete || PyTypes.Dynamic(own.Element!)))
          this.Target(function, statement.Node("target")!, variants);
        else if ((own.IsIncomplete || own.Kind == PyKind.None) && TypeHints.Of(statement.Node("annotation")!, this._module) is { } hinted && PyTypes.Join(own, hinted) is { IsIncomplete: false } completed)
          this.Target(function, statement.Node("target")!, completed);
        else
          this.Assign(function, [statement.Node("target")!], value);

        break;
      case "AugAssign":
        var target = statement.Node("target")!;
        var current = ExpressionTypes.Of(target, scope);
        this.Target(function, target, ExpressionTypes.Binary(statement.Operator()!, current, ExpressionTypes.Of(statement.Node("value")!, scope), statement.Node("value")!));
        break;
      case "For":
        this.Iteration(function, statement.Node("target")!, statement.Node("iter")!);
        break;
      case "Match":
        var subject = ExpressionTypes.Of(statement.Node("subject")!, scope);
        foreach (var matchCase in statement.Nodes("cases"))
          foreach (var capture in ScopeResolver.Captures(matchCase.Node("pattern")!))
            this.Store(function, function.Find(capture.Text("name")!)!, subject, capture);

        break;
      case "Return":
        var returned = statement.Node("value");
        if (function.IsGenerator)
          break;

        if (returned is null)
          this.Result(function, PyType.None, statement);
        else
          this.Result(function, Returned(returned, ExpressionTypes.Of(returned, scope)), statement);

        break;
      case "Expr" when statement.Node("value") is { Kind: "Yield" } yielded:
        function.IsGenerator = true;
        this.Yielded(function, yielded.Node("value") is { } produced ? ExpressionTypes.Of(produced, scope) : PyType.None, statement);
        break;
      case "Expr" when statement.Node("value") is { Kind: "YieldFrom" } delegated:
        function.IsGenerator = true;
        if (ExpressionTypes.Element(ExpressionTypes.Of(delegated.Node("value")!, scope)) is { } inner)
          this.Yielded(function, inner, statement);

        break;
      case "Try":
        foreach (var handler in statement.Nodes("handlers").Where(handler => handler.Text("name") is not null))
          this.Store(function, function.Handled(handler), PyType.Object(Holding(this.Handled(function, handler))), handler);

        break;
    }

    foreach (var field in new[] { "body", "orelse", "finalbody" })
      foreach (var inner in statement.Nodes(field))
        this.Statement(function, inner);

    foreach (var handler in statement.Nodes("handlers"))
      foreach (var inner in handler.Nodes("body"))
        this.Statement(function, inner);

    foreach (var matchCase in statement.Nodes("cases"))
      foreach (var inner in matchCase.Nodes("body"))
        this.Statement(function, inner);
  }

  /// <summary>The class of the exceptions an <c>except</c> clause catches: its class, the nearest common base of a tuple of them, <c>Exception</c> for a bare one.</summary>
  public ClassModel Handled(FunctionModel function, PyNode handler) {
    var type = handler.Node("type");
    if (type is null)
      return Classes.Builtin("Exception");

    var named = (type.Is("Tuple") ? type.Nodes("elts") : [type]).Select(name => this.ScopeOf(function).Class(name)!).ToList();
    // Exception and BaseException are both roots of the model: a tuple that mixes SystemExit (#1740)
    // with an Exception goes past Exception to BaseException, which catches them all.
    var common = named[0];
    while (common.Name != "BaseException" && !named.All(candidate => candidate.DerivesFrom(common)))
      common = common.Base ?? Classes.Builtin(common.Name == "Exception" ? "BaseException" : "Exception");

    // A handler of ValueError in an import that decodes also holds a UnicodeDecodeError, which is no ValueError in the IR (#1854).
    return modules.Any(module => module.Decodes) && named.Any(Classes.IsValueError) ? Classes.Builtin("Exception") : common;
  }

  /// <summary>
  /// The class whose variable holds what a handler of a class catches: the class itself, except for
  /// <c>LookupError</c>, whose handler also catches the library's index and key errors, which derive
  /// from no class of the module - its variable is an <c>Exception</c> (#1893).
  /// </summary>
  /// <summary>
  /// The type a return gives its function. <c>return iter(x)</c> makes the function one that returns an
  /// iterator (#1946), the IR's iterator function that yields what <c>x</c> gives, where <c>iter(x)</c>
  /// anywhere else is a cursor (#1870).
  /// </summary>
  private static PyType Returned(PyNode value, PyType type)
    => type.Kind == PyKind.Cursor && value is { Kind: "Call" } call && call.Node("func") is { Kind: "Name" } callee && callee.Text("id") == "iter"
      ? PyType.Iterator(type.Element!) : type;

  private static ClassModel Holding(ClassModel handled)
    => handled is { Name: "LookupError", Kind: ClassKind.BuiltinException } ? handled.Base! : handled;

  /// <summary>The loop variables of a <c>for</c> or a comprehension: the elements of what it iterates.</summary>
  private void Iteration(FunctionModel? function, PyNode target, PyNode iterable) {
    var scope = this.ScopeOf(function);
    var type = this.Elements(iterable, scope);
    // An object whose __iter__ is not typed yet gives its elements in a later round (#1946).
    if (type.Kind == PyKind.Unknown && ExpressionTypes.Of(iterable, scope) is { IsIncomplete: false } whole && !(whole.Kind == PyKind.Object && whole.Class!.Method("__iter__") is not null)
        && this._conflicts.Add($"iteration {iterable.Line},{iterable.Column}")) {
      diagnostics.Add(this.File.At(iterable, PythonFrontend.UnsupportedIterationDescriptor, whole is { Kind: PyKind.Object, Class: { Kind: ClassKind.NamedTuple } record }
        ? $"iteration over '{this.File.Quote(iterable)}', {record.FieldTypes}, is not supported"
        : $"iteration over '{this.File.Quote(iterable)}' of the type {whole} is not supported"));
      return;
    }

    if (target.Is("Tuple") || target.Is("List")) {
      var names = target.Nodes("elts");
      if (type.Kind == PyKind.Tuple && type.Items.Count == names.Count)
        foreach (var (name, item) in names.Zip(type.Items))
          this.Bind(function, name, item);
      else if (!type.IsIncomplete && this._conflicts.Add($"unpacking {target.Line},{target.Column}"))
        diagnostics.Add(this.File.At(target, PythonFrontend.UnsupportedStatementDescriptor,
          $"statement 'unpacking a value of the type {type} into {names.Count} names, which raises TypeError or ValueError,' is not supported by the Python frontend"));

      return;
    }

    this.Bind(function, target, type);
  }

  /// <summary>The type of the elements a <c>for</c> takes from what it iterates: also the members of an enum.</summary>
  public static PyType ElementsOf(PyNode iterable, Scope scope) {
    if (iterable.Is("Name") && scope.Resolve(iterable) == Binding.Class && scope.Class(iterable) is { IsEnum: true } enumeration)
      return PyType.Enum(enumeration);

    return ExpressionTypes.Element(ExpressionTypes.Of(iterable, scope)) ?? PyType.Unknown;
  }

  private PyType Elements(PyNode iterable, Scope scope) => ElementsOf(iterable, scope);

  private void Bind(FunctionModel? function, PyNode name, PyType type) {
    var scope = this.ScopeOf(function);
    if (scope.Variable(name) is { } variable)
      this.Store(function, variable, type, name);
  }

  private void Assign(FunctionModel function, IReadOnlyList<PyNode> targets, PyNode value) {
    var scope = this.ScopeOf(function);
    var assigned = ExpressionTypes.Of(value, scope);
    foreach (var target in targets) {
      if (target.Is("Tuple") || target.Is("List")) {
        var names = target.Nodes("elts");
        var items = value.Kind is "Tuple" or "List" && value.Nodes("elts").Count == names.Count
          ? value.Nodes("elts").Select(element => ExpressionTypes.Of(element, scope)).ToList()
          : assigned.Kind == PyKind.Tuple && assigned.Items.Count == names.Count ? [.. assigned.Items]
          : assigned is { Kind: PyKind.Object, Class: { Kind: ClassKind.NamedTuple } record } && record.Fields.Count == names.Count ? [.. record.Fields.Select(field => field.Type)]
          : assigned.Kind == PyKind.TupleOf ? [.. names.Select(_ => assigned.Element!)] : null;
        if (items is not null)
          foreach (var (name, item) in names.Zip(items))
            this.Target(function, name, item);

        continue;
      }

      this.Target(function, target, assigned);
    }
  }

  /// <summary>A value stored in a target: a variable, an attribute of an object, or an element of a list.</summary>
  private void Target(FunctionModel function, PyNode target, PyType type) {
    var scope = this.ScopeOf(function);
    switch (target.Kind) {
      case "Name":
        if (scope.Variable(target) is { } variable)
          this.Store(function, variable, type, target);
        else if (scope.Resolve(target) == Binding.Global)
          this.Global(target.Text("id")!, type, target);
        else if (this._module.DeferredNames.ContainsKey(target.Text("id")!))
          this.Deferred(target.Text("id")!, type, target);

        break;
      case "Attribute":
        this.Field(target, type, scope);
        break;
      case "Subscript" when !target.Node("slice")!.Is("Slice"):
        // a[i] = v: a list takes the type of its elements from what is stored, a dict the types of its keys and values.
        if (ExpressionTypes.Of(target.Node("value")!, scope) is { Kind: PyKind.Dict, IsIncomplete: true } dict
            && PyTypes.Join(dict, PyType.Dict(ExpressionTypes.Of(target.Node("slice")!, scope), type)) is { } completed)
          this.Target(function, target.Node("value")!, completed);
        else
          this.Container(target.Node("value")!, type, scope, function);

        break;
    }
  }

  /// <summary>A variable of the module the initializer gives its value (#2028), whose container a function completes (#2057).</summary>
  private void Deferred(string name, PyType type, PyNode at)
    => this.Merge($"{this._module.Name}.{name}", this._module.DeferredNames[name], type, at, joined => {
      this._module.DeferredNames[name] = joined;
      this._module.Constants[name] = new ConstantValue(joined, null, null);
    });

  private void Global(string name, PyType type, PyNode at) {
    var global = this._module.GlobalVariables[name];
    this.Merge($"{this._module.Name}.{name}", global.Type, type, at, joined => {
      global.Type = joined;
      if (global.Deferred)
        this._module.DeferredNames[name] = joined;
    });
  }

  private void Field(PyNode target, PyType type, Scope scope) {
    var owner = ExpressionTypes.Of(target.Node("value")!, scope);
    if (owner.Kind == PyKind.Optional)
      owner = owner.Element!;

    if (owner.Kind == PyKind.Object && owner.Class!.Kind == ClassKind.Plain && owner.Class.Field(target.Text("attr")!) is { } field)
      this.Merge($"{owner.Class.Name}.{field.Name}", field.Type, type, target, joined => field.Type = joined);
  }

  /// <summary>A container that has an element of a type stored, appended or added: a list or set variable or attribute takes the element type.</summary>
  private void Container(PyNode container, PyType element, Scope scope, FunctionModel function) {
    if (element.Kind == PyKind.Unknown)
      return;

    var current = ExpressionTypes.Of(container, scope);
    if (current.Kind is not (PyKind.List or PyKind.Set) || !current.Element!.IsIncomplete)
      return;

    this.Target(function, container, current.Kind == PyKind.List ? PyType.List(element) : PyType.Set(element, current.IsFrozen));
  }

  /// <summary>
  /// The types an expression passes on: the arguments of calls to the parameters of the import's
  /// functions, the elements appended to lists, the elements of the iterables of comprehensions and
  /// lambdas to their variables, and the targets of <c>:=</c>.
  /// </summary>
  private void Expression(FunctionModel? function, PyNode expression) {
    var scope = this.ScopeOf(function);
    foreach (var node in ScopeResolver.Walk(expression, true)) {
      switch (node.Kind) {
        case "Call":
          this._callees.Add(node.Node("func")!);
          this.Call(function, node, scope);
          break;
        case "NamedExpr" when function is not null:
          this.Target(function, node.Node("target")!, ExpressionTypes.Of(node.Node("value")!, scope));
          break;
        case "ListComp" or "GeneratorExp" or "DictComp" or "SetComp":
          foreach (var generator in node.Nodes("generators"))
            this.Iteration(function, generator.Node("target")!, generator.Node("iter")!);

          break;
        case "Attribute":
          this.Attribute(node, scope);
          break;
        case "Lambda":
          // A parameter with a default holds its default too (#2065): the last parameters take the defaults.
          var parameters = node.Node("args")!;
          var defaulted = parameters.Nodes("args").TakeLast(parameters.Nodes("defaults").Count);
          foreach (var (parameter, value) in defaulted.Zip(parameters.Nodes("defaults")))
            this.Store(null, bound[parameter], ExpressionTypes.Of(value, scope), value);

          break;
      }
    }
  }

  /// <summary>Why a member of the tuple protocol a named tuple lacks is refused (#2099); <see langword="null"/> for any other attribute or class.</summary>
  private string? RecordMember(ClassModel type, PyNode attribute) => type.Kind != ClassKind.NamedTuple ? null : attribute.Text("attr") switch {
    "_replace" => $"'{this.File.Quote(attribute)}', a call of _replace with keywords that are not constant, with arguments by position or outside the module of the named tuple, is not supported by the Python frontend; name each field by a keyword (#2099)",
    string name when name.StartsWith(NamedTupleMembers.Make, System.StringComparison.Ordinal) => $"'{this.File.Quote(attribute.Node("value")!)}._make', a call of _make outside the module of the named tuple, is not supported by the Python frontend (#2109)",
    "_make" => $"'{this.File.Quote(attribute)}', {type.FieldTypes}, of a list that is no display, is not supported by the Python frontend: a list holds values of one type, so fields of several are made from a display, {this.File.Quote(attribute)}([a, b]) (#2109)",
    "_asdict" => $"'{this.File.Quote(attribute)}', {type.FieldTypes}, is not supported by the Python frontend: a dict holds values of one type, or scalars as the variant (#2109)",
    _ => null
  };

  /// <summary>An attribute read of an object or a class that has no such attribute: refused where it stands, before its unknown type would hide why.</summary>
  private void Attribute(PyNode attribute, Scope scope) {
    var owner = attribute.Node("value")!;
    var name = attribute.Text("attr")!;
    string? problem = null;
    var descriptor = PythonFrontend.UnsupportedClassDescriptor;
    if (owner.Is("Name") && scope.Resolve(owner) == Binding.Class && scope.Class(owner) is { } type) {
      // A class attribute (#1933), and a method called through its class: a static one, or one of a base called with its object.
      if (!(type.IsEnum && type.Members.Any(member => member.Name == name)) && type.ClassAttribute(name) is null
          && type.Method(name) is not { IsStatic: true } && !(this._callees.Contains(attribute) && type.Method(name) is { IsProperty: false }))
        problem = (type.Method(name) is null ? this.RecordMember(type, attribute) : null)
          ?? $"'{this.File.Quote(attribute)}, a class attribute,' is outside the first Python subset (dataclasses, simple final classes, enums); it is imported by #481";
    } else if (ExpressionTypes.Of(owner, scope) is var value && (value.Kind == PyKind.Optional ? value.Element! : value) is var target) {
      if (target.Kind == PyKind.Enum && name is not ("value" or "name"))
        problem = $"'{name} of a member of an enum' is outside the first Python subset (dataclasses, simple final classes, enums); it is imported by #481";

      if (target.Kind == PyKind.Object && target.Class!.Field(name) is null && target.Class.Method(name) is null && target.Class.ClassAttribute(name) is null && !(target.Class.IsException && name == "args")
          && Files.OsErrorAttribute(target, name) is null && PySys.ExitAttribute(target, name) is null) {
        problem = this.RecordMember(target.Class, attribute);
        if (problem is null) {
          descriptor = PythonFrontend.DynamicAttributeDescriptor;
          problem = $"attribute '{name}' of class '{target.Class.Name}' is created dynamically; only attributes assigned in __init__ or declared as dataclass fields are imported";
        }
      }
    }

    if (problem is not null && this._conflicts.Add($"attribute {attribute.Line},{attribute.Column}"))
      diagnostics.Add(this.File.At(attribute, descriptor, problem));
  }

  private void Call(FunctionModel? function, PyNode call, Scope scope) {
    var callee = call.Node("func")!;
    var arguments = call.Nodes("args");
    var keywords = call.Nodes("keywords");
    if (callee.Is("Attribute") && function is not null) {
      var method = callee.Text("attr")!;
      var receiver = ExpressionTypes.Of(callee.Node("value")!, scope);
      if (receiver.Kind == PyKind.List && method == "append" && arguments.Count == 1)
        this.Container(callee.Node("value")!, ExpressionTypes.Of(arguments[0], scope), scope, function);
      else if (receiver.Kind == PyKind.Set && method == "add" && arguments.Count == 1)
        this.Container(callee.Node("value")!, ExpressionTypes.Of(arguments[0], scope), scope, function);
      else if (receiver.Kind == PyKind.List && method == "extend" && arguments.Count == 1 && ExpressionTypes.Element(ExpressionTypes.Of(arguments[0], scope)) is { } extended)
        this.Container(callee.Node("value")!, extended, scope, function);
      else if (receiver.Kind == PyKind.List && method == "sort" && keywords.FirstOrDefault(keyword => keyword.Text("arg") == "key")?.Node("value") is { } key && (key.Is("Lambda") || key.Is("Name")))
        this.Applied(key, receiver.Element!, function, scope);
    }

    // Lambdas and functions passed to the built-ins take the elements of the sequence they are applied to.
    if (callee.Is("Name") && scope.Resolve(callee) == Binding.BuiltIn) {
      var name = callee.Text("id")!;
      PyNode? applied = name switch {
        "map" or "filter" when arguments.Count == 2 => arguments[0],
        "sorted" or "min" or "max" => keywords.FirstOrDefault(keyword => keyword.Text("arg") == "key")?.Node("value"),
        _ => null
      };
      if (applied is not null && !applied.Is("Lambda") && !applied.Is("Name"))
        applied = null;

      var source = name is "map" or "filter" ? arguments.ElementAtOrDefault(1) : arguments.ElementAtOrDefault(0);
      if (applied is not null && source is not null) {
        var element = name is "min" or "max" && arguments.Count > 1
          ? ExpressionTypes.Joined(arguments.Select(argument => ExpressionTypes.Of(argument, scope)))
          : ExpressionTypes.Element(ExpressionTypes.Of(source, scope)) ?? PyType.Unknown;
        this.Applied(applied, element, function, scope);
      }
    }

    this.Arguments(call, scope);
  }

  /// <summary>A lambda or a function of the import applied to the elements of a sequence: its parameter takes their type.</summary>
  private void Applied(PyNode applied, PyType element, FunctionModel? function, Scope scope) {
    if (applied.Is("Lambda"))
      foreach (var parameter in applied.Node("args")!.Nodes("args"))
        this.Store(function, bound[parameter], element, parameter);
    else if (scope.FunctionNamed(applied) is { } named && named.Arguments.FirstOrDefault() is { Hint: null } first)
      this.Store(named, first, element, applied);
  }

  /// <summary>
  /// The types a call through a value passes a lambda it can hold: an argument by position its parameter,
  /// or one more its <c>*args</c>; one by keyword the parameter of that name, or its <c>**kwargs</c> (#2065).
  /// </summary>
  private void LambdaArguments(PyNode call, PyNode lambda, Scope scope) {
    var parameters = lambda.Node("args")!;
    var named = parameters.Nodes("args");
    var positional = call.Nodes("args");
    foreach (var (argument, parameter) in positional.Zip(named))
      this.Store(null, bound[parameter], ExpressionTypes.Of(argument, scope), argument);

    if (parameters.Node("vararg") is { } vararg)
      foreach (var argument in positional.Skip(named.Count))
        this.Store(null, bound[vararg], PyType.TupleOf(ExpressionTypes.Of(argument, scope)), argument);

    foreach (var keyword in call.Nodes("keywords").Where(keyword => keyword.Text("arg") is not null)) {
      var value = keyword.Node("value")!;
      if (named.FirstOrDefault(parameter => parameter.Text("arg") == keyword.Text("arg")) is { } parameter)
        this.Store(null, bound[parameter], ExpressionTypes.Of(value, scope), value);
      else if (parameters.Node("kwarg") is { } kwarg)
        this.Store(null, bound[kwarg], PyType.Dict(PyType.Str, ExpressionTypes.Of(value, scope)), value);
    }
  }

  /// <summary>The types a call of a function of the import passes its parameters without a hint.</summary>
  private void Arguments(PyNode call, Scope scope) {
    // A call through a callback parameter passes its arguments to every function the parameter can hold (#1911).
    // So does a call of any function value (#2059): make(3)(n), ops['+'](a, b).
    var callee = call.Node("func")!;
    // And a call through a module constant or a global variable (#2066).
    var held = callee.Is("Name") ? scope.Resolve(callee) is Binding.Constant or Binding.Global ? ExpressionTypes.Of(callee, scope) : scope.Variable(callee)?.Type
      : callee.Is("Attribute") ? null : ExpressionTypes.Of(callee, scope);
    if (held is { Kind: PyKind.Function } value) {
      foreach (var function in value.Targets) {
        var accepting = function.Arguments.ToList();
        foreach (var (argument, parameter) in call.Nodes("args").Zip(accepting).Where(pair => pair.Second.Hint is null))
          this.Store(function, parameter, ExpressionTypes.Of(argument, scope), argument);
      }

      foreach (var lambda in value.Lambdas)
        this.LambdaArguments(call, lambda, scope);

      return;
    }

    var target = CallTarget(call, scope);
    if (target is null)
      return;

    var keywords = call.Nodes("keywords");
    var (called, calledModule) = target.Value;
    // B.m(self, …): the object the first argument, the arguments of the method after it (#1933).
    var arguments = Unbound(call, scope) ? [.. call.Nodes("args").Skip(1)] : call.Nodes("args");
    var parameters = called.Arguments.ToList();
    for (var index = 0; index < arguments.Count && index < parameters.Count; ++index)
      if (parameters[index].Hint is null)
        this.Store(called, parameters[index], ExpressionTypes.Of(arguments[index], scope), arguments[index]);

    foreach (var keyword in keywords)
      if (parameters.FirstOrDefault(parameter => parameter.Name == keyword.Text("arg")) is { Hint: null } parameter)
        this.Store(called, parameter, ExpressionTypes.Of(keyword.Node("value")!, scope), keyword);

    _ = calledModule;
  }

  /// <summary>Whether a call calls an instance method through its class, <c>B.m(self, …)</c>, with the object as its first argument (#1933).</summary>
  public static bool Unbound(PyNode call, Scope scope)
    => call.Node("func") is { Kind: "Attribute" } callee && callee.Node("value") is { Kind: "Name" } owner && scope.Resolve(owner) == Binding.Class
      && scope.Class(owner)!.Method(callee.Text("attr")!) is { IsStatic: false, IsProperty: false };

  /// <summary>The function of the import a call calls, with its module: a function, a nested one, a method, a constructor's <c>__init__</c>.</summary>
  public static (FunctionModel Function, ModuleModel Module)? CallTarget(PyNode call, Scope scope) {
    var callee = call.Node("func")!;
    if (callee.Is("Name")) {
      if (scope.FunctionNamed(callee) is { } function)
        return (function, scope.Module);

      if (scope.Resolve(callee) is Binding.Class or Binding.Import && scope.Class(callee)?.Method("__init__") is { } init)
        return (init, scope.Module);

      return null;
    }

    if (!callee.Is("Attribute"))
      return null;

    var owner = callee.Node("value")!;
    var name = callee.Text("attr")!;
    if (scope.UserModule(owner) is { } user)
      return user.Functions.TryGetValue(name, out var imported) ? (imported, user)
        : user.Classes.TryGetValue(name, out var type) && type.Method("__init__") is { } constructor ? (constructor, user) : null;

    if (owner.Is("Name") && scope.Resolve(owner) == Binding.Class)
      return scope.Class(owner)!.Method(name) is { IsProperty: false } method ? (method, scope.Module) : null;

    if (scope.SuperClass(owner) is { } @base)
      return @base.Method(name) is { IsStatic: false, IsProperty: false } inherited ? (inherited, scope.Module) : null;

    var receiver = ExpressionTypes.Of(owner, scope);
    if (receiver.Kind == PyKind.Optional)
      receiver = receiver.Element!;

    return receiver.Kind == PyKind.Object && receiver.Class!.Method(name) is { IsProperty: false } called ? (called, scope.Module) : null;
  }

  private void Store(FunctionModel? function, Variable variable, PyType type, PyNode at)
    => this.Merge($"{function?.Qualified ?? this._module.Name}.{variable.Name}", variable.Type, type, at, joined => variable.Type = joined);

  /// <summary>A value a generator yields: its element type is the join of every one.</summary>
  private void Yielded(FunctionModel function, PyType element, PyNode at)
    => this.Merge(function.Qualified + " result", function.Returns.Kind == PyKind.Iterator ? function.Returns.Element! : function.Returns, element, at,
      joined => function.Returns = PyType.Iterator(joined));

  private void Result(FunctionModel function, PyType type, PyNode at)
    => this.Merge(function.Qualified + " result", function.Returns, type, at, joined => function.Returns = joined);

  /// <summary>
  /// Joins a value into a place. Numbers of two types join to a variant, not the wider number: the
  /// place keeps each value as it is, <c>True</c> a bool and <c>1</c> an int (#2010).
  /// </summary>
  private void Merge(string what, PyType current, PyType type, PyNode at, System.Action<PyType> set) {
    if (type.Kind == PyKind.Unknown)
      return;

    if (PyTypes.Either(current, type) is not { } joined) {
      if (this._conflicts.Add(what))
        diagnostics.Add(this.File.At(at, PythonFrontend.MixedKindsDescriptor,
          $"'{what}' holds values of the types {current} and {type}, which no type of the import holds both of"));

      return;
    }

    if (joined != current) {
      set(joined);
      this._changed = true;
    }
  }

}
