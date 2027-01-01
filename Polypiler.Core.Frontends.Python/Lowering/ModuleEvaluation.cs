using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Resolution;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// Runs the statements of a module the way an import of it runs them: once, in source order, before any
/// of its functions is called. A module-level name takes the value of each assignment in turn - the
/// functions see the last one - and a parameter default is the value its expression has where the
/// <c>def</c> stands, never one evaluated per call. The value of an expression is worked out by its IR,
/// lowered as a function would lower it and run by the IR interpreter: the source itself is never run.
/// What the statements can hold is constant - numbers, strings, tuples, tables of numbers built by
/// displays or comprehensions; a default of a mutable type, one object shared by every call, is refused.
/// </summary>
internal sealed class ModuleEvaluation(LoweringContext context, Typing.TypeInference typing, List<Diagnostic> diagnostics) {

  private int _made;

  /// <summary>The index of the module-level statement that runs.</summary>
  private int _at;

  /// <summary>Runs the statements of a module.</summary>
  public void Run(ModuleModel module) {
    var lowering = new FunctionLowering(context, module, null);
    for (this._at = 0; this._at < module.Statements.Count; ++this._at) {
      var statement = module.Statements[this._at];
      try {
        if (!this.Deferred(module, statement))
          this.Statement(module, lowering, statement);
      } catch (Refusal refusal) {
        diagnostics.Add(refusal.Diagnostic);
      }
    }

    this.Reassigned(module);

    // A nested function's defaults are evaluated where its def runs, in its function: of the import, those of constants only.
    foreach (var function in module.AllFunctions.Where(function => function.Parent is not null))
      foreach (var parameter in function.Parameters.Where(parameter => parameter.Default is not null)) {
        try {
          parameter.DefaultValue = this.Default(module, lowering, parameter);
        } catch (Refusal refusal) {
          diagnostics.Add(refusal.Diagnostic);
        }
      }
  }

  /// <summary>
  /// Whether a statement is one the initializer runs where the module is imported (#2028): an
  /// assignment to one name whose value calls a function or a class of the module, reads a name such
  /// an assignment gave its value, or assigns such a name again. The name becomes a variable of the
  /// module, typed by inference; until then its value is not known.
  /// </summary>
  private bool Deferred(ModuleModel module, PyNode statement) {
    if (statement.Kind is not ("Assign" or "AnnAssign" or "AugAssign") || statement.Node("value") is not { } value)
      return false;

    var targets = statement.Is("Assign") ? statement.Nodes("targets") : [statement.Node("target")!];
    var reads = ScopeResolver.Walk(value).Where(node => node.Is("Name") && module.DeferredNames.ContainsKey(node.Text("id")!)).ToList();
    var calls = SubsetCheck.ModuleCalls(module, value, name => ScopeResolver.Resolve(null, module, name.Text("id")!, context.Bound, name)).Any();
    var again = targets.Any(target => target.Is("Name") && module.DeferredNames.ContainsKey(target.Text("id")!));
    // A statement of a branch, and the number of the branch taken, only the running module knows (#2039).
    var guard = module.Guards.GetValueOrDefault(statement);
    if (!calls && reads.Count == 0 && !again && guard is null && !module.Branches.Contains(statement) && !this.Container(module, value))
      return false;

    if (statement.Is("AugAssign") || targets.Count != 1 || !targets[0].Is("Name"))
      throw module.File.Refuse(statement, PythonFrontend.UnsupportedStatementDescriptor,
        $"statement 'module-level {module.File.Quote(statement)}, which reads or assigns a variable whose value calls code of the module,' is not supported by the Python frontend");

    var target = targets[0];
    var name = target.Text("id")!;
    if (module.GlobalVariables.TryGetValue(name, out var global)) {
      // A function value functions rebind through global (#2066) is given by the initializer, once the functions are typed.
      if (calls || reads.Count > 0 || again || guard is not null || module.Branches.Contains(statement) || !this.Function(module, value))
        throw module.File.Refuse(target, PythonFrontend.UnsupportedStatementDescriptor,
          $"statement 'module variable {name}, which functions assign through global and whose value calls code of the module,' is not supported by the Python frontend");

      global.Deferred = true;
    }

    if (guard is not null && !module.DeferredNames.ContainsKey(name) && module.Constants.ContainsKey(name))
      this.Earlier(module, name);

    module.DeferredNames.TryAdd(name, PyType.Unknown);
    module.Constants[name] = new ConstantValue(module.DeferredNames[name], null, null);
    module.Deferred.Add(new DeferredValue(null, name, value, statement, this._at) { Guard = guard });
    return true;
  }

