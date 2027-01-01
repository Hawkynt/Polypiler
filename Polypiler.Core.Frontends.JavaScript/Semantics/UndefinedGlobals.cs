using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The calls of a global the file uses but neither it nor node defines (#4161, ecc/fountain-foundation.data.js's <c>OpCodes.And32(b, 1)</c>
/// alone, without the files that load OpCodes before it): reading an unresolvable name throws a ReferenceError (ECMA-262 §9.1.2.1,
/// §6.2.5.5 GetValue), at the call, not when the file loads. A statement of a function that reaches such a call before anything with an
/// effect is that throw, an Error with node's message <c>G is not defined</c>, and what follows it in its block, which never runs, goes
/// but for the functions and <c>var</c> names it declares. Where the files are imported together the module graph declares the global,
/// and nothing here applies.
/// <para>A name the file reads in any other way, declares, assigns or names as a property is no such global, and neither is one of node's
/// own (<see cref="_node"/>). A call only some evaluations reach - behind <c>&amp;&amp;</c>, <c>?:</c> or a call with an effect before it - stays
/// as it is.</para>
/// </summary>
internal sealed class UndefinedGlobals : PositionedRewriter {

  /// <summary>
  /// The own properties of node's global object, <c>Object.getOwnPropertyNames(globalThis)</c> of a script run by node v22.23.3, and the
  /// names the CommonJS wrapper gives a module.
  /// </summary>
  private static readonly HashSet<string> _node = [
    "AbortController", "AbortSignal", "AggregateError", "Array", "ArrayBuffer", "Atomics", "BigInt", "BigInt64Array", "BigUint64Array", "Blob",
    "Boolean", "BroadcastChannel", "Buffer", "ByteLengthQueuingStrategy", "CompressionStream", "CountQueuingStrategy", "Crypto", "CryptoKey",
    "CustomEvent", "DOMException", "DataView", "Date", "DecompressionStream", "Error", "EvalError", "Event", "EventTarget", "File",
    "FinalizationRegistry", "Float32Array", "Float64Array", "FormData", "Function", "Headers", "Infinity", "Int16Array", "Int32Array",
    "Int8Array", "Intl", "Iterator", "JSON", "Map", "Math", "MessageChannel", "MessageEvent", "MessagePort", "NaN", "Navigator", "Number",
    "Object", "Performance", "PerformanceEntry", "PerformanceMark", "PerformanceMeasure", "PerformanceObserver", "PerformanceObserverEntryList",
    "PerformanceResourceTiming", "Promise", "Proxy", "RangeError", "ReadableByteStreamController", "ReadableStream", "ReadableStreamBYOBReader",
    "ReadableStreamBYOBRequest", "ReadableStreamDefaultController", "ReadableStreamDefaultReader", "ReferenceError", "Reflect", "RegExp",
    "Request", "Response", "Set", "SharedArrayBuffer", "String", "SubtleCrypto", "Symbol", "SyntaxError", "TextDecoder", "TextDecoderStream",
    "TextEncoder", "TextEncoderStream", "TransformStream", "TransformStreamDefaultController", "TypeError", "URIError", "URL", "URLSearchParams",
    "Uint16Array", "Uint32Array", "Uint8Array", "Uint8ClampedArray", "WeakMap", "WeakRef", "WeakSet", "WebAssembly", "WebSocket",
    "WritableStream", "WritableStreamDefaultController", "WritableStreamDefaultWriter", "atob", "btoa", "clearImmediate", "clearInterval",
    "clearTimeout", "console", "crypto", "decodeURI", "decodeURIComponent", "encodeURI", "encodeURIComponent", "escape", "eval", "fetch",
    "global", "globalThis", "isFinite", "isNaN", "navigator", "parseFloat", "parseInt", "performance", "process", "queueMicrotask",
    "setImmediate", "setInterval", "setTimeout", "structuredClone", "undefined", "unescape",
    "module", "exports", "require", "__dirname", "__filename", "arguments"
  ];

  private readonly HashSet<string> _undefined;

  private UndefinedGlobals(HashSet<string> undefinedNames) => this._undefined = undefinedNames;

  /// <summary>The program with each statement that calls an undefined global first the throw of node.</summary>
  /// <param name="program">The parsed file.</param>
  /// <returns>The program, rewritten where a function calls such a global.</returns>
  public static Program Rewrite(Program program) {
    var undefinedNames = Undefined(program);
    return undefinedNames.Count == 0 ? program : (Program)new UndefinedGlobals(undefinedNames).Visit(program)!;
  }

  /// <summary>How many functions the node being visited is inside: what the file runs when it loads is left as it is.</summary>
  private int _depth;

  protected override object? VisitFunctionBody(FunctionBody node) {
    ++this._depth;
    var visited = (FunctionBody)base.VisitFunctionBody(node)!;
    var statements = this.Statements(visited.Body);
    --this._depth;
    return statements is { } list ? visited.UpdateWith(list) : visited;
  }

  protected override object? VisitBlockStatement(BlockStatement node) {
    var visited = (BlockStatement)base.VisitBlockStatement(node)!;
    return this._depth > 0 && visited is NestedBlockStatement nested && this.Statements(nested.Body) is { } statements ? nested.UpdateWith(statements) : visited;
  }

  /// <summary>The throws made for statements, which end the statements of their block.</summary>
  private readonly Dictionary<ThrowStatement, Statement> _thrown = [];

  /// <summary>A statement that is no block's, the body of a loop or a branch of an if: the throw where it reaches the call first.</summary>
  private Statement Single(Statement visited) {
    if (this._depth == 0 || this.Head(visited) is not { } name)
      return visited;

    var thrown = Throw(name, visited);
    this._thrown[thrown] = visited;
    return thrown;
  }

  protected override object? VisitExpressionStatement(ExpressionStatement node) => this.Single((Statement)base.VisitExpressionStatement(node)!);

  protected override object? VisitReturnStatement(ReturnStatement node) => this.Single((Statement)base.VisitReturnStatement(node)!);

  protected override object? VisitIfStatement(IfStatement node) => this.Single((Statement)base.VisitIfStatement(node)!);

  protected override object? VisitWhileStatement(WhileStatement node) => this.Single((Statement)base.VisitWhileStatement(node)!);

  protected override object? VisitSwitchStatement(SwitchStatement node) => this.Single((Statement)base.VisitSwitchStatement(node)!);

  protected override object? VisitForStatement(ForStatement node) => this.Single((Statement)base.VisitForStatement(node)!);

  /// <summary>The statements of a block up to the first that throws, that one the throw, or <see langword="null"/> where none does.</summary>
  private NodeList<Statement>? Statements(NodeList<Statement> body) {
    for (var index = 0; index < body.Count; ++index) {
      ThrowStatement thrown;
      Statement? replaced;
      // A declaration is a statement of a block only, not the start of a for: it is the throw here.
      if (body[index] is VariableDeclaration declared && this._depth > 0 && this.Head(declared) is { } name)
        (thrown, replaced) = (Throw(name, declared), declared);
      else if (body[index] is not ThrowStatement made || !this._thrown.TryGetValue(made, out replaced))
        continue;
      else
        thrown = made;

      // Functions are hoisted and var names are the function's: they stay. Nothing else after the throw runs.
      var kept = body.Skip(index + 1).Where(statement => statement is FunctionDeclaration).Concat(Vars(replaced)).Concat(body.Skip(index + 1).SelectMany(Vars));
      return NodeList.From([.. body.Take(index), .. kept, thrown]);
    }

    return null;
  }

  /// <summary>The <c>var</c> names a statement declares at its own level, as declarations without a value.</summary>
  internal static IEnumerable<Statement> Vars(Statement statement) {
    if (statement is VariableDeclaration { Kind: VariableDeclarationKind.Var } declaration && declaration.Declarations.All(declarator => declarator.Id is Identifier))
      yield return declaration.UpdateWith(NodeList.From(declaration.Declarations.Select(declarator => declarator.UpdateWith(declarator.Id, null))));
  }

  /// <summary>
  /// Whether an error is the one <see cref="Throw"/> makes, which node throws as a <c>ReferenceError</c> (#4717): its class name
  /// stands where the whole expression does, as no <c>new</c> of a source has it.
  /// </summary>
  internal static bool IsThrown(NewExpression error) => error.Callee is Identifier { Name: "Error" } callee && callee.Range.Equals(error.Range);

  /// <summary><c>throw new Error('G is not defined')</c> at the place of a statement.</summary>
  private static ThrowStatement Throw(string name, Node at) {
    var (range, location) = (at.Range, at.Location);
    var message = $"{name} is not defined";
    var error = new NewExpression(new Identifier("Error") { Range = range, Location = location },
      NodeList.From<Expression>([new StringLiteral(message, $"'{message}'") { Range = range, Location = location }])) { Range = range, Location = location };
    return new ThrowStatement(error) { Range = range, Location = location };
  }

  /// <summary>The undefined global a statement calls before anything it does has an effect, or <see langword="null"/>.</summary>
  private string? Head(Statement statement) => statement switch {
    ExpressionStatement expression => this.First(expression.Expression).Name,
    ReturnStatement { Argument: { } returned } => this.First(returned).Name,
    ThrowStatement thrown => this.First(thrown.Argument).Name,
    IfStatement conditional => this.First(conditional.Test).Name,
    WhileStatement loop => this.First(loop.Test).Name,
    SwitchStatement choice => this.First(choice.Discriminant).Name,
    VariableDeclaration declaration => this.Sequence(declaration.Declarations.Select(declarator => (Node?)(declarator.Id is Identifier ? declarator.Init : declarator))).Name,
    ForStatement { Init: VariableDeclaration or Expression or null } loop => this.Sequence([loop.Init, loop.Test]).Name,
    _ => null
  };

  /// <summary>What evaluating a node reaches first: an undefined global's call, nothing with an effect, or something that may have one.</summary>
  private readonly record struct Reach(string? Name, bool Clean) {
    public static Reach Effect => new(null, false);
    public static Reach None => new(null, true);
  }

  /// <summary>The parts of a node evaluated one after the other.</summary>
  private Reach Sequence(IEnumerable<Node?> parts) {
    foreach (var part in parts) {
      if (part is null)
        continue;

      var reached = this.First(part);
      if (!reached.Clean)
        return reached;
    }

    return Reach.None;
  }

  /// <summary>What a part evaluated only on some evaluations reaches: nothing where it is clean of both, else something that may have an effect.</summary>
  private Reach Maybe(Node part) => this.First(part) == Reach.None ? Reach.None : Reach.Effect;

  private Reach First(Node node) => node switch {
    CallExpression { Callee: MemberExpression { Object: Identifier { Name: var name } } } when this._undefined.Contains(name) => new(name, false),
    Identifier or Literal or ThisExpression or ArrowFunctionExpression or FunctionExpression => Reach.None,
    TemplateLiteral template => this.Sequence(template.Expressions),
    MemberExpression member => this.Sequence([member.Object, member.Computed ? member.Property : null]),
    LogicalExpression logical => this.First(logical.Left) is { Clean: true } ? this.Maybe(logical.Right) : this.First(logical.Left),
    BinaryExpression binary => this.Sequence([binary.Left, binary.Right]),
    ConditionalExpression choice => this.First(choice.Test) is { Clean: true } ? (this.Maybe(choice.Consequent) == Reach.None ? this.Maybe(choice.Alternate) : Reach.Effect) : this.First(choice.Test),
    UnaryExpression { Operator: Operator.TypeOf, Argument: Identifier } => Reach.None,
    UnaryExpression { Operator: not Operator.Delete } unary => this.First(unary.Argument),
    AssignmentExpression { Left: Identifier } assignment => this.Then(this.First(assignment.Right)),
    AssignmentExpression { Left: MemberExpression target } assignment => this.Then(this.Sequence([target.Object, target.Computed ? target.Property : null, assignment.Right])),
    SequenceExpression sequence => this.Sequence(sequence.Expressions),
    ArrayExpression array when array.Elements.All(element => element is not SpreadElement) => this.Sequence(array.Elements),
    CallExpression call when call.Arguments.All(argument => argument is not SpreadElement) => this.Then(this.Sequence([call.Callee, .. call.Arguments])),
    NewExpression creation when creation.Arguments.All(argument => argument is not SpreadElement) => this.Then(this.Sequence([creation.Callee, .. creation.Arguments])),
    _ => Reach.Effect
  };

  /// <summary>What a node with an effect of its own reaches: the throw its parts reach first, else the effect.</summary>
  private Reach Then(Reach parts) => parts.Clean ? Reach.Effect : parts;

  /// <summary>
  /// The globals the file calls a function of, <c>G.m(…)</c>, that node does not define and that the file names in no other way but as
  /// <c>typeof G</c>.
  /// </summary>
  private static HashSet<string> Undefined(Program program) {
    var called = new HashSet<string>(System.StringComparer.Ordinal);
    var other = new HashSet<string>(System.StringComparer.Ordinal);
    var pending = new Stack<(Node Node, Node? Parent, Node? Above)>([(program, null, null)]);
    while (pending.TryPop(out var visit)) {
      var (node, parent, above) = visit;
      if (node is Identifier { Name: var name } && !IsKey((Identifier)node, parent)) {
        if (parent is MemberExpression { Computed: false } member && member.Object == node && above is CallExpression call && call.Callee == member)
          called.Add(name);
        else if (parent is not UnaryExpression { Operator: Operator.TypeOf })
          other.Add(name);
      }

      foreach (var child in node.ChildNodes)
        pending.Push((child, node, parent));
    }

    called.RemoveWhere(name => other.Contains(name) || _node.Contains(name));
    return called;
  }

  /// <summary>Whether an identifier names a key rather than a variable.</summary>
  private static bool IsKey(Identifier name, Node? parent) => parent switch {
    MemberExpression { Computed: false } member => member.Property == name,
    Property { Computed: false, Shorthand: false } property => property.Key == name,
    MethodDefinition { Computed: false } method => method.Key == name,
    PropertyDefinition { Computed: false } field => field.Key == name,
    _ => false
  };

}
