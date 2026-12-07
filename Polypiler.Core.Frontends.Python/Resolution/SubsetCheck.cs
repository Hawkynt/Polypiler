using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Lowering;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Typing;

namespace Polypiler.Core.Frontends.Python.Resolution;

/// <summary>
/// Refuses, with the diagnostic of its family, every construct of a function outside the subset the
/// import supports, before any type is inferred: so that what follows sees only constructs it knows.
/// What only the types decide - a method a receiver does not have, an operation of two types - the
/// lowering refuses.
/// </summary>
internal sealed class SubsetCheck(ModuleModel module, IReadOnlyDictionary<PyNode, Variable> bound, List<Diagnostic> diagnostics) {

  /// <summary>The methods of strings and bytes the import refuses, by name.</summary>
  public static readonly IReadOnlySet<string> RefusedStringMethods = new HashSet<string> {
    "hex", "fromhex", "isdigit", "isalpha", "isalnum", "isspace", "isupper", "islower", "title",
    "capitalize", "swapcase", "expandtabs", "translate", "maketrans"
  };

  /// <summary>The methods of dicts and sets the import refuses, by name.</summary>
  public static readonly IReadOnlySet<string> RefusedDictMethods = new HashSet<string> {
    "popitem", "union", "intersection", "difference", "symmetric_difference", "issubset", "issuperset", "isdisjoint", "fromkeys"
  };

  private FunctionModel? _function;
  private SourceFile File => module.File;

  /// <summary>Whether the statement being checked stands in an <c>except</c> clause, where a bare <c>raise</c> raises again.</summary>
  private int _handlers;

  /// <summary>How deep the statement being checked stands in loops and conditionals, where a nested <c>def</c> is refused.</summary>
  private int _conditional;

  /// <summary>Whether the statement being checked stands in a <c>finally</c> block, which nothing may leave.</summary>
  private int _finally;

  /// <summary>Checks the expressions of the module's own statements, which run once, at import.</summary>
  public void CheckModule() {
    this._function = null;
    foreach (var statement in module.Statements.Where(statement => statement.Kind is "Assign" or "AnnAssign" or "AugAssign")) {
      // The value of an assignment to one name may call code of the module: the initializer runs it at import (#2028).
      this._initialized = statement.Kind is "Assign" or "AnnAssign" && (statement.Is("Assign") ? statement.Nodes("targets") : [statement.Node("target")!]) is [{ Kind: "Name" }];
      foreach (var expression in ScopeResolver.Expressions(statement).Where(expression => !expression.Is("Name") || statement.Is("AugAssign")))
        this.Expression(expression);
    }

    this._initialized = false;
  }

  /// <summary>Whether the expressions checked are the value of a module-level assignment to one name, which the initializer may run (#2028).</summary>
  private bool _initialized;

  /// <summary>Checks the body of a function and of the functions nested in it; every construct outside the subset adds a diagnostic.</summary>
  public void Check(FunctionModel function) {
    // A default runs where the def runs, in the scope around the function.
    this._function = function.Parent;
    if (function.Parent is not null)
      this.Defaults(function.Parameters);

    this._function = function;
    foreach (var statement in function.Body)
      this.Statement(statement);

    foreach (var nested in function.Nested.Values)
      this.Check(nested);
  }

  /// <summary>
  /// A default of a nested function that calls a function or a class of the module runs that code
  /// each time the enclosing function runs the def: refused by name (#1380). One of a function, a
  /// method or a dataclass field of the module runs once, at import, into a variable of its own (#2018).
  /// </summary>
  private void Defaults(IEnumerable<Variable> parameters) {
    foreach (var parameter in parameters.Where(parameter => parameter.Default is not null))
      foreach (var call in ModuleCalls(module, parameter.Default!, this.Resolve))
        this.Refuse(call, PythonFrontend.UnsupportedStatementDescriptor,
          $"statement 'call of {call.Node("func")!.Text("id")} in the default of parameter '{parameter.Name}', which runs code of the module where the def runs,' is not supported by the Python frontend");
  }

  /// <summary>The calls of a function or a class of the module an expression makes, but those of an enum or an exception class.</summary>
  /// <param name="module">The module.</param>
  /// <param name="expression">The expression.</param>
  /// <param name="resolve">What a name binds where the expression stands.</param>
  public static IEnumerable<PyNode> ModuleCalls(ModuleModel module, PyNode expression, System.Func<PyNode, Binding> resolve)
    => ScopeResolver.Walk(expression).Where(node => node.Is("Call") && node.Node("func")!.Is("Name") && resolve(node.Node("func")!) switch {
      Binding.Function or Binding.Nested => true,
      Binding.Class => Classes.Of(module, node.Node("func")!.Text("id")!) is { IsEnum: false, IsException: false },
      _ => false
    });

  private void Refuse(PyNode node, DiagnosticDescriptor descriptor, string message) => diagnostics.Add(this.File.At(node, descriptor, message));

  private string Quote(PyNode node) => this.File.Quote(node);