  /// <summary>
  /// Whether a value is a dict, or a list that is no table of ints, floats or members of an enum (#2057):
  /// a variable of the module the initializer gives its value, which every function reads and changes.
  /// </summary>
  private bool Container(ModuleModel module, PyNode value) => typing.ModuleType(module, value) switch {
    { Kind: PyKind.Dict } => true,
    // A function value (#2066): its type is known only once the functions are typed.
    { Kind: PyKind.Function } => true,
    { Kind: PyKind.List } list => list.Element!.Kind is not (PyKind.Int or PyKind.Float or PyKind.Enum),
    _ => false
  };

  /// <summary>Whether a module-level value is a function value: a function of the module, a lambda, a choice of them (#2066).</summary>
  private bool Function(ModuleModel module, PyNode value) => typing.ModuleType(module, value).Kind == PyKind.Function;

  /// <summary>
  /// The value a name a branch assigns has before the module-level <c>if</c> (#2039): the branch not taken
  /// leaves it, so the initializer gives the variable of the module that value first, where the module
  /// assigned it. The assignment is one of one name; any other is refused.
  /// </summary>
  private void Earlier(ModuleModel module, string name) {
    var position = Enumerable.Range(0, this._at).Last(position => Bound(module.Statements[position]).Contains(name));
    var statement = module.Statements[position];
    var targets = statement.Nodes("targets");
    if (!statement.Is("AnnAssign") && !(statement.Is("Assign") && targets.Count == 1 && targets[0].Is("Name")))
      throw module.File.Refuse(statement, PythonFrontend.UnsupportedStatementDescriptor,
        $"statement 'module-level {module.File.Quote(statement)}, whose name a module-level if assigns again,' is not supported by the Python frontend");

    // The number of the branch taken is given its value after it, so the value goes before the first value given after it.
    module.Deferred.Insert(module.Deferred.FindIndex(deferred => deferred.Position > position), new DeferredValue(null, name, statement.Node("value")!, statement, position));
  }

  /// <summary>The names a module-level statement assigns: none for a def or a class.</summary>
  private static IEnumerable<string> Bound(PyNode statement)
    => statement.Kind is "Assign" or "AnnAssign" or "AugAssign" ? Collector.Assigned(statement).Select(target => target.Text("id")!) : [];

  /// <summary>
  /// Refuses a deferred value after which the module assigns a constant again: the code it calls reads
  /// the constant's last value where CPython's reads the one it has at that point (#2028).
  /// </summary>
  private void Reassigned(ModuleModel module) {
    var assigned = module.Statements.Select(statement => statement.Kind is "Assign" or "AnnAssign" or "AugAssign"
      ? (statement.Is("Assign") ? statement.Nodes("targets") : [statement.Node("target")!]).SelectMany(target => target.Is("Tuple") ? target.Nodes("elts") : [target])
        .Where(target => target.Is("Name")).Select(target => target.Text("id")!).ToHashSet()
      : []).ToList();
    foreach (var deferred in module.Deferred.Where(deferred => deferred.Name is not null)) {
      var at = deferred.Position;
      var before = assigned.Take(at + 1).SelectMany(names => names).Where(name => !module.DeferredNames.ContainsKey(name)).ToHashSet();
      if (assigned.Skip(at + 1).SelectMany(names => names).FirstOrDefault(before.Contains) is { } again)
        diagnostics.Add(module.File.At(deferred.Statement, PythonFrontend.UnsupportedStatementDescriptor,
          $"statement 'module-level {module.File.Quote(deferred.Statement)}, after which the module assigns {again} again,' is not supported by the Python frontend"));
    }
  }

  private void Statement(ModuleModel module, FunctionLowering lowering, PyNode statement) {
    switch (statement.Kind) {
      case "FunctionDef":
        foreach (var parameter in module.Functions[statement.Text("name")!].Parameters.Where(parameter => parameter.Default is not null))
          parameter.DefaultValue = this.Default(module, lowering, parameter);

        return;
      case "ClassDef":
        var type = module.Classes[statement.Text("name")!];
        foreach (var parameter in type.InitParameters.Concat(type.Methods.Values.Where(method => method.Name != "__init__").SelectMany(method => method.Parameters))
          .Where(parameter => parameter.Default is not null && parameter.DefaultValue is null))
          parameter.DefaultValue = this.Default(module, lowering, parameter);

        return;
      case "AugAssign":
        var augmented = statement.Node("target")!;
        this.Assign(module, augmented, this.Evaluate(module, statement, () => lowering.ModuleAugmented(statement), augmented.Text("id")!));
        return;
    }

    var value = statement.Node("value")!;
    var targets = statement.Is("Assign") ? statement.Nodes("targets") : [statement.Node("target")!];
    foreach (var target in targets) {
      if (target.Is("Tuple")) {
        var names = target.Nodes("elts");
        var items = value.Is("Tuple") && value.Nodes("elts").Count == names.Count ? value.Nodes("elts") : null;
        if (items is null)
          throw module.File.Refuse(value, PythonFrontend.UnsupportedStatementDescriptor, $"statement 'module-level unpacking of {module.File.Quote(value)}' is not supported by the Python frontend");

        // Every value is evaluated before the first name is assigned.
        var evaluated = names.Zip(items).Select(pair => this.Evaluate(module, lowering, pair.Second, null, pair.First.Text("id")!)).ToList();
        foreach (var (name, item) in names.Zip(evaluated))
          this.Assign(module, name, item);

        continue;
      }

      // A module variable that starts as None takes its type from what functions assign it (#2011).
      var none = value.Is("Constant") && value.ConstantKind == "none" && module.GlobalVariables.ContainsKey(target.Text("id")!);
      this.Assign(module, target, none ? new ConstantValue(PyType.None, null, null) : this.Evaluate(module, lowering, value, null, target.Text("id")!));
    }
  }

