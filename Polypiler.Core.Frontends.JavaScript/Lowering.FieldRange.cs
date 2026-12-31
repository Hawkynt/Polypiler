using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// Loops over the list a field holds, <c>for (let i = 0; i &lt; this.f.length; i++) … this.f[i]</c> (#3597): the read is inside the
/// list, as one of a list a variable holds is, where nothing the loop runs assigns the field or shortens a list.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The list a field of an object holds: the variable of the object, or <see cref="_this"/>, and the key of the field.</summary>
  private sealed record FieldList(object Holder, string Key);

  /// <summary>What stands for <c>this</c> as the holder of a <see cref="FieldList"/>.</summary>
  private static readonly object _this = new();

  /// <summary>The methods of the library that change no length of a list, or only add to it.</summary>
  private static readonly HashSet<string> _keepingLength = [
    "push", "indexOf", "includes", "join", "slice", "concat", "charCodeAt", "charAt", "codePointAt", "substring", "toString", "toUpperCase", "toLowerCase", "padStart", "padEnd", "has", "get", "fill"
  ];

  /// <summary>The list of the field a member expression names, or <see langword="null"/> where it is no field of a variable or of <c>this</c>.</summary>
  private FieldList? FieldListOf(Node node) => node switch {
    MemberExpression { Computed: false, Object: ThisExpression, Property: Identifier { Name: var key } } => new(_this, key),
    MemberExpression { Computed: false, Object: Identifier holder, Property: Identifier { Name: var key } } when this._model.Bindings.GetValueOrDefault(holder) is { } binding => new(binding, key),
    _ => null
  };

  /// <summary>
  /// The loop variable and the field of a <c>for (let i = c; i &lt; o.f.length; i++)</c> whose reads <c>o.f[i]</c> are inside the list:
  /// only the update writes <c>i</c>, nothing writes <c>o</c>, and nothing the body runs - the functions and accessors it may call
  /// among it - assigns a property <c>f</c> or may shorten a list; <see langword="null"/> for any other loop.
  /// </summary>
  private (object Index, object Array)? BoundingField(ForStatement loop) {
    if (loop is not {
      Init: VariableDeclaration { Kind: VariableDeclarationKind.Let, Declarations: [{ Id: Identifier declared, Init: NumericLiteral { Value: >= 0 and var start } }] },
      Test: BinaryExpression { Operator: Operator.LessThan, Left: Identifier tested, Right: MemberExpression { Computed: false, Object: MemberExpression field, Property: Identifier { Name: "length" } } },
      Update: UpdateExpression { Operator: Operator.Increment, Argument: Identifier stepped }
    } || start != System.Math.Floor(start) || this.FieldListOf(field) is not { } list || this.ListOf(field) is null || this.Program is null)
      return null;

    var bindings = this._model.Bindings;
    if (bindings.GetValueOrDefault(tested) is not Variable index || index.Declaration != declared || bindings.GetValueOrDefault(stepped) != index)
      return null;

    // A closure in the body ends the search below, so the names stand for these variables wherever the body writes them.
    var holder = (field.Object as Identifier)?.Name;
    if (Contains(loop.Body, node => node switch {
      AssignmentExpression { Left: Identifier { Name: var name } } => name == holder || name == declared.Name,
      UpdateExpression { Argument: Identifier { Name: var name } } => name == holder || name == declared.Name,
      _ => false
    }))
      return null;

    var functions = FunctionsByKey(this.Program);
    // An accessor of the key is no field: each read may give another list.
    if (functions.GetValueOrDefault(list.Key, []).Any(function => function.IsAccessor))
      return null;

    var seen = new HashSet<Node>();
    var pending = new Stack<Node>([loop.Body]);
    // A conversion to a text or a number may run these, wherever it stands.
    foreach (var function in functions.GetValueOrDefault("toString", []).Concat(functions.GetValueOrDefault("valueOf", [])))
      Run(function.Node);

    while (pending.TryPop(out var node)) {
      switch (node) {
        case IFunction when !seen.Contains(node):
        case AwaitExpression or YieldExpression or TaggedTemplateExpression or ForOfStatement { Left: not VariableDeclaration } or ForInStatement { Left: not VariableDeclaration }:
          // A closure may run once the loop is over, and what runs while the function waits is not known.
          return null;
        case AssignmentExpression { Left: var target } when Changes(target, list.Key):
        case UpdateExpression { Argument: var stepping } when Changes(stepping, list.Key):
          return null;
        case UnaryExpression { Operator: Operator.Delete } or SpreadElement:
          return null;
        // A function the body calls may give the variable of the object another one, whose list is shorter.
        case AssignmentExpression { Left: Identifier { Name: var written } } when written == holder:
          return null;
        case NewExpression { Callee: Identifier { Name: var made } } when !Enqueue(made, true):
        case NewExpression { Callee: not Identifier }:
        case CallExpression { Callee: Identifier { Name: var called } } when !Enqueue(called, false):
        case CallExpression { Callee: MemberExpression { Computed: true } or not (Identifier or MemberExpression or Super) }:
          return null;
        // A read or a store of a key some class has an accessor or a method of may run it.
        case MemberExpression { Computed: false, Property: var property }:
          foreach (var function in functions.GetValueOrDefault(NameOf(property) ?? "", []))
            Run(function.Node);
          break;
      }

      if (node is CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var invoked } } }
          && (functions.ContainsKey("held ." + invoked) || functions.GetValueOrDefault(invoked, []).Any(function => function.IsAccessor)))
        // The key holds a function the file gives it by a name or a call, or an accessor gives one: which one runs is not known.
        return null;

      if (node is CallExpression { Callee: MemberExpression { Computed: false, Object: var receiver, Property: Identifier { Name: var method } } }
          && (method is "pop" or "shift" or "splice" || !functions.ContainsKey(method)) && !_keepingLength.Contains(method) && receiver is not Identifier { Name: "Math" or "Number" or "String" or "BigInt" })
        return null;

      foreach (var child in node.ChildNodes)
        pending.Push(child);
    }

    return (index, list);

    void Run(Node function) {
      if (seen.Add(function))
        pending.Push(function);
    }

    // The functions of a name: those declared, or the constructor of a class with the initializers of its fields.
    bool Enqueue(string name, bool constructs) {
      if (name is "Number" or "String" or "BigInt" or "Boolean" || constructs && name is "Uint8Array" or "Uint16Array" or "Uint32Array" or "Array")
        return true;

      // A parameter or a variable of the name may hold another function.
      if (functions.ContainsKey("held " + name))
        return false;

      var named = functions.GetValueOrDefault((constructs ? "new " : "call ") + name, []);
      foreach (var function in named)
        Run(function.Node);

      return named.Count > 0;
    }
  }

  /// <summary>
  /// Whether a store may give a property of a key another value or change the length of a list: one to the key, to a <c>length</c>, to a
  /// pattern with members in it, or to an element of <c>this</c> or a variable by a text.
  /// </summary>
  private static bool Changes(Node target, string key) => target switch {
    MemberExpression { Computed: false, Property: Identifier { Name: var stored } } => stored == key || stored == "length",
    MemberExpression { Object: ThisExpression } => true,
    MemberExpression { Property: StringLiteral or TemplateLiteral } => true,
    MemberExpression or Identifier => false,
    _ => true
  };

  /// <summary>
  /// The functions a file gives a key - methods, accessors, functions stored under it - by the key, those a name calls by
  /// <c>call name</c>, and what <c>new name</c> runs by <c>new name</c>. What a name or a key holds that is no function written there
  /// is under <c>held name</c> and <c>held .key</c>.
  /// </summary>
  private static Dictionary<string, List<(Node Node, bool IsAccessor)>> FunctionsByKey(Program program) {
    var found = new Dictionary<string, List<(Node, bool)>>(System.StringComparer.Ordinal);
    void Add(string? key, Node? function, bool isAccessor = false) {
      if (key is null || function is null)
        return;

      if (!found.TryGetValue(key, out var functions))
        found[key] = functions = [];

      functions.Add((function, isAccessor));
    }

    var pending = new Stack<Node>([program]);
    while (pending.TryPop(out var node)) {
      switch (node) {
        case FunctionDeclaration { Id: { Name: var name } }:
          Add("call " + name, node);
          Add("new " + name, node);
          break;
        case VariableDeclarator { Id: Identifier { Name: var name }, Init: var init }:
          Add((init is IFunction ? "call " : "held ") + name, init ?? node);
          break;
        case MethodDefinition method:
          Add(NameOf(method.Key), method.Value, method.Kind is PropertyKind.Get or PropertyKind.Set);
          break;
        case Property property:
          Add((property.Value is IFunction ? "" : "held .") + NameOf(property.Key), property.Value, property.Kind is PropertyKind.Get or PropertyKind.Set);
          break;
        case PropertyDefinition { Value: { } value } member:
          Add((value is IFunction ? "" : "held .") + NameOf(member.Key), value);
          break;
        case AssignmentExpression { Left: MemberExpression { Property: var key }, Right: var stored }:
          Add((stored is IFunction ? "" : "held .") + NameOf(key), stored);
          break;
        case AssignmentExpression { Left: Identifier { Name: var name }, Right: var stored }:
          Add("held " + name, stored);
          break;
        case ClassDeclaration { Id: { Name: var name } } type:
          // The constructors and fields of the class it extends run as well: the body of every class above is among what new runs.
          for (var current = type; current is not null;) {
            foreach (var element in current.Body.Body)
              if (element is MethodDefinition { Kind: PropertyKind.Constructor } constructor)
                Add("new " + name, constructor.Value);
              else if (element is PropertyDefinition { Static: false, Value: { } value })
                Add("new " + name, value);

            Add("new " + name, current.Id);
            var above = (current.SuperClass as Identifier)?.Name;
            current = above is null || above == current.Id!.Name ? null : program.Body.Select(statement => statement is ExportNamedDeclaration { Declaration: { } exported } ? exported : statement)
              .OfType<ClassDeclaration>().FirstOrDefault(other => other.Id?.Name == above);
          }

          break;
      }

      if (node is IFunction { Params: var parameters })
        foreach (var parameter in parameters)
          Add("held " + ((parameter as AssignmentPattern)?.Left ?? parameter) switch { Identifier { Name: var name } => name, _ => "" }, parameter);

      foreach (var child in node.ChildNodes)
        pending.Push(child);
    }

    return found;
  }

  private static string? NameOf(Node key) => key switch { Identifier { Name: var name } => name, PrivateIdentifier { Name: var hidden } => "#" + hidden, StringLiteral { Value: var text } => text, _ => null };

}