  private void Statement(PyNode statement) {
    switch (statement.Kind) {
      case "Expr":
        var value = statement.Node("value")!;
        // A string or another constant as a statement is a docstring or does nothing; yield is a statement of a generator.
        if (value.Is("Yield") || value.Is("YieldFrom")) {
          if (value.Node("value") is { } yielded)
            this.Expression(yielded);
        } else if (!value.Is("Constant")) {
          this.Expression(value);
        }

        break;
      case "Return":
        if (this._finally > 0)
          this.Refuse(statement, PythonFrontend.UnsupportedExceptionDescriptor, "exception construct 'return in finally' is not supported by the Python frontend");

        // A rich comparison (#1946) returns a truth value or NotImplemented; None would be the result of the operator.
        var comparison = this._function is { Owner.Kind: ClassKind.Plain, IsStatic: false } method && ClassCollector.Reflected.ContainsKey(method.Name);
        if (comparison && statement.Node("value") is null or { Kind: "Constant", ConstantKind: "none" })
          this.Refuse(statement, PythonFrontend.UnsupportedClassDescriptor, $"'the comparison {this._function!.Owner!.Name}.{this._function.Name} returning None' is outside the first Python subset (dataclasses, simple final classes, enums); it is imported by #1946");
        else if (comparison && statement.Node("value") is { Kind: "Name" } declined && declined.Text("id") == "NotImplemented" && this.Resolve(declined) == Binding.BuiltIn)
          break;
        else if (statement.Node("value") is { } returned && !(returned.Is("Constant") && returned.ConstantKind == "none")) {
          this.ReturnedIterator(statement, returned);
          this.Expression(returned);
        }

        break;
      case "Assign":
        this.Assign(statement);
        break;
      case "AugAssign":
        this.Target(statement.Node("target")!, false);
        this.Operator(statement, statement.Operator()!);
        this.Expression(statement.Node("value")!);
        break;
      case "AnnAssign":
        this.Target(statement.Node("target")!, false);
        if (statement.Node("value") is { } annotated)
          this.Expression(annotated);

        break;
      case "If":
      case "While":
        this.Expression(statement.Node("test")!);
        ++this._conditional;
        this.Statements(statement);
        --this._conditional;
        break;
      case "For":
        this.Target(statement.Node("target")!, true);
        this.Expression(statement.Node("iter")!);
        ++this._conditional;
        this.Statements(statement);
        --this._conditional;
        break;
      case "Match":
        this.Match(statement);
        break;
      case "Assert":
        this.Expression(statement.Node("test")!);
        if (statement.Node("msg") is { } message && !(message.Is("Constant") && message.ConstantKind == "str"))
          this.Refuse(message, PythonFrontend.UnsupportedStatementDescriptor, "statement 'assert' with a message other than a string literal is not supported by the Python frontend");

        break;
      case "Break" or "Continue":
        if (this._finally > 0)
          this.Refuse(statement, PythonFrontend.UnsupportedExceptionDescriptor, $"exception construct '{statement.Kind.ToLowerInvariant()} in finally' is not supported by the Python frontend");

        break;
      case "Pass":
        break;
      case "Raise":
        this.Raise(statement);
        break;
      case "Try":
        this.Try(statement);
        break;
      case "FunctionDef":
        this.Nested(statement);
        break;
      case "AsyncFunctionDef":
        this.Refuse(statement, PythonFrontend.EscapingFunctionDescriptor, Escaping(statement.Text("name")!) + " (coroutines: #752)");
        break;
      case "Global":
        foreach (var name in statement.Texts("names").Where(name => !module.GlobalVariables.ContainsKey(name)))
          this.Refuse(statement, PythonFrontend.UnresolvedDescriptor, $"'global {name}' is neither part of this import nor in the Python call map: '{name}' is assigned at no module level");

        break;
      case "Nonlocal":
        foreach (var name in statement.Texts("names").Where(name => this._function!.Parent?.Find(name) is null))
          this.Refuse(statement, PythonFrontend.UnresolvedDescriptor, $"'nonlocal {name}' is neither part of this import nor in the Python call map: no enclosing function binds '{name}'");

        break;
      case "With":
        // What WithExpansion left: an item outside the subset. An async with stands only in a coroutine, which is refused before its body is read.
        var managers = WithExpansion.Managers(module.Node);
        var refused = statement.Nodes("items").Select(item => (Item: item, Construct: WithExpansion.Refusal(item, managers, this.Quote))).First(item => item.Construct is not null);
        this.Refuse(refused.Item.Node("context_expr")!, PythonFrontend.UnsupportedExceptionDescriptor, $"exception construct '{refused.Construct}' is not supported by the Python frontend");
        break;
      case "TryStar":
        this.Refuse(statement, PythonFrontend.UnsupportedExceptionDescriptor, "exception construct 'except*' is not supported by the Python frontend");
        break;
      case "Delete":
        foreach (var target in statement.Nodes("targets"))
          this.Delete(target);

        break;
      case "Import" or "ImportFrom":
        this.Refuse(statement, PythonFrontend.UnresolvedDescriptor, $"'{this.Quote(statement)}' is neither part of this import nor in the Python call map: an import inside a function");
        break;
      case "ClassDef":
        this.Refuse(statement, PythonFrontend.UnsupportedClassDescriptor, $"'nested class {statement.Text("name")}' is outside the first Python subset (dataclasses, simple final classes, enums)");
        break;
      default:
        this.Refuse(statement, PythonFrontend.UnsupportedStatementDescriptor, $"statement '{Keyword(statement)}' is not supported by the Python frontend");
        break;
    }
  }

  private void Statements(PyNode statement) {
    foreach (var field in new[] { "body", "orelse" })
      foreach (var inner in statement.Nodes(field))
        this.Statement(inner);
  }

  private static string Keyword(PyNode statement) => statement.Kind switch {
    "TypeAlias" => "type",
    _ => statement.Kind.ToLowerInvariant()
  };

  /// <summary>The message of a function value that escapes, a generator or a coroutine.</summary>
  public static string Escaping(string name)
    => $"the function value '{name}' escapes, or '{name}' is a generator or coroutine; only direct calls, nested functions called by name, lambdas passed to the listed built-ins and functions passed to a callback parameter are imported";

  private void Nested(PyNode statement) {
    var name = statement.Text("name")!;
    if (this._conditional > 0)
      this.Refuse(statement, PythonFrontend.UnsupportedFunctionDescriptor, $"'def {name} inside a loop or conditional' is not supported for functions by the Python frontend");
    else if (Collector.Feature(statement) is { } feature)
      this.Refuse(statement, PythonFrontend.UnsupportedFunctionDescriptor, $"'{feature}' is not supported for functions by the Python frontend");
    else if (this._function!.Nested.TryGetValue(name, out var nested) && !ReferenceEquals(nested.Node, statement))
      this.Refuse(statement, PythonFrontend.UnsupportedFunctionDescriptor, $"'redefinition of {name}' is not supported for functions by the Python frontend");
  }

  private void Raise(PyNode statement) {
    if (statement.Node("exc") is not { } raised) {
      if (this._handlers == 0)
        this.Refuse(statement, PythonFrontend.UnsupportedExceptionDescriptor, "exception construct 'raise outside an except clause' is not supported by the Python frontend");

      return;
    }

    this.Exception(raised, "raise");

    // raise E from C: C is None, a class of exception or an exception, and is made after E.
    if (statement.Node("cause") is { } cause)
      this.Exception(cause, "raise … from");
  }

  /// <summary>An exception a <c>raise</c> makes: a class of exception, a call of one with at most a message, or a value.</summary>
  private void Exception(PyNode raised, string construct) {
    var callee = raised.Is("Call") ? raised.Node("func")! : raised;
    // struct.error is a class of exception too (#2016).
    var structError = Classes.IsStructError(module, callee, this.Resolve);
    if (structError || callee.Is("Name") && this.Resolve(callee) == Binding.Class) {
      if (!structError && Classes.Of(module, callee.Text("id")!) is { IsException: false })
        this.Refuse(raised, PythonFrontend.UnsupportedExceptionDescriptor, $"exception construct '{construct} {this.Quote(raised)}, which is no exception' is not supported by the Python frontend");

      if (raised.Is("Call")) {
        if (raised.Nodes("keywords").Count > 0 || raised.Nodes("args").Count > 1)
          this.Refuse(raised, PythonFrontend.UnsupportedExceptionDescriptor, $"exception construct 'an exception made with other arguments than a message: {this.Quote(raised)}' is not supported by the Python frontend");

        foreach (var argument in raised.Nodes("args"))
          this.Expression(argument);
      }

      return;
    }

    this.Expression(raised);
  }