  private void Assign(ModuleModel module, PyNode target, ConstantValue value) {
    var name = target.Text("id")!;
    module.Constants[name] = value;
    if (module.GlobalVariables.TryGetValue(name, out var global)) {
      // A str starts a variable too (#1985): one that functions assign another type is a variant.
      if (!(value.Value switch { IrConst or IrBigConst => value.Type.IsNumber, IrStrConst => true, null => value.Type.Kind == PyKind.None, _ => false }))
        throw module.File.Refuse(target, PythonFrontend.UnsupportedStatementDescriptor,
          $"statement 'module variable {name} of the type {value.Type}' is not supported by the Python frontend: a variable functions assign through global starts as a number, a truth value, a str or None");

      global.Initial = value;
      if (PyTypes.Join(global.Type, value.Type) is { } joined)
        global.Type = joined;
    }
  }

  /// <summary>
  /// The value of a parameter's default: evaluated now, once; one of a mutable type is refused. One
  /// that calls a function or a class of the module is evaluated where the module is loaded, into a
  /// variable of its own, which every call without the argument reads (#2018): none yet.
  /// </summary>
  private ConstantValue? Default(ModuleModel module, FunctionLowering lowering, Variable parameter) {
    var node = parameter.Default!;
    if (SubsetCheck.ModuleCalls(module, node, name => ScopeResolver.Resolve(null, module, name.Text("id")!, context.Bound, name)).Any()) {
      if (!module.Deferred.Any(deferred => deferred.Parameter == parameter))
        module.Deferred.Add(new DeferredValue(parameter, null, node, node, this._at));

      return null;
    }

    // A display or a construction of a mutable object is refused by its form, before its elements would need a type.
    if (node.Kind is "List" or "ListComp" or "Dict" or "Set" or "DictComp" or "SetComp"
        || (node.Is("Call") && node.Node("func") is { Kind: "Name" } callee && callee.Text("id") is "list" or "bytearray" or "dict" or "set"))
      throw module.File.Refuse(node, PythonFrontend.MutableDefaultDescriptor, $"the default of parameter '{parameter.Name}' is a mutable object shared across calls");

    var value = this.Evaluate(module, lowering, parameter.Default!, null, parameter.Name);
    if (value.Type.Kind is PyKind.List or PyKind.ByteArray or PyKind.Table or PyKind.Object or PyKind.Dict or PyKind.Set)
      throw module.File.Refuse(parameter.Default!, PythonFrontend.MutableDefaultDescriptor, $"the default of parameter '{parameter.Name}' is a mutable object shared across calls");

    return value;
  }

  /// <summary>The value of a module-level expression: a constant of the IR, or a table of the module.</summary>
  private ConstantValue Evaluate(ModuleModel module, FunctionLowering lowering, PyNode expression, PyType? expected, string name) {
    typing.ModuleExpression(module, expression);
    return this.Evaluate(module, expression, () => lowering.ModuleValue(expression, expected), name);
  }

