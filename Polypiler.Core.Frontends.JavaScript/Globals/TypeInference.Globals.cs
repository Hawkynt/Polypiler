using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

internal sealed partial class TypeInference {

  private IReadOnlyDictionary<string, Variable> _globals = new Dictionary<string, Variable>();
  private Node? _program;

  /// <summary>
  /// The initializers of the variables of the module, as the body of a function of their own: what
  /// its flows let reach a variable is joined with what the functions let reach it, so that a variable
  /// of the module is typed like a local, from every value that reaches it anywhere.
  /// </summary>
  public FunctionModel Initializers { get; private set; } = null!;

  /// <summary>Takes the variables of the module and binds their initializers; call it before <see cref="Solve"/>.</summary>
  /// <param name="globals">The variables, in source order.</param>
  /// <param name="root">The program, which a diagnostic about the module as a whole points at.</param>
  /// <param name="aliases">The other names of variables of the module, each with its variable (#3810).</param>
  public void DeclareGlobals(IReadOnlyList<Variable> globals, Node root, IReadOnlyDictionary<string, Variable>? aliases = null) {
    var named = globals.ToDictionary(global => global.Name);
    foreach (var (alias, global) in aliases ?? new Dictionary<string, Variable>())
      named.TryAdd(alias, global);

    this._globals = named;
    this._program = root;
    var model = new FunctionModel(new Candidate("", root, null!));
    var binder = new Binder(model, candidates, constants, source) { Classes = this.Classes, Enums = this.Enums };
    this._binders[model] = binder;
    binder.BindInitializers(globals, aliases);
    this.Initializers = model;
    // A variable of the module JSDoc states an integer or an array of integers of starts as that place, as a local does (#2674).
    foreach (var global in globals.Where(global => global.Spelling is not null))
      if (this.Stating(JsDoc.Stated(global.Spelling!, this.Named)?.Admitting()) is { } stated && (stated.AdmitsWhole || stated.Element is { AdmitsWhole: true })) {
        global.Stated = stated;
        global.Type = JsType.Join(global.Type, stated);
        global.Reason = $"@type {{{global.Spelling}}}";
      }

    // An exported Array of numbers the module writes takes any number an importer stores, as an exported parameter without JSDoc takes any
    // number (#3783): its elements are doubles. A frozen one, and one nothing of the module writes, keeps the type of its elements; a typed
    // array the source makes keeps its own.
    foreach (var global in globals.Where(global => global is { IsExported: true, Spelling: null } && IsNumberList(global.Initializer) && Written(root, global.Name))) {
      global.Type = JsType.Join(global.Type, JsType.ArrayOf(JsType.F64, true));
      global.Reason = "an exported Array, into which an importer may store any number";
      this.WidenedExports.Add(global.Name);
    }
  }

  /// <summary>The exported Arrays whose elements are doubles because an importer may store any number into them (#3783), by name.</summary>
  public HashSet<string> WidenedExports { get; } = new(System.StringComparer.Ordinal);

  /// <summary>Whether an initializer is a plain Array of numbers: a list of number literals, or <c>new Array(n)</c>.</summary>
  private static bool IsNumberList(Node? value) => value switch {
    ArrayExpression { Elements.Count: > 0 } list => list.Elements.All(item => item is NumericLiteral or UnaryExpression { Operator: Operator.UnaryNegation, Argument: NumericLiteral }),
    NewExpression { Callee: Identifier { Name: "Array" } } => true,
    _ => false
  };

  /// <summary>
  /// Whether the file may write the elements of an Array of the module: stores into an element, calls a method that writes, or hands
  /// the Array to a call, which may write it.
  /// </summary>
  private static bool Written(Node node, string name) {
    bool Named(Node? value) => value is Identifier { Name: var used } && used == name;
    return node switch {
      AssignmentExpression { Left: MemberExpression { Computed: true } target } when Named(target.Object) => true,
      UpdateExpression { Argument: MemberExpression { Computed: true } target } when Named(target.Object) => true,
      CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "fill" or "set" or "push" or "pop" or "shift" or "unshift" or "splice" or "sort" or "reverse" or "copyWithin" } } method }
        when Named(method.Object) => true,
      CallExpression call when call.Arguments.Any(Named) => true,
      NewExpression made when made.Arguments.Any(Named) => true,
      _ => node.ChildNodes.Any(child => Written(child, name))
    };
  }

  /// <summary>The classes of the file by name.</summary>
  public IReadOnlyDictionary<string, ClassModel> Classes { get; init; } = new Dictionary<string, ClassModel>();

  /// <summary>Whether a name is that of a variable of the module.</summary>
  public bool IsGlobal(string name) => this._globals.ContainsKey(name);

  /// <summary>The binder of a function, which sees the variables of the module wherever no local hides them.</summary>
  private Binder BinderOf(FunctionModel model) => new(model, candidates, constants, source) { Globals = this._globals, Classes = this.Classes, Redirects = this.Redirects, Nest = this.Nest, Enums = this.Enums };

  /// <summary>The functions whose flows the fixed point runs over: those imported and the initializers.</summary>
  private IEnumerable<FunctionModel> Flowing(List<FunctionModel> models) => models.Append(this.Initializers);

}