  private void Try(PyNode statement) {
    foreach (var inner in statement.Nodes("body"))
      this.Statement(inner);

    foreach (var handler in statement.Nodes("handlers")) {
      if (handler.Node("type") is { } type) {
        var names = type.Is("Tuple") ? type.Nodes("elts") : [type];
        foreach (var name in names) {
          if (Classes.IsStructError(module, name, this.Resolve))
            continue;

          // A class of the module or of another module of the import (#1955), by its name or as m.C.
          var named = name.Is("Name") ? this.Resolve(name) == Binding.Class
            : name is { Kind: "Attribute" } && name.Node("value") is { Kind: "Name" } owner && this.Resolve(owner) == Binding.Import;
          if (!named || Classes.Named(module, name) is not { IsException: true })
            this.Refuse(name, PythonFrontend.UnsupportedExceptionDescriptor, $"exception construct 'except {this.Quote(name)}, which names no exception class' is not supported by the Python frontend");
        }
      }

      ++this._handlers;
      foreach (var inner in handler.Nodes("body"))
        this.Statement(inner);

      --this._handlers;
    }

    foreach (var inner in statement.Nodes("orelse"))
      this.Statement(inner);

    ++this._finally;
    foreach (var inner in statement.Nodes("finalbody"))
      this.Statement(inner);

    --this._finally;
  }

  private void Delete(PyNode target) {
    switch (target.Kind) {
      case "Subscript" when target.Node("slice") is { Kind: "Slice" }:
        this.Refuse(target, PythonFrontend.UnsupportedSliceDescriptor, $"slice form 'del {this.Quote(target)}' is not supported; slices are imported as values only");
        break;
      case "Subscript":
        // del d[k] of a dict; the lowering refuses it of a list.
        this.Expression(target.Node("value")!);
        this.Expression(target.Node("slice")!);
        break;
      case "Attribute":
        this.Refuse(target, PythonFrontend.DynamicAttributeDescriptor, $"attribute '{target.Text("attr")}' of class '{this.Quote(target.Node("value")!)}' is created dynamically; only attributes assigned in __init__ or declared as dataclass fields are imported (del)");
        break;
      default:
        this.Refuse(target, PythonFrontend.UnsupportedStatementDescriptor, "statement 'del' is not supported by the Python frontend");
        break;
    }
  }

  private void Assign(PyNode statement) {
    foreach (var target in statement.Nodes("targets")) {
      this.Target(target, false);
      if (target.Kind is "Tuple" or "List" && statement.Node("value") is { Kind: "Tuple" or "List" } values && values.Nodes("elts").Count != target.Nodes("elts").Count)
        this.Refuse(statement, PythonFrontend.UnsupportedStatementDescriptor, "statement 'tuple assignment whose right side is no tuple of as many values' is not supported by the Python frontend");
    }

    this.Expression(statement.Node("value")!);
  }

  private void Target(PyNode target, bool loop) {
    switch (target.Kind) {
      case "Name":
        return;
      case "Tuple" or "List":
        foreach (var element in target.Nodes("elts")) {
          if (!element.Is("Name"))
            this.Refuse(element, PythonFrontend.UnsupportedStatementDescriptor, $"statement '{(element.Is("Starred") ? "starred assignment target" : "nested tuple assignment")}' is not supported by the Python frontend");
        }

        return;
      case "Subscript" when !loop:
        if (target.Node("slice")!.Is("Slice"))
          this.Refuse(target, PythonFrontend.UnsupportedSliceDescriptor, $"slice form '{this.Quote(target)} = …' is not supported; slices are imported as values only");
        else
          this.Subscript(target);

        return;
      case "Attribute" when !loop:
        this.Expression(target.Node("value")!);
        return;
      default:
        this.Refuse(target, PythonFrontend.UnsupportedStatementDescriptor, $"statement '{(target.Is("Starred") ? "starred assignment target" : loop ? "a loop variable other than names" : "assignment to " + this.Quote(target))}' is not supported by the Python frontend");
        return;
    }
  }

  private void Match(PyNode statement) {
    this.Expression(statement.Node("subject")!);
    foreach (var matchCase in statement.Nodes("cases")) {
      this.Pattern(matchCase.Node("pattern")!, true);
      if (matchCase.Node("guard") is { } guard)
        this.Expression(guard);

      ++this._conditional;
      foreach (var inner in matchCase.Nodes("body"))
        this.Statement(inner);

      --this._conditional;
    }
  }

  /// <summary>Checks a pattern: literals, members of an enum, alternatives of them, a capture, the wildcard.</summary>
  private void Pattern(PyNode pattern, bool top) {
    switch (pattern.Kind) {
      case "MatchValue" when Literal(pattern.Node("value")!) || this.Member(pattern.Node("value")!):
      case "MatchSingleton":
        return;
      case "MatchAs" when pattern.Node("pattern") is null && (top || pattern.Text("name") is null):
        return;
      case "MatchOr":
        foreach (var alternative in pattern.Nodes("patterns"))
          this.Pattern(alternative, false);

        return;
      default:
        this.Refuse(pattern, PythonFrontend.UnsupportedPatternDescriptor, $"match pattern '{this.Quote(pattern)}' is not supported; supported are literals, members of an enum, '|', captures, '_' and guards");
        return;
    }
  }

  /// <summary>Whether a value pattern is a number or string literal, possibly negated.</summary>
  private static bool Literal(PyNode value) {
    if (value.Is("UnaryOp") && value.Operator() == "USub")
      value = value.Node("operand")!;

    return value.Is("Constant") && value.ConstantKind is "int" or "float" or "str";
  }

  /// <summary>Whether a value pattern is a member of an enum of the module: <c>E.A</c>.</summary>
  private bool Member(PyNode value)
    => value.Is("Attribute") && value.Node("value") is { Kind: "Name" } owner && module.Classes.TryGetValue(owner.Text("id")!, out var type)
      && type.IsEnum && type.Members.Any(member => member.Name == value.Text("attr"));

  private void Operator(PyNode node, string op) {
    if (op == "MatMult")
      this.Refuse(node, PythonFrontend.UnsupportedDescriptor, "'@' is not supported by the Python frontend");
  }