  /// <summary>The value of a module-level expression lowered by a function: a constant of the IR, or a table of the module.</summary>
  private ConstantValue Evaluate(ModuleModel module, PyNode expression, Func<(List<IrStmt> Prefix, IrExpr Value, PyType Type, List<IrLocal> Locals)> lower, string name) {
    var (prefix, value, type, locals) = lower();
    if (prefix.Count == 0 && IsConstant(value))
      return new ConstantValue(type, value, null);

    if (type.Kind == PyKind.Tuple && !Tuples.IsStruct(type))
      throw module.File.Refuse(expression, PythonFrontend.UnsupportedStatementDescriptor,
        $"statement 'module-level {module.File.Quote(expression)}' of the type {type} is not supported by the Python frontend: a module-level tuple that holds a str or a reference is a display of constants");

    // A dict, and a list of other elements than a table holds, the initializer gives their values (#2057).
    if (type.Kind is PyKind.Object or PyKind.Iterator or PyKind.Range or PyKind.None or PyKind.Optional or PyKind.Set)
      throw module.File.Refuse(expression, PythonFrontend.UnsupportedStatementDescriptor,
        $"statement 'module-level {module.File.Quote(expression)}' of the type {type} is not supported by the Python frontend");

    // A list is read back as an array: the table every function then reads. Only the interpreter runs it, so its ints stay exact.
    var result = type.Kind == PyKind.List ? new IrCollection(IrCollectionOp.ListCopyToArray, IrType.Array(PyTypes.Ir(type.Element!)), [value]) : value;
    var function = new IrFunction("__value", true, result.Type, [], locals, Block([.. prefix, Return(result)]));
    // The helpers of the semantics table it calls, as the module will hold them: a str method such as upper (the case tables) among them.
    IrFunction[] own = [function, .. context.Helpers.Functions, .. context.Made, .. Tuples.Current.Constructors];
    var made = own.Select(item => item.Name).ToHashSet();
    var semantics = Semantics.PyHelpers.Closure(own.SelectMany(item => IrTree.Nodes(item.Body)).OfType<IrCall>().Select(call => call.Function)
        .Where(called => called.StartsWith(Semantics.PyHelpers.Prefix, StringComparison.Ordinal)).Distinct()).Where(item => !made.Contains(item.Name)).ToList();
    var probe = new IrModule(module.Name, [.. own, .. semantics], Semantics.PyHelpers.Constants(semantics)) {
      Types = [.. Tuples.Current.Structs, .. Tuples.Current.Classes, .. context.Types, .. Semantics.PyHelpers.Types(semantics)], Globals = [.. context.Tables]
    };
    object? host;
    try {
      host = IrInterpreter.Call(probe, "__value", []);
    } catch (IrException exception) {
      throw module.File.Refuse(expression, PythonFrontend.UnsupportedStatementDescriptor,
        $"statement 'module-level {module.File.Quote(expression)}, which raises {Classes.PythonName(exception.Class)} when the module is imported,' is not supported by the Python frontend");
    }

    // A table read again, such as U = T, is a table of its own with the same values: no function writes one.
    if (type.Kind is PyKind.List or PyKind.Table) {
      var element = type.Element!;
      var values = ((Array)host!).Cast<object>().Select(item => Fit(Constant(element, item), PyTypes.Held(element))).ToList();
      var array = IrType.Array(PyTypes.Held(element));
      var table = new IrGlobal(Unique(module, name), array, Intrinsic(IrIntrinsicOp.ArrayOf, array, values));
      context.Tables.Add(table);
      return new ConstantValue(PyType.Table(element), null, table);
    }

    return new ConstantValue(type, Constant(type, host), null);
  }

  private string Unique(ModuleModel module, string name) {
    var candidate = (module.IsMain ? "" : module.Name.Replace('.', '_') + "_") + name;
    while (context.Tables.Any(table => table.Name == candidate) || module.Functions.ContainsKey(candidate))
      candidate = $"{name}_{++this._made}";

    return candidate;
  }

  /// <summary>Whether an expression is a constant of the IR: a number, a truth value, a string, or a tuple or array of them.</summary>
  private static bool IsConstant(IrExpr value) => value switch {
    IrConst or IrBigConst or IrStrConst => true,
    IrStructNew made => made.Arguments.All(IsConstant),
    // A tuple that holds a str or a reference (#2107) is made where it is read: it never changes, so each read is as good as the one.
    IrNew made when Tuples.IsClass(made.Type) => made.Arguments.All(IsConstant),
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } array => array.Arguments.All(IsConstant),
    _ => false
  };

  /// <summary>The constant expression of a value the interpreter gave.</summary>
  private static IrExpr Constant(PyType type, object? value) => type.Kind switch {
    PyKind.Bool => Bool((bool)value!),
    PyKind.Int => Big(value is BigInteger big ? big : System.Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)),
    PyKind.Float => Float(System.Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)),
    PyKind.Str => new IrStrConst((string)value!),
    PyKind.Enum => new IrConst(PyTypes.Ir(type), System.Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)),
    PyKind.Bytes or PyKind.ByteArray => Intrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.U8), [.. ((byte[])value!).Select(octet => (IrExpr)new IrConst(IrType.U8, octet))]),
    // Every other kind is refused before the interpreter runs, so what is left is a tuple.
    _ => new IrStructNew(PyTypes.Ir(type), [.. type.Items.Zip((object?[])value!).Select(pair => Fit(Constant(pair.First, pair.Second), PyTypes.Held(pair.First)))])
  };

}