  /// <summary>The refusal of an attribute reached by its name as a value.</summary>
  private string Dynamic(string name, IReadOnlyList<PyNode> arguments)
    => $"attribute '{name}' of class '{(arguments.Count > 0 ? this.Quote(arguments[0]) : "")}' is created dynamically; only attributes assigned in __init__ or declared as dataclass fields are imported";

  private Binding Resolve(PyNode name) => ScopeResolver.Resolve(this._function, module, name.Text("id")!, bound, name);

  private void Expression(PyNode expression) {
    switch (expression.Kind) {
      case "Constant":
        var kind = expression.ConstantKind;
        if (kind is not ("int" or "float" or "bool" or "none" or "str" or "bytes"))
          this.Refuse(expression, PythonFrontend.UnsupportedDescriptor, $"'{this.Quote(expression)}' is not supported by the Python frontend");
        else if (expression.SurrogatePair)
          this.Refuse(expression, PythonFrontend.UnsupportedStringDescriptor,
            "string operation 'a str of a lone high surrogate before a lone low one, which the UTF-16 of the IR holds as one code point,' is not supported by the Python frontend");

        break;
      case "Name":
        this.Name(expression);
        break;
      case "BinOp":
        this.Expression(expression.Node("left")!);
        this.Operator(expression, expression.Operator()!);
        this.Expression(expression.Node("right")!);
        break;
      case "UnaryOp":
        this.Expression(expression.Node("operand")!);
        break;
      case "BoolOp":
        foreach (var value in expression.Nodes("values"))
          this.Expression(value);

        break;
      case "Compare":
        this.Expression(expression.Node("left")!);
        // Every comparison operator Python has is in the subset; the operands decide. The class of
        // type(x) is compared with classes named (#1927), a built-in one among them.
        foreach (var right in expression.Nodes("comparators"))
          if (!this.TypeCall(expression.Node("left")!))
            this.Expression(right);
          else
            foreach (var named in (right.Is("Tuple") ? right.Nodes("elts") : [right]).Where(named => !(named.Is("Name") && TypeNames.Contains(named.Text("id")!) && this.Resolve(named) == Binding.BuiltIn)))
              this.Expression(named);

        break;
      case "IfExp":
        this.Expression(expression.Node("test")!);
        this.Expression(expression.Node("body")!);
        this.Expression(expression.Node("orelse")!);
        break;
      case "Call":
        this.Call(expression);
        break;
      case "List" or "Tuple":
        foreach (var element in expression.Nodes("elts")) {
          if (element.Is("Starred"))
            this.Refuse(element, PythonFrontend.UnsupportedSequenceDescriptor, $"sequence operation '{this.Quote(element)} in a display' is not supported by the Python frontend");
          else
            this.Expression(element);
        }

        break;
      case "Subscript":
        this.Subscript(expression);
        break;
      case "Attribute":
        this.Attribute(expression);
        break;
      case "ListComp" or "GeneratorExp":
        this.Comprehension(expression);
        break;
      case "NamedExpr":
        this.Expression(expression.Node("value")!);
        break;
      // A lambda as a value (#2059): typed by the fixpoint over where it goes and what calls it.
      case "Lambda" when !Plain(expression.Node("args")!):
        this.Refuse(expression, PythonFrontend.EscapingFunctionDescriptor, Escaping(this.Quote(expression)) + " (a lambda with defaults, * or ** parameters)");
        break;
      case "Lambda":
        this.Expression(expression.Node("body")!);
        break;
      case "Yield" or "YieldFrom":
        this.Refuse(expression, PythonFrontend.EscapingFunctionDescriptor, Escaping(this._function!.Name) + " (a yield used as a value: #760)");
        break;
      case "JoinedStr":
        // The text of each field (#1747) and its format spec (#1750) are taken; !a is not.
        foreach (var field in expression.Nodes("values").Where(part => part.Is("FormattedValue")))
          if (field.Number("conversion") == 'a') {
            this.Refuse(field, PythonFrontend.UnsupportedStringDescriptor, "string operation 'f-string conversion !a' is not supported by the Python frontend");
          } else {
            this.Expression(field.Node("value")!);
            if (field.Node("format_spec") is { } spec)
              this.Expression(spec);
          }

        break;
      case "TemplateStr":
        this.Refuse(expression, PythonFrontend.UnsupportedStringDescriptor, "string operation 't-string' is not supported by the Python frontend");
        break;
      case "Dict":
        var values = expression.Nodes("values");
        for (var index = 0; index < values.Count; ++index) {
          // A key of None is the ** that unpacks a dict into the display.
          if (expression.Item("keys", index) is not { } key) {
            this.Refuse(values[index], PythonFrontend.UnsupportedDictDescriptor, $"dict or set operation '**{this.Quote(values[index])} in a display' is not supported by the Python frontend");
            continue;
          }

          this.Expression(key);
          this.Expression(values[index]);
        }

        break;
      case "Set":
        foreach (var element in expression.Nodes("elts")) {
          if (element.Is("Starred"))
            this.Refuse(element, PythonFrontend.UnsupportedDictDescriptor, $"dict or set operation '{this.Quote(element)} in a display' is not supported by the Python frontend");
          else
            this.Expression(element);
        }

        break;
      case "DictComp" or "SetComp":
        this.Comprehension(expression);
        break;
      case "Starred":
        this.Refuse(expression, PythonFrontend.UnsupportedFunctionDescriptor, $"'unpacked arguments in {this.Quote(expression)}' is not supported for functions by the Python frontend");
        break;
      default:
        this.Refuse(expression, PythonFrontend.UnsupportedDescriptor, $"'{this.Quote(expression)}' is not supported by the Python frontend");
        break;
    }
  }

  private void Comprehension(PyNode comprehension) {
    // await and async comprehensions compile only inside a coroutine, which is refused as a whole.
    foreach (var generator in comprehension.Nodes("generators")) {
      this.Target(generator.Node("target")!, true);
      this.Expression(generator.Node("iter")!);
      foreach (var condition in generator.Nodes("ifs"))
        this.Expression(condition);
    }

    foreach (var part in new[] { "elt", "key", "value" })
      if (comprehension.Node(part) is { } produced)
        this.Expression(produced);
  }

  private void Subscript(PyNode subscript) {
    this.Expression(subscript.Node("value")!);
    var index = subscript.Node("slice")!;
    switch (index.Kind) {
      case "Slice":
        foreach (var bound in new[] { "lower", "upper", "step" })
          if (index.Node(bound) is { } part)
            this.Expression(part);

        break;
      case "Tuple" when index.Nodes("elts").Any(element => element.Is("Slice")):
        this.Refuse(index, PythonFrontend.UnsupportedSliceDescriptor, $"slice form '{this.Quote(subscript)}' is not supported; slices are imported as values only");
        break;
      default:
        this.Expression(index);
        break;
    }
  }

  private void Attribute(PyNode attribute) {
    var owner = attribute.Node("value")!;
    // math.pi, E.A, C.f: a name of the module or of an import, read as an attribute.
    if (owner.Is("Name") && this.Resolve(owner) is Binding.Import or Binding.Class) {
      if (this.Resolve(owner) == Binding.Import && module.Imports[owner.Text("id")!] is { User: null, Name: null } library && !LibraryCallMap.Has(library.Module, attribute.Text("attr")!))
        this.Refuse(attribute, PythonFrontend.UnresolvedDescriptor, $"'{this.Quote(attribute)}' is neither part of this import nor in the Python call map");

      return;
    }

    if (attribute.Text("attr") is "__dict__" or "__class__")
      this.Refuse(attribute, PythonFrontend.DynamicAttributeDescriptor, $"attribute '{attribute.Text("attr")}' of class '{this.Quote(owner)}' is created dynamically; only attributes assigned in __init__ or declared as dataclass fields are imported");

    this.Expression(owner);
  }

  private void Name(PyNode name) {
    var id = name.Text("id")!;
    switch (this.Resolve(name)) {
      // A function of the import as a value (#2059): held, returned, stored or passed, called through what holds it. A generator is no such value.
      case Binding.Function or Binding.Nested when this.Callees(this._function, name).Any(function => Yields(function.Body)):
        this.Refuse(name, PythonFrontend.EscapingFunctionDescriptor, Escaping(id) + " (a generator function as a value)");
        break;
      case Binding.Unknown:
        this.Refuse(name, PythonFrontend.UnresolvedDescriptor, $"'{id}' is neither part of this import nor in the Python call map");
        break;
      case Binding.BuiltIn when id == "NotImplemented":
        this.Refuse(name, PythonFrontend.UnsupportedClassDescriptor, "'NotImplemented other than as the result of a rich comparison' is outside the first Python subset (dataclasses, simple final classes, enums); it is imported by #1946");
        break;
      case Binding.BuiltIn when id is not "None":
        if (!Classes.IsBuiltinException(id))
          this.Refuse(name, PythonFrontend.EscapingFunctionDescriptor, Escaping(id) + " (escaping function values: #753)");

        break;
    }
  }

  /// <summary>
  /// Whether a parameter of a function is a callback parameter (#1911): no receiver, never bound again,
  /// unseen by the functions and lambdas nested in the function, and read only as the callee of a call or
  /// as the argument of a call that takes a callback there itself. A function that reaches it is called
  /// through it and goes nowhere else.
  /// </summary>
  private bool Callback(FunctionModel function, string name, HashSet<(FunctionModel, string)>? visiting = null) {
    var index = function.Parameters.ToList().FindIndex(parameter => parameter.Name == name);
    // A parameter declared global or nonlocal is a SyntaxError the compile check reports first.
    if (index < 0 || (index == 0 && function.Owner is not null && !function.IsStatic))
      return false;

    visiting ??= [];
    if (!visiting.Add((function, name)))
      return true;

    var parents = new Dictionary<PyNode, PyNode>(ReferenceEqualityComparer.Instance);
    var reads = new List<PyNode>();
    foreach (var statement in function.Body) {
      var nodes = Own(statement, parents).ToList();
      if (nodes.Any(node => node.Kind is "FunctionDef" or "Lambda" && Walked(node).Any(inner => inner.Is("Name") && inner.Text("id") == name)))
        return false;

      if (nodes.Any(node => node.Is("Name") && node.Text("id") == name && node.Node("ctx")?.Kind != "Load" || BindsName(node, name)))
        return false;

      reads.AddRange(nodes.Where(node => node.Is("Name") && node.Text("id") == name));
    }

    return reads.All(read => parents.TryGetValue(read, out var parent) && (parent.Is("Call") && ReferenceEquals(parent.Node("func"), read)
      || (parent.Is("keyword") && parents.TryGetValue(parent, out var call) ? this.Accepts(function, call, read, parent.Text("arg"), visiting)
        : this.Accepts(function, parent, read, null, visiting))));
  }

  /// <summary>Whether a call takes a function at the place an argument stands, by position or by a keyword: every function it can call has a callback parameter there.</summary>
  private bool Accepts(FunctionModel? caller, PyNode call, PyNode argument, string? keyword, HashSet<(FunctionModel, string)>? visiting) {
    if (!call.Is("Call"))
      return false;

    if (keyword is not null)
      return this.Takes(caller, call, callee => callee.Arguments.FirstOrDefault(parameter => parameter.Name == keyword && parameter.Kind != ParameterKind.PositionalOnly)?.Name, visiting);

    var position = call.Nodes("args").ToList().FindIndex(item => ReferenceEquals(item, argument));
    return position >= 0 && this.Takes(caller, call, callee => callee.Arguments.ElementAtOrDefault(position) is { Kind: not ParameterKind.KeywordOnly } parameter ? parameter.Name : null, visiting);
  }

  /// <summary>Whether every function a call can call takes a callback in the parameter a selector picks.</summary>
  private bool Takes(FunctionModel? caller, PyNode call, System.Func<FunctionModel, string?> parameter, HashSet<(FunctionModel, string)>? visiting) {
    var callees = this.Callees(caller, call.Node("func")!).ToList();
    return callees.Count > 0 && callees.All(callee => parameter(callee) is { } name && this.Callback(callee, name, visiting));
  }

  /// <summary>The functions of the import a callee can name: a function of the module, a nested one, an imported one, or every method of the module of that name.</summary>
  private IEnumerable<FunctionModel> Callees(FunctionModel? caller, PyNode callee) {
    if (callee.Is("Name")) {
      var id = callee.Text("id")!;
      var found = ScopeResolver.Resolve(caller, module, id, bound, callee) switch {
        Binding.Function => module.Functions[id],
        Binding.Nested => ScopeResolver.NestedFunction(caller!, id),
        Binding.Import when module.Imports[id] is { User: { } user, Name: { } imported } => user.Functions.GetValueOrDefault(imported),
        _ => null
      };
      return found is null ? [] : [found];
    }

    if (!callee.Is("Attribute"))
      return [];

    var owner = callee.Node("value")!;
    var name = callee.Text("attr")!;
    if (owner.Is("Name") && ScopeResolver.Resolve(caller, module, owner.Text("id")!, bound, owner) == Binding.Import
        && module.Imports[owner.Text("id")!] is { User: { } from, Name: null })
      return from.Functions.TryGetValue(name, out var imported) ? [imported] : [];

    return module.Classes.Values.Select(type => type.Method(name)).OfType<FunctionModel>().Where(method => !method.IsStatic && !method.IsProperty);
  }

  /// <summary>Whether an argument is the name of a function of the import passed where a call takes a callback (#1911).</summary>
  private bool PassedFunction(PyNode call, PyNode argument, string? keyword) {
    if (argument.Is("Lambda"))
      return Plain(argument.Node("args")!) && this.Accepts(this._function, call, argument, keyword, null);

    if (!argument.Is("Name") || this.Resolve(argument) is not (Binding.Function or Binding.Nested or Binding.Import))
      return false;

    var id = argument.Text("id")!;
    var function = this.Resolve(argument) switch {
      Binding.Function => module.Functions[id],
      Binding.Nested => ScopeResolver.NestedFunction(this._function!, id),
      _ => module.Imports[id] is { User: { } user, Name: { } imported } ? user.Functions.GetValueOrDefault(imported) : null
    };
    return function is not null && !Yields(function.Body) && this.Accepts(this._function, call, argument, keyword, null);
  }

  private void Passed(PyNode call, PyNode argument, string? keyword) {
    if (!this.PassedFunction(call, argument, keyword))
      this.Expression(argument);
    else if (argument.Is("Lambda"))
      this.Expression(argument.Node("body")!);
  }

  /// <summary>Whether a node is a call of the built-in <c>type</c> with one argument (#1927).</summary>
  private bool TypeCall(PyNode node)
    => node.Is("Call") && node.Node("func") is { Kind: "Name" } callee && callee.Text("id") == "type" && this.Resolve(callee) == Binding.Unknown
      && node.Nodes("args") is [{ Kind: not "Starred" }] && node.Nodes("keywords").Count == 0;

  /// <summary>The built-in classes whose objects the import holds, by name.</summary>
  public static readonly IReadOnlySet<string> TypeNames = new HashSet<string> { "int", "float", "bool", "str", "bytes", "bytearray", "list", "tuple", "dict", "set" };

  /// <summary>Whether the parameters of a lambda are plain ones: no defaults, no <c>*args</c>, no <c>**kwargs</c>, none positional-only or keyword-only.</summary>
  private static bool Plain(PyNode parameters)
    => parameters.Nodes("defaults").Count == 0 && parameters.Node("vararg") is null && parameters.Node("kwarg") is null
      && parameters.Nodes("posonlyargs").Count == 0 && parameters.Nodes("kwonlyargs").Count == 0;

  /// <summary>
  /// <c>return iter(x)</c> outside a generator (#1946). The translation yields what the iterator gives, so
  /// the function runs when the first element is asked for; CPython runs it, and reads <c>x</c>, when it is
  /// called. The two agree only where the function does nothing else and <c>x</c> is the same then as
  /// later: a parameter, or an attribute of the receiver that only an <c>__init__</c> assigns.
  /// </summary>
  private void ReturnedIterator(PyNode statement, PyNode returned) {
    var function = this._function!;
    if (returned is not { Kind: "Call" } call || call.Node("func") is not { Kind: "Name" } callee || callee.Text("id") != "iter"
        || this.Resolve(callee) != Binding.BuiltIn || Yields(function.Node.Nodes("body")))
      return;

    var body = function.Node.Nodes("body").Where(node => !(node.Is("Expr") && node.Node("value") is { Kind: "Constant", ConstantKind: "str" })).ToList();
    var source = call.Nodes("args") is [var only] && call.Nodes("keywords").Count == 0 ? only : null;
    var stable = source switch {
      { Kind: "Name" } name => function.Parameters.Any(parameter => parameter.Name == name.Text("id")),
      { Kind: "Attribute" } attribute => function is { Owner: not null, IsStatic: false, Parameters: [var self, ..] } && attribute.Node("value") is { Kind: "Name" } held
        && held.Text("id") == self.Name && this.InitOnly(attribute.Text("attr")!),
      _ => false
    };
    if (body is not [var alone] || alone != statement || !stable)
      this.Refuse(statement, PythonFrontend.UnsupportedIterationDescriptor, $"'{function.Name} returning {this.Quote(returned)}' is not supported: a function that returns iter(x) runs, and reads x, when the first element is asked for rather than when it is called, so it is only `return iter(x)` of a parameter or of an attribute only __init__ assigns (#1946)");
  }

  /// <summary>Whether only the <c>__init__</c> methods of the module assign an attribute of the name: an object's attribute of it is the one it was made with.</summary>
  private bool InitOnly(string attribute) {
    bool Assigns(PyNode node) => node.Kind switch {
      "Assign" => node.Nodes("targets").Any(Named),
      "AugAssign" or "AnnAssign" => Named(node.Node("target")!),
      _ => false
    };
    // A target, or one it unpacks into; an attribute of the attribute or an item of it is the same object changed.
    bool Named(PyNode target) => target.Kind switch {
      "Attribute" => target.Text("attr") == attribute,
      "Tuple" or "List" => target.Nodes("elts").Any(Named),
      "Starred" => Named(target.Node("value")!),
      _ => false
    };
    bool Outside(PyNode node, bool init) => node.Kind == "FunctionDef" ? Children(node).Any(child => Outside(child, node.Text("name") == "__init__"))
      : (!init && Assigns(node)) || Children(node).Any(child => Outside(child, init));
    return !Outside(module.Node, false);
  }

  /// <summary>Whether statements hold a <c>yield</c> outside the functions nested in them: a generator, which is no callback.</summary>
  private static bool Yields(IEnumerable<PyNode> statements)
    => statements.Any(statement => Own(statement, null).Any(node => node.Kind is "Yield" or "YieldFrom"));

  /// <summary>The nodes of a statement in its function's own scope, the nested functions and lambdas themselves but not their insides, each with its parent recorded.</summary>
  private static IEnumerable<PyNode> Own(PyNode node, Dictionary<PyNode, PyNode>? parents) {
    yield return node;
    if (node.Kind is "FunctionDef" or "AsyncFunctionDef" or "ClassDef" or "Lambda")
      yield break;

    foreach (var child in Children(node)) {
      if (parents is not null)
        parents[child] = node;

      foreach (var inner in Own(child, parents))
        yield return inner;
    }
  }

  private static IEnumerable<PyNode> Walked(PyNode node) => [node, .. Children(node).SelectMany(Walked)];

  private static IEnumerable<PyNode> Children(PyNode node) {
    foreach (var (_, value) in node.Fields) {
      if (value is PyNode child)
        yield return child;
      else if (value is IEnumerable<PyNode?> children)
        foreach (var inner in children.OfType<PyNode>())
          yield return inner;
    }
  }

  /// <summary>Whether a node binds a name otherwise than by assignment: a handler, an import, a match capture, a def.</summary>
  private static bool BindsName(PyNode node, string name)
    => (node.Kind is "ExceptHandler" or "MatchAs" or "MatchStar" or "FunctionDef" && node.Text("name") == name)
      || (node.Is("alias") && (node.Text("asname") ?? node.Text("name")!.Split('.')[0]) == name);

  /// <summary>Whether an argument is a function value in a place that takes one: a lambda or the name of a function.</summary>
  private bool FunctionValue(PyNode argument)
    => argument.Is("Lambda") || (argument.Is("Name") && this.Resolve(argument) is Binding.Function or Binding.Nested);

  /// <summary>
  /// The <c>key=</c> of <c>sorted</c>, <c>min</c>, <c>max</c> and <c>list.sort</c>: <c>None</c>, which
  /// compares the elements themselves, or a function value, as a built-in or a bound method is once
  /// <see cref="CallbackExpansion"/> made it a lambda.
  /// </summary>
  private void Key(PyNode key) {
    if (this.FunctionValue(key))
      this.FunctionArgument(key);
    else if (key.Is("Constant") && key.ConstantKind == "none")
      this.Expression(key);
    else
      this.Refuse(key, PythonFrontend.EscapingFunctionDescriptor, Escaping(this.Quote(key)) + " (key= takes a lambda or a function of the module)");
  }

  private void FunctionArgument(PyNode argument) {
    if (argument.Is("Lambda")) {
      if (argument.Node("args")!.Nodes("args").Count != 1 || argument.Node("args")!.Nodes("defaults").Count > 0)
        this.Refuse(argument, PythonFrontend.EscapingFunctionDescriptor, Escaping(this.Quote(argument)) + " (a lambda of other than one parameter)");
      else
        this.Expression(argument.Node("body")!);
    }
  }

  private void Call(PyNode call) {
    var callee = call.Node("func")!;
    var arguments = call.Nodes("args");
    var keywords = call.Nodes("keywords");
    if (callee.Is("Name") && callee.Text("id") == "print" && this.Resolve(callee) == Binding.BuiltIn && keywords.All(keyword => keyword.Text("arg") is not null)) {
      // print(*words) writes the items of a list (#1740); the lowering takes a list of str alone.
      foreach (var argument in arguments)
        this.Expression(argument.Is("Starred") ? argument.Node("value")! : argument);

      foreach (var keyword in keywords)
        this.Expression(keyword.Node("value")!);

      return;
    }

    if (arguments.Any(argument => argument.Is("Starred")) || keywords.Any(keyword => keyword.Text("arg") is null)) {
      this.Refuse(call, PythonFrontend.UnsupportedFunctionDescriptor, $"'*args and **kwargs in {this.Quote(call)}' is not supported for functions by the Python frontend");
      return;
    }

    // type(x) (#1927): what it gives is read where the static type answers it; the lowering refuses the rest.
    if (this.TypeCall(call)) {
      this.Expression(arguments[0]);
      return;
    }

    if (this.TypeCall(callee)) {
      this.Expression(callee);
      foreach (var argument in arguments)
        this.Expression(argument);

      foreach (var keyword in keywords)
        this.Expression(keyword.Node("value")!);

      return;
    }

    var name = callee.Is("Name") ? callee.Text("id")! : null;
    var binding = name is null ? Binding.Unknown : this.Resolve(callee);
    if (name is "open" or "str" && binding == Binding.Unknown && (name == "open" || arguments.Count > 1 || keywords.Count > 0) || callee.Is("Attribute") && callee.Text("attr") == "decode")
      module.Decodes = true;
    if (this._function is null && !this._initialized && (binding is Binding.Function or Binding.Nested || binding == Binding.Class && Classes.Of(module, name!)! is var called && !called.IsEnum && !called.IsException)) {
      this.Refuse(call, PythonFrontend.UnsupportedStatementDescriptor, $"statement 'module-level call of {name}, which runs code of the module when it is imported,' is not supported by the Python frontend");
      return;
    }

    if (name is not null && binding == Binding.BuiltIn) {
      switch (name) {
        case "map" or "filter":
          if (arguments.Count != 2 || keywords.Count > 0 || !this.FunctionValue(arguments[0])) {
            this.Refuse(call, PythonFrontend.EscapingFunctionDescriptor, Escaping(name) + " (map and filter take a lambda or a function of the module and one sequence)");
            return;
          }

          this.FunctionArgument(arguments[0]);
          this.Expression(arguments[1]);
          return;
        case "sorted" or "min" or "max":
          foreach (var argument in arguments)
            this.Expression(argument);

          foreach (var keyword in keywords) {
            if (keyword.Text("arg") == "key")
              this.Key(keyword.Node("value")!);
            else if (keyword.Text("arg") is "reverse" or "default")
              this.Expression(keyword.Node("value")!);
            else
              this.Refuse(keyword, PythonFrontend.UnsupportedSequenceDescriptor, $"sequence operation '{name}({keyword.Text("arg")}=…)' is not supported by the Python frontend");
          }

          return;
        case "str" when arguments.Count <= 1 && keywords.Count == 0:
        case "repr" when arguments.Count == 1 && keywords.Count == 0:
          foreach (var argument in arguments)
            this.Expression(argument);

          return;
        case "str" when arguments.Count <= 3 && keywords.All(keyword => keyword.Text("arg") is "object" or "encoding" or "errors"):
          foreach (var argument in arguments)
            this.Expression(argument);
          foreach (var keyword in keywords)
            this.Expression(keyword.Node("value")!);

          return;
        case "isinstance" when arguments.Count == 2 && keywords.Count == 0:
          this.Expression(arguments[0]);
          foreach (var named in arguments[1].Is("Tuple") ? arguments[1].Nodes("elts") : [arguments[1]])
            if (!named.Is("Name"))
              this.Expression(named);

          return;
        // hasattr and getattr of a module by a constant name (#2052): what CPython answers on the platform; of anything else, refused by name.
        case "hasattr" or "getattr":
          if (AttributeTest.Of(call, module, this.Resolve) is not { } test) {
            this.Refuse(callee, PythonFrontend.DynamicAttributeDescriptor, this.Dynamic(name, arguments));
            return;
          }

          if (test.Default is { } fallback)
            this.Expression(fallback);

          return;
        case "zip" when arguments.Count != 2:
          this.Refuse(call, PythonFrontend.UnsupportedSequenceDescriptor, "sequence operation 'zip of other than two sequences' is not supported by the Python frontend");
          return;
        case "enumerate" when arguments.Count is 0 or > 2:
          this.Refuse(call, PythonFrontend.UnsupportedIterationDescriptor, $"iteration over '{this.Quote(call)}' is not supported");
          return;
        case "str" or "repr":
          this.Refuse(call, PythonFrontend.UnsupportedStringDescriptor, $"string operation '{this.Quote(call)}' is not supported by the Python frontend");
          return;
      }
    } else if (name is not null && binding == Binding.Unknown) {
      var (descriptor, message) = name switch {
        "setattr" or "delattr" or "vars" => (PythonFrontend.DynamicAttributeDescriptor, this.Dynamic(name, arguments)),
        "hex" or "oct" or "bin" or "ascii" => (PythonFrontend.UnsupportedStringDescriptor, $"string operation '{this.Quote(call)}' is not supported by the Python frontend"),
        "memoryview" => (PythonFrontend.UnsupportedSequenceDescriptor, $"sequence operation '{name}' is not supported by the Python frontend"),
        "super" => (PythonFrontend.UnsupportedClassDescriptor, "'super()' is outside the first Python subset (dataclasses, simple final classes, enums)"),
        _ => (PythonFrontend.UnresolvedDescriptor, $"'{name}' is neither part of this import nor in the Python call map")
      };
      this.Refuse(callee, descriptor, message);
      return;
    } else if (name is null && callee.Is("Attribute")) {
      if (!this.Method(call, callee))
        return;
    } else if (name is null) {
      // A call of a value (#2059): make(3)(n), ops['+'](a, b); the lowering refuses one that is no function.
      this.Expression(callee);
    } else if (binding is Binding.Constant or Binding.Global) {
      this.Refuse(callee, PythonFrontend.EscapingFunctionDescriptor, Escaping(name) + " (a function value held by a variable: #753)");
      return;
    }

    // A function of the import passed where the callee takes a callback is a value of a function type (#1911).
    // A lambda passed there is one too, and its body is read as any expression (#1920).
    foreach (var argument in arguments)
      this.Passed(call, argument, null);

    foreach (var keyword in keywords)
      this.Passed(call, keyword.Node("value")!, keyword.Text("arg"));
  }

  /// <summary>
  /// The format of a call of <c>struct</c>: a constant of explicit byte order and the supported letters,
  /// with as many values as it packs; <see langword="false"/> where it was refused.
  /// </summary>
  private bool Layout(PyNode call, string method) {
    if (call.Nodes("args") is not [var formatNode, ..])
      return true;

    var (format, problem) = StructFormat.Parse(formatNode);
    if (format is null) {
      this.Refuse(formatNode, PythonFrontend.UnsupportedLayoutDescriptor, $"struct format or array typecode '{this.Quote(formatNode)}' is not supported: {problem}");
      return false;
    }

    if (method == "pack" && call.Nodes("args").Count - 1 != format.Fields.Count) {
      this.Refuse(call, PythonFrontend.UnsupportedLayoutDescriptor,
        $"struct format or array typecode '{format.Text}' is not supported: it packs {format.Fields.Count} values, the call gives {call.Nodes("args").Count - 1}, which raises struct.error");
      return false;
    }

    return true;
  }

  /// <summary>The byte order of <c>int.from_bytes</c> or <c>to_bytes</c>: a constant <c>"little"</c> or <c>"big"</c>, by position or by name; <see langword="false"/> where it was refused.</summary>
  private bool ByteOrder(PyNode call, int position) {
    var order = call.Nodes("args").ElementAtOrDefault(position) ?? call.Nodes("keywords").FirstOrDefault(keyword => keyword.Text("arg") == "byteorder")?.Node("value");
    if (order is null || (order.Is("Constant") && order.Text("value") is "little" or "big"))
      return true;

    this.Refuse(order, PythonFrontend.UnsupportedLayoutDescriptor, $"struct format or array typecode '{this.Quote(order)}' is not supported: the byte order is a constant \"little\" or \"big\"");
    return false;
  }

  /// <summary>Checks the callee of a call of a method; <see langword="false"/> where it was refused or its arguments were checked here.</summary>
  private bool Method(PyNode call, PyNode callee) {
    var method = callee.Text("attr")!;
    var owner = callee.Node("value")!;
    if (owner.Is("Name") && this.Resolve(owner) == Binding.Import) {
      var binding = module.Imports[owner.Text("id")!];
      // A module imported from its package: from os import path (#1761).
      var library = binding.Name is not null && LibraryCallMap.IsKnownModule($"{binding.Module}.{binding.Name}") ? $"{binding.Module}.{binding.Name}" : binding.Module;
      if (binding.User is null && !LibraryCallMap.Has(library, method)) {
        this.Refuse(callee, PythonFrontend.UnresolvedDescriptor, $"'{this.Quote(callee)}' is neither part of this import nor in the Python call map");
        return false;
      }

      return binding.User is not null || binding.Module != "struct" || this.Layout(call, method);
    }

    if (owner.Is("Name") && this.Resolve(owner) == Binding.Class)
      return true;

    if (owner.Is("Name") && owner.Text("id") == "int" && this.Resolve(owner) == Binding.BuiltIn)
      return method != "from_bytes" || this.ByteOrder(call, 1);

    var declared = module.Classes.Values.Any(type => type.Methods.ContainsKey(method));
    if (method == "to_bytes" && !declared && !this.ByteOrder(call, 1))
      return false;

    if (!declared && RefusedStringMethods.Contains(method)) {
      this.Refuse(callee, PythonFrontend.UnsupportedStringDescriptor, $"string operation '{method}' is not supported by the Python frontend");
      return false;
    }

    if (!declared && RefusedDictMethods.Contains(method)) {
      this.Refuse(callee, PythonFrontend.UnsupportedDictDescriptor, $"dict or set operation '{method}' is not supported by the Python frontend");
      return false;
    }

    // super().m(…) in an instance method of a class with a base (#1933): the base's method, called on the object.
    if (new Scope(module, this._function, bound).SuperClass(owner) is not null)
      return true;

    this.Expression(owner);

    // The key of list.sort is a function applied to the elements, as the key of sorted is.
    if (!declared && method == "sort" && call.Nodes("keywords").FirstOrDefault(keyword => keyword.Text("arg") == "key")?.Node("value") is { } key) {
      foreach (var argument in call.Nodes("args"))
        this.Expression(argument);

      foreach (var keyword in call.Nodes("keywords"))
        if (keyword.Node("value") == key)
          this.Key(key);
        else
          this.Expression(keyword.Node("value")!);

      return false;
    }

    return true;
  }

}
