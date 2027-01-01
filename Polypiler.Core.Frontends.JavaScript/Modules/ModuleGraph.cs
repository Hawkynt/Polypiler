using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Modules;

/// <summary>A file of a module graph and the lines it takes in the linked source.</summary>
/// <param name="Path">The file, as the graph resolved it.</param>
/// <param name="FirstLine">The 1-based line of the linked source its first line is.</param>
/// <param name="Lines">How many lines it takes.</param>
internal sealed record LinkedFile(string Path, int FirstLine, int Lines);

/// <summary>
/// The files of a module graph linked into the one script the import reads: every module's body at
/// the top level, the modules a file requires before it, and only what the entry file reaches of
/// them. Each file keeps its lines and its columns, so that a position of the script is a position of
/// one file (<see cref="Locate"/>).
/// </summary>
/// <param name="Text">The script.</param>
/// <param name="Files">The files in the order they stand in the script, the entry file last.</param>
internal sealed record LinkedSource(string Text, IReadOnlyList<LinkedFile> Files) {

  /// <summary>The names the entry file exports - by name or as its one object - whose assignments the script blanks (#3477).</summary>
  public IReadOnlyCollection<string> Exported { get; init; } = [];

  /// <summary>
  /// The names of the entry file's declarations it hands out - by <c>module.exports = { … }</c> or its factory's result - which are
  /// members of the translation whether a function reads them or not (#3783).
  /// </summary>
  public IReadOnlyList<string> HandedOut { get; init; } = [];

  /// <summary>The exports of the entry file the translation leaves out, as warnings (#3783).</summary>
  public IReadOnlyList<Diagnostic> Warnings { get; init; } = [];

  /// <summary>The file and the line of that file a line of the script is.</summary>
  public (string File, int Line) Locate(int line) {
    var file = this.Files.Last(file => file.FirstLine <= line);
    return (file.Path, line - file.FirstLine + 1);
  }

  /// <summary>A diagnostic of the script, which the import places at the start of a node, as one of the file it points into.</summary>
  public Diagnostic Locate(Diagnostic diagnostic) {
    var (file, line) = this.Locate(diagnostic.Line);
    return diagnostic with { File = file, Line = line };
  }

}

/// <summary>
/// Links a JavaScript file and the files it requires into one script (#1365). A file is a module of
/// one of three shapes:
/// <list type="bullet">
/// <item>a factory: the UMD wrapper <c>(function (root, factory) { … factory(require('a'), require('b')) … }(global, function (A, B) { … }))</c>,
/// whose factory body is the module, whose parameters are the modules the wrapper's CommonJS branch
/// requires, in order, and whose <c>return</c> is what it exports;</item>
/// <item>a wrapper: an immediately invoked function <c>(function (global) { … })(this)</c> whose body is
/// the module and assigns what it exports to <c>module.exports</c>;</item>
/// <item>CommonJS: a file whose top level assigns <c>module.exports</c> or requires another file.</item>
/// </list>
/// What only finds the environment - a test of <c>typeof module</c>, <c>define.amd</c> or <c>window</c>,
/// an assignment to <c>module.exports</c> or to the global object, a check that a required module is
/// there - is folded away, as a library has no environment to probe. A module's exports are names of its
/// top level: <c>B.x</c> and a destructured <c>const { x } = B</c> are the declaration of <c>x</c> in
/// the module <c>B</c> is, and a module whose export is one object, as <c>module.exports = OpCodes</c>,
/// is reached through that object's name. Of the files the entry requires, a declaration nothing of the
/// entry reaches is left out, and so is a function of an object literal nothing calls.
/// </summary>
internal sealed class ModuleGraph {

  /// <summary>The names whose <c>typeof</c> only finds out where the code runs.</summary>
  private static readonly HashSet<string> _environment = ["module", "exports", "define", "require", "window", "self", "global", "globalThis"];

  private readonly Func<string, string?> _read;
  private readonly Dictionary<string, Module> _modules = new(StringComparer.Ordinal);
  private readonly List<Module> _order = [];
  private readonly List<Diagnostic> _diagnostics = [];

  /// <summary>The names the link has renamed declarations to, which no later renaming may take again.</summary>
  private readonly HashSet<string> _renamed = new(StringComparer.Ordinal);

  /// <summary>The exports another module of the graph refers to, by the module and the name it exports them as (#3794).</summary>
  private readonly HashSet<(Module Module, string Name)> _reached = [];

  private ModuleGraph(Func<string, string?> read) => this._read = read;

  /// <summary>Whether a node calls <c>Object.freeze</c> anywhere in it on what may be an Array - anything but an object literal.</summary>
  private static bool Freezes(Node node)
    => node is CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Object" }, Property: Identifier { Name: "freeze" } }, Arguments: [not ObjectExpression] }
      || node.ChildNodes.Any(Freezes);

  /// <summary>
  /// Links a file with the files it requires; <see langword="null"/> when the file is no module of the
  /// three shapes, which is then imported as it is.
  /// </summary>
  /// <param name="path">The file.</param>
  /// <param name="source">Its text.</param>
  /// <param name="read">Reads a file the graph requires: its text, or <see langword="null"/> when there is none.</param>
  /// <param name="diagnostics">Why the files cannot be linked; empty when they can.</param>
  public static LinkedSource? Link(string path, string source, Func<string, string?> read, out IReadOnlyList<Diagnostic> diagnostics) {
    var graph = new ModuleGraph(read);
    diagnostics = graph._diagnostics;
    // A file that is no script - an ES module - or no module of the three shapes is imported as it is.
    if (Parse(path, source, graph._diagnostics) is not { } program || Module.Of(path, source, program) is not { } entry) {
      graph._diagnostics.Clear();
      return null;
    }

    graph._modules[Key(path)] = entry;
    if (entry.Problem is { } problem)
      graph._diagnostics.Add(problem);
    graph.Load(entry, [entry]);
    if (graph._diagnostics.Count > 0)
      return null;

    foreach (var module in graph._order)
      graph.Rewrite(module);
    graph.Collisions(entry);
    // An export the entry computes in place is blanked with the rest: one that may freeze an Array would leave no trace of it (#3477).
    if (entry.Computed.FirstOrDefault(Freezes) is { } frozen)
      graph._diagnostics.Add(entry.Refuse(frozen, "an export computed with Object.freeze"));
    if (graph._diagnostics.Count > 0)
      return null;

    return graph.Compose(entry);
  }

  private static string Key(string path) => Path.GetFullPath(path);

  private static Program? Parse(string path, string source, List<Diagnostic> diagnostics) {
    try {
      return new Parser(new ParserOptions { EcmaVersion = EcmaVersion.ES2022 }).ParseScript(source);
    } catch (ParseErrorException failure) {
      diagnostics.Add(JavaScriptFrontend.SyntaxErrorDescriptor.At(failure.Error!.Description, path, failure.Error.LineNumber, failure.Error.Column + 1));
      return null;
    }
  }

  /// <summary>Whether a file a computed specifier may name is a module the link can take: one it has, off the path that requires it, or one that parses as a module.</summary>
  private bool IsModule(string? file, string? text, List<Module> path)
    => file is not null && text is not null && (this._modules.TryGetValue(Key(file), out var known)
      ? !path.Contains(known)
      : Parse(file, text, []) is { } program && Module.Of(file, text, program) is { Problem: null });

  /// <summary>Loads the modules a module requires, before it, each once; a cycle and a file that is no module are refused.</summary>
  private void Load(Module module, List<Module> path) {
    foreach (var (binding, request) in module.Requests) {
      var file = Resolve(module.Path, request.Specifier);
      var text = file is null ? null : this._read(file);
      // A file a computed specifier may name is taken where it is a module; any other is no file it names.
      if (request.Optional && !this.IsModule(file, text, path))
        continue;

      if (file is null || text is null) {
        this._diagnostics.Add(module.Refuse(request.Node, $"the required file '{request.Specifier}', which cannot be read"));
        continue;
      }

      if (this._modules.TryGetValue(Key(file), out var known)) {
        if (path.Contains(known))
          this._diagnostics.Add(module.Refuse(request.Node, $"a cycle of required files through '{request.Specifier}'"));
        module.Imports[binding] = known;
        continue;
      }

      if (Parse(file, text, this._diagnostics) is not { } program)
        continue;

      if (Module.Of(file, text, program) is not { } required) {
        this._diagnostics.Add(module.Refuse(request.Node, $"the required file '{request.Specifier}', which is no module"));
        continue;
      }

      this._modules[Key(file)] = required;
      module.Imports[binding] = required;
      if (required.Problem is { } problem)
        this._diagnostics.Add(problem);
      this.Load(required, [.. path, required]);
    }

    this._order.Add(module);
  }

  /// <summary>The file a specifier of <c>require</c> names relative to the requiring file: as it is, with <c>.js</c>, or its <c>index.js</c>.</summary>
  private string? Resolve(string from, string specifier) {
    if (!specifier.StartsWith("./", StringComparison.Ordinal) && !specifier.StartsWith("../", StringComparison.Ordinal))
      return null;

    var directory = Path.GetDirectoryName(from)!;
    var full = Path.GetFullPath(Path.Combine(directory, specifier));
    return new[] { full, full + ".js", Path.Combine(full, "index.js") }.FirstOrDefault(candidate => this._read(candidate) is not null);
  }

  /// <summary>Rewrites a module's references to the modules it requires: <c>B.x</c> to the name <c>x</c> has in <c>B</c>.</summary>
  private void Rewrite(Module module) {
    // A name taken of a module is the declaration of that name in it.
    foreach (var (name, binding, at) in module.Taken) {
      var required = module.Imports[binding];
      if (required.Exports.TryGetValue(name, out var local)) {
        this._reached.Add((required, name));
        if (local != name)
          this._diagnostics.Add(module.Refuse(at, $"'{name}', which the module '{binding}' exports under another name"));
      } else {
        this._diagnostics.Add(required.Opaque is { } opaque ? required.Refuse(opaque, "an export that is no name of the module") : module.Refuse(at, $"'{name}', which the module '{binding}' does not export by name"));
      }
    }

    foreach (var statement in module.Kept)
      this.Rewrite(module, statement, null);
  }

  private void Rewrite(Module module, Node node, Node? parent) {
    if (node is MemberExpression { Computed: false, Object: Identifier { Name: var name }, Property: Identifier { Name: var member } } access
        && module.Imports.TryGetValue(name, out var required)) {
      if (required.Object is { } whole) {
        if (whole != name)
          this._diagnostics.Add(module.Refuse(access, $"a module bound to '{name}' whose export is the object '{whole}'"));
      } else if (required.Exports.TryGetValue(member, out var local)) {
        this._reached.Add((required, member));
        module.Replace(access.Start, access.End, local);
      } else if (required.Opaque is { } opaque) {
        this._diagnostics.Add(required.Refuse(opaque, "an export that is no name of the module"));
      } else {
        this._diagnostics.Add(module.Refuse(access, $"'{member}', which the module '{name}' does not export"));
      }

      return;
    }

    // const { x } = B inside a function is the declaration of x in B, as at the top level (#3773).
    if (node is VariableDeclaration { Kind: VariableDeclarationKind.Const, Declarations: [_, ..] } declaration && declaration.Declarations.All(declarator => Taking(module, declarator))) {
      // Its semicolon stays: without it a line before that has none would go on in the line after.
      if (this.Destructured(module, declaration))
        module.Blank(declaration.Start, module.Source[declaration.End - 1] == ';' ? declaration.End - 1 : declaration.End);
      return;
    }

    // const M = require('…') inside a function is blanked: the file is linked under its name (#2615).
    if (node is VariableDeclarator { Id: Identifier { Name: var declared }, Init: CallExpression { Callee: Identifier { Name: "require" }, Arguments: [StringLiteral] } } && module.Imports.ContainsKey(declared))
      return;

    if (node is Identifier { Name: var used } identifier && module.Imports.TryGetValue(used, out var bound) && bound.Object != used
        && !(parent is MemberExpression { Computed: false } owner && owner.Property == identifier)
        && !(parent is Property { Computed: false } property && property.Key == identifier && !property.Shorthand)) {
      this._diagnostics.Add(module.Refuse(identifier, $"the module '{used}' as a value"));
      return;
    }

    foreach (var child in node.ChildNodes)
      this.Rewrite(module, child, node);
  }

  /// <summary>
  /// Whether every name a declaration inside a function destructures of required modules is an export
  /// under its own name that the file binds nowhere else but in such a declaration and that nothing
  /// writes once its module is loaded, so that the name is the export's declaration; each that is not is
  /// refused.
  /// </summary>
  private bool Destructured(Module module, VariableDeclaration declaration) {
    var bindings = Bindings(module.Kept, declarator => Taking(module, declarator)).ToHashSet(StringComparer.Ordinal);
    var written = Written(module.Kept, true).ToHashSet(StringComparer.Ordinal);
    var taken = true;
    foreach (var declarator in declaration.Declarations) {
      var owner = ((Identifier)declarator.Init!).Name;
      var required = module.Imports[owner];
      var changed = Written(required.Kept, false).ToHashSet(StringComparer.Ordinal);
      foreach (var property in ((ObjectPattern)declarator.Id).Properties) {
        string? problem;
        if (property is not Property { Computed: false, Shorthand: true, Key: Identifier { Name: var name }, Value: Identifier })
          problem = "a destructured export under another name";
        else if (!required.Exports.TryGetValue(name, out var local))
          problem = $"'{name}', which the module '{owner}' does not export by name";
        else if (local != name)
          problem = $"'{name}', which the module '{owner}' exports under another name";
        else if (bindings.Contains(name))
          problem = $"'{name}' destructured of the module '{owner}' in a file that binds it elsewhere as well";
        else if (written.Contains(name))
          problem = $"'{name}' destructured of the module '{owner}' in a file that writes it";
        else if (changed.Contains(name))
          problem = $"'{name}' destructured of the module '{owner}', which a function of that module writes";
        else
          continue;

        this._diagnostics.Add(module.Refuse(property, problem));
        taken = false;
      }
    }

    return taken;
  }

  /// <summary>Whether a declarator destructures a required module that exports names, <c>{ x } = B</c>.</summary>
  private static bool Taking(Module module, VariableDeclarator declarator)
    => declarator is { Id: ObjectPattern, Init: Identifier { Name: var owner } } && module.Imports.TryGetValue(owner, out var required) && required.Object is null;

  /// <summary>The names a pattern binds or writes, in each part of it.</summary>
  private static IEnumerable<string> Names(Node? pattern) => pattern switch {
    Identifier { Name: var name } => [name],
    ObjectPattern objectPattern => objectPattern.Properties.SelectMany(property => Names(property is Property { Value: var value } ? value : ((RestElement)property).Argument)),
    ArrayPattern array => array.Elements.SelectMany(Names),
    AssignmentPattern assignment => Names(assignment.Left),
    RestElement rest => Names(rest.Argument),
    _ => []
  };

  /// <summary>Every name the nodes bind - declared, a function, a class, a parameter or a caught exception - but those of the declarators left out.</summary>
  private static IEnumerable<string> Bindings(IEnumerable<Node> nodes, Func<VariableDeclarator, bool> leftOut) {
    foreach (var node in nodes) {
      IEnumerable<string> names = node switch {
        VariableDeclarator declarator => leftOut(declarator) ? [] : Names(declarator.Id),
        IFunction function => Names(function.Id).Concat(function.Params.SelectMany(Names)),
        ClassDeclaration { Id: var id } => Names(id),
        ClassExpression { Id: var id } => Names(id),
        CatchClause { Param: var parameter } => Names(parameter),
        _ => []
      };
      foreach (var name in names.Concat(Bindings(node.ChildNodes, leftOut)))
        yield return name;
    }
  }

  /// <summary>Every name the nodes write after its declaration - assigned, counted or stepped by a loop: everywhere, or only inside a function, which runs once the file is loaded.</summary>
  private static IEnumerable<string> Written(IEnumerable<Node> nodes, bool everywhere) {
    foreach (var node in nodes) {
      IEnumerable<string> names = !everywhere ? [] : node switch {
        AssignmentExpression assignment => Names(assignment.Left),
        UpdateExpression update => Names(update.Argument),
        ForInStatement loop => Names(loop.Left),
        ForOfStatement loop => Names(loop.Left),
        _ => []
      };
      foreach (var name in names.Concat(Written(node.ChildNodes, everywhere || node is IFunction)))
        yield return name;
    }
  }

  /// <summary>
  /// A name that two modules declare at their top level, which in the one script would be one: renamed
  /// apart in a module that does not export it (#1376) - every reference to it there, a shorthand
  /// property keeping its key. Where both export it, it is renamed apart in the one that is no entry and whose export no module
  /// refers to, its export keeping the name (#3794); where there is none, it is refused.
  /// </summary>
  private void Collisions(Module entry) {
    var owners = new Dictionary<string, Module>(StringComparer.Ordinal);
    foreach (var module in this._order) {
      foreach (var (name, node) in module.Declarations.ToList()) {
        if (!owners.TryGetValue(name, out var first)) {
          owners[name] = module;
          continue;
        }

        if (!first.Exposes(name)) {
          this.Rename(first, name);
          owners[name] = module;
        } else if (!module.Exposes(name)) {
          this.Rename(module, name);
        } else if (first != entry && !this.Reached(first, name)) {
          this.Rename(first, name);
          owners[name] = module;
        } else if (module != entry && !this.Reached(module, name)) {
          this.Rename(module, name);
        } else {
          this._diagnostics.Add(module.Refuse(node, $"the name '{name}', which '{Path.GetFileName(first.Path)}' declares as well"));
        }
      }
    }
  }

  /// <summary>Whether another module refers to an export of a module that names a declaration; the one object a module exports is what its importers refer to.</summary>
  private bool Reached(Module module, string name) => module.Object == name || module.Exports.Any(export => export.Value == name && this._reached.Contains((module, export.Key)));

  /// <summary>
  /// Renames every reference to a name in a module - no member name, no key of a property, a shorthand property keeping its key - to a
  /// name no file of the graph uses; an export of it keeps its name and names the renamed declaration (#3794).
  /// </summary>
  private void Rename(Module module, string name) {
    var fresh = name;
    for (var suffix = 2; this._renamed.Contains(fresh) || this._order.Any(other => System.Text.RegularExpressions.Regex.IsMatch(other.Source, $@"(?<![\w$]){System.Text.RegularExpressions.Regex.Escape(fresh)}(?![\w$])")); ++suffix)
      fresh = $"{name}_{suffix}";

    this._renamed.Add(fresh);
    foreach (var export in module.Exports.Where(export => export.Value == name).ToList())
      module.Exports[export.Key] = fresh;

    void Visit(Node node, Node? parent) {
      if (node is Identifier { Name: var used } identifier && used == name && !module.Covers(identifier.Start, identifier.End)) {
        switch (parent) {
          case MemberExpression { Computed: false } member when member.Property == identifier:
          case MethodDefinition { Computed: false } method when method.Key == identifier:
          case PropertyDefinition { Computed: false } field when field.Key == identifier:
            return;
          case Property { Shorthand: true } shorthand:
            // { x } of a renamed x keeps the key x; key and value are one identifier, written once.
            if (shorthand.Key == identifier)
              module.Replace(identifier.Start, identifier.End, $"{name}: {fresh}");
            return;
          case Property { Computed: false } property when property.Key == identifier:
            return;
          default:
            module.Replace(identifier.Start, identifier.End, fresh);
            return;
        }
      }

      foreach (var child in node.ChildNodes)
        Visit(child, node);
    }

    foreach (var statement in module.Kept)
      Visit(statement, null);
  }

  /// <summary>The script: every module's text with what it folds away blanked, then what the entry does not reach blanked as well.</summary>
  private LinkedSource Compose(Module entry) {
    var files = new List<LinkedFile>();
    var text = new StringBuilder();
    var line = 1;
    foreach (var module in this._order) {
      var rewritten = module.Rewritten();
      var lines = rewritten.Count(character => character == '\n') + 1;
      files.Add(new LinkedFile(module.Path, line, lines));
      text.Append(rewritten).Append('\n');
      line += lines;
    }

    var linked = new LinkedSource(text.ToString(), files) { Exported = [.. entry.Exports.Values, .. entry.Object is { } one ? [one] : System.Array.Empty<string>()], HandedOut = entry.HandedOut, Warnings = entry.Warnings };
    return Reachability.Shake(linked, files[^1]);
  }

  /// <summary>A required file: where the specifier stands and what it says.</summary>
  /// <param name="Node">The <c>require</c> call, or the factory parameter it is bound to.</param>
  /// <param name="Specifier">The text given to <c>require</c>.</param>
  /// <param name="Optional">Whether the file is one of those a computed specifier may name, which the link takes only where it is a module (#2573).</param>
  private sealed record Request(Node Node, string Specifier, bool Optional = false);

  /// <summary>One file of the graph: its shape, its body, what it requires and exports and how its text changes.</summary>
  private sealed class Module {

    private readonly List<(int Start, int End, string Text)> _edits = [];

    private Module(string path, string source) {
      this.Path = path;
      this.Source = source;
    }

    public string Path { get; }

    public string Source { get; }

    /// <summary>The statements of the module that stay in the script.</summary>
    public List<Statement> Kept { get; } = [];

    /// <summary>The files the module requires, by the name it binds each to, in the order of the source.</summary>
    public List<(string Binding, Request Request)> Requests { get; } = [];

    /// <summary>The module each binding of a required file is, once loaded.</summary>
    public Dictionary<string, Module> Imports { get; } = new(StringComparer.Ordinal);

    /// <summary>What the module exports by name: the name of each export and the name of its declaration.</summary>
    public Dictionary<string, string> Exports { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The first export that is no name of the module - a value computed in the export itself - or
    /// <see langword="null"/>. Only a module that takes something of this one is refused for it: the
    /// entry's own exports are not read.
    /// </summary>
    public Node? Opaque { get; private set; }

    /// <summary>Every export the translation has no declaration for, a value computed in the export itself that it leaves out, in the order of the source.</summary>
    public List<Node> Computed { get; } = [];

    /// <summary>The names the module takes of required files under their own names - <c>const { x } = B</c>, <c>const x = B.x</c> - each with the binding of its file.</summary>
    public List<(string Name, string Binding, Node At)> Taken { get; } = [];

    /// <summary>The name of the one object the module exports - <c>module.exports = OpCodes</c> - or <see langword="null"/>.</summary>
    public string? Object { get; private set; }

    /// <summary>The names the module declares at its top level, each with its declaration.</summary>
    public IEnumerable<(string Name, Node Node)> Declarations {
      get {
        foreach (var statement in this.Kept) {
          switch (statement) {
            case FunctionDeclaration { Id: { } id } function:
              yield return (id.Name, function);
              break;
            case ClassDeclaration { Id: { } id } type:
              yield return (id.Name, type);
              break;
            case VariableDeclaration declaration:
              foreach (var declarator in declaration.Declarations)
                if (declarator.Id is Identifier { Name: var name })
                  yield return (name, declarator);
              break;
          }
        }

        foreach (var declared in this._declared)
          yield return declared;
      }
    }

    /// <summary>A diagnostic of a construct the link does not take, at a node of this file.</summary>
    public Diagnostic Refuse(Node node, string what)
      => JavaScriptFrontend.UnsupportedDescriptor.At($"'{what}' is not supported yet", this.Path, node.Location.Start.Line, node.Location.Start.Column + 1);

    /// <summary>Whether the module exports a name, by name or as its one object, so that another module may refer to it.</summary>
    public bool Exposes(string name) => this.Exports.ContainsValue(name) || this.Object == name;

    /// <summary>Whether an edit already covers a part of a range.</summary>
    public bool Covers(int start, int end) => this._edits.Exists(edit => edit.Start < end && start < edit.End);

    /// <summary>Replaces a range of the file by a name, padded with blanks to the length of the range so that every later column stays.</summary>
    public void Replace(int start, int end, string name) => this._edits.Add((start, end, name.PadRight(end - start)));

    /// <summary>Blanks a range of the file: every character but a line break becomes a blank.</summary>
    public void Blank(int start, int end)
      => this._edits.Add((start, end, new string([.. this.Source[start..end].Select(character => character is '\n' or '\r' ? character : ' ')])));

    /// <summary>The file with its edits applied.</summary>
    public string Rewritten() {
      var text = new StringBuilder(this.Source);
      foreach (var (start, end, replacement) in this._edits.OrderByDescending(edit => edit.Start)) {
        text.Remove(start, end - start);
        text.Insert(start, replacement);
      }

      return text.ToString();
    }

    /// <summary>The module a file is, or <see langword="null"/> when it is none of the three shapes.</summary>
    public static Module? Of(string path, string source, Program program) {
      var statements = program.Body.Where(statement => statement is not (Directive or EmptyStatement)).ToList();
      var module = new Module(path, source);
      if (statements is [ExpressionStatement { Expression: CallExpression { Callee: FunctionExpression wrapper } call }]) {
        var factory = call.Arguments.OfType<FunctionExpression>().LastOrDefault();
        if (factory is not null) {
          module.Factory(statements[0], wrapper, call, factory);
          return module;
        }

        // A wrapper that exports, or that requires a file into the global object and registers what it makes (#2610).
        var globals = wrapper.Params.OfType<Identifier>().Select(parameter => parameter.Name).ToList();
        if (Exported(wrapper.Body) || ((FunctionBody)wrapper.Body).Body.OfType<IfStatement>().Any(probe => Probes(probe.Test) && GlobalRequires(probe, globals).Any())) {
          module.Wrapper(statements[0], wrapper);
          return module;
        }

        return null;
      }

      if (!program.Body.Any(statement => Requires(statement) is not null || Loads(statement) is not null) && !Exported(program))
        return null;

      foreach (var statement in program.Body)
        module.Statement(statement, false);
      return module;
    }

    /// <summary>Whether a node assigns <c>module.exports</c>, or a member of it or of <c>exports</c> (#3783), anywhere in it.</summary>
    private static bool Exported(Node node)
      => node is AssignmentExpression { Left: MemberExpression { Object: Identifier { Name: "module" }, Property: Identifier { Name: "exports" } } }
        || node is AssignmentExpression { Left: MemberExpression { Computed: false } member } && IsExportsObject(member.Object)
        || node.ChildNodes.Any(Exported);

    /// <summary>A UMD factory: the wrapper and its call are blanked around the factory's body, whose parameters are the files the wrapper requires.</summary>
    private void Factory(Statement statement, FunctionExpression wrapper, CallExpression call, FunctionExpression factory) {
      var index = call.Arguments.ToList().IndexOf(factory);
      var parameter = index < wrapper.Params.Count ? wrapper.Params[index] as Identifier : null;
      var calls = parameter is null ? [] : Calls(wrapper.Body, parameter.Name).ToList();
      var required = calls.FirstOrDefault(made => made.Arguments.All(argument => Specifier(argument) is not null));
      if (required is null) {
        this.Problem = this.Refuse(wrapper, "a factory that its wrapper does not call with the files it requires");
      } else {
        // A file the wrapper requires for what it does when it is loaded, require('../block/kasumi.js'), which
        // registers what the factory looks up by name, comes before the module and binds nothing (#2380).
        // So is one whose module the wrapper binds to a name it never gives the factory, const des = require('../block/des.js') of mdc2.js (#2446).
        foreach (var (effect, at) in Effects(wrapper.Body, true).Select((effect, at) => (effect, at)))
          this.Requests.Add(($"$loaded{at}", new Request(effect, Specifier(effect)!)));

        for (var position = 0; position < factory.Params.Count; ++position) {
          if (factory.Params[position] is not Identifier { Name: var name } bound) {
            this.Problem = this.Refuse(factory.Params[position], "a factory parameter that is no name");
            continue;
          }

          if (position < required.Arguments.Count)
            this.Requests.Add((name, new Request(required.Arguments[position], Specifier(required.Arguments[position])!)));
          else
            this.Problem = this.Refuse(bound, $"the factory parameter '{name}', which the wrapper gives no required file");
        }
      }

      var body = (FunctionBody)factory.Body;
      this.Blank(statement.Start, body.Start + 1);
      this.Blank(body.End - 1, this.Source.Length);
      this.Blank(0, statement.Start);
      var keptBefore = this.Kept.Count;
      foreach (var inner in body.Body)
        this.Statement(inner, true);

      // A file the module requires for what it does when it is loaded from inside a function - try { require('../hash/sha1.js'); }
      // where the algorithm it registers is not found yet - is loaded before the module as well, which registers it from the start:
      // the call is gone, and require is the function it is wherever the module probes for it (#2409).
      // A block only for where require is, if (typeof require !== 'undefined') { require('./x.js'); }, is blanked as a probe; what it requires is loaded all the same.
      var probed = body.Body.OfType<IfStatement>().Where(inner => RequireProbes(inner.Test).Any());
      var kept = this.Kept.Skip(keptBefore).ToList();
      var literals = Literals(body).Distinct(StringComparer.Ordinal).ToList();
      foreach (var inner in kept.Concat(probed.Where(inner => !kept.Contains(inner)))) {
        var blanked = !kept.Contains(inner);
        foreach (var effect in Effects(inner)) {
          this.Requests.Add(($"$required{effect.Start}", new Request(effect, Specifier(effect)!)));
          if (!blanked)
            this.Blank(effect.Start, effect.End);
        }

        // const M = require('../hash/sha1.js') inside a function of the factory is that file, linked before the module as one the factory is
        // given is, and M.X the name X has in it (#2615). A name the module declares as anything else as well is refused.
        foreach (var (declaration, name, value, specifier) in ValueRequires(inner)) {
          if (this.Requests.FirstOrDefault(request => request.Binding == name).Request is { } other && other.Specifier != specifier)
            this.Problem = this.Refuse(declaration, $"'{name}', which binds two required files");
          else if (Declares(body, name))
            this.Problem = this.Refuse(declaration, $"'{name}', which binds a required file and is declared as another value");
          else
            this.Requests.Add((name, new Request(value, specifier)));
          if (!blanked)
            this.Blank(declaration.Start, declaration.End);
        }

        // require('../hash/' + name + '.js') and require(path) load the file the specifier names when the call runs: the link
        // takes, before the module, every file of the module's own strings it may name - the strings themselves, and lower-case
        // without dashes, as a name of an algorithm becomes the name of its file (#2573).
        foreach (var computed in ComputedEffects(inner)) {
          foreach (var specifier in Candidates(computed.Arguments[0], literals))
            this.Requests.Add(($"$required{computed.Start}:{specifier}", new Request(computed, specifier, true)));
          if (!blanked)
            this.Blank(computed.Start, computed.End);
        }

        if (!blanked) {
          foreach (var probe in RequireProbes(inner))
            this.Replace(probe.Start, probe.End, "\"function\"");
          // Where the module is loaded with require, module is the object of CommonJS.
          foreach (var probe in ModuleProbes(inner))
            this.Replace(probe.Start, probe.End, "\"object\"");
        }
      }
    }

    /// <summary>The declarations anywhere in a node whose every name is bound to a file, <c>const M = require('…');</c>, one per name.</summary>
    private static IEnumerable<(VariableDeclaration Declaration, string Name, CallExpression Value, string Specifier)> ValueRequires(Node node) {
      if (node is VariableDeclaration declaration && declaration.Declarations.All(declarator => declarator.Id is Identifier && Requires(declarator.Init) is not null)) {
        foreach (var declarator in declaration.Declarations)
          yield return (declaration, ((Identifier)declarator.Id).Name, (CallExpression)declarator.Init!, Requires(declarator.Init)!);
        yield break;
      }

      foreach (var child in node.ChildNodes)
        foreach (var found in ValueRequires(child))
          yield return found;
    }

    /// <summary>Whether a node declares a name as anything but a required file: a variable of another value, or a parameter.</summary>
    private static bool Declares(Node node, string name) => node switch {
      VariableDeclarator { Id: Identifier { Name: var declared }, Init: var value } when declared == name && Requires(value) is null => true,
      IFunction function when function.Params.Any(parameter => parameter is Identifier { Name: var declared } && declared == name) => true,
      _ => node.ChildNodes.Any(child => Declares(child, name))
    };

    /// <summary>The calls <c>require(…);</c> of a specifier that is no string literal, standing as statements anywhere in a node.</summary>
    private static IEnumerable<CallExpression> ComputedEffects(Node node) {
      if (node is ExpressionStatement { Expression: CallExpression { Callee: Identifier { Name: "require" }, Arguments: [var argument] } call } && argument is not StringLiteral)
        yield return call;

      foreach (var child in node.ChildNodes)
        foreach (var found in ComputedEffects(child))
          yield return found;
    }

    /// <summary>The relative specifiers a computed one may be, of the strings of the module: a variable any of them that names a file, a concatenation its literal ends around any.</summary>
    private static IEnumerable<string> Candidates(Expression argument, IReadOnlyCollection<string> literals) {
      var parts = new List<Expression>();
      void Flatten(Expression part) {
        if (part is BinaryExpression { Operator: Operator.Addition } sum) {
          Flatten(sum.Left);
          Flatten(sum.Right);
        } else {
          parts.Add(part);
        }
      }

      Flatten(argument);
      var prefix = string.Concat(parts.TakeWhile(part => part is StringLiteral).Select(part => ((StringLiteral)part).Value));
      var suffix = string.Concat(Enumerable.Reverse(parts).TakeWhile(part => part is StringLiteral).Reverse().Select(part => ((StringLiteral)part).Value));
      var names = literals.SelectMany(literal => (string[])[literal, literal.ToLowerInvariant(), literal.ToLowerInvariant().Replace("-", "", StringComparison.Ordinal)]);
      return names.Select(name => prefix + name + suffix).Where(specifier => specifier.StartsWith('.') && specifier.EndsWith(".js", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal);
    }

    /// <summary>The probes <c>typeof module</c> anywhere in a node.</summary>
    private static IEnumerable<UnaryExpression> ModuleProbes(Node node) {
      if (node is UnaryExpression { Operator: Operator.TypeOf, Argument: Identifier { Name: "module" } } probe)
        yield return probe;

      foreach (var child in node.ChildNodes)
        foreach (var found in ModuleProbes(child))
          yield return found;
    }

    /// <summary>The string literals anywhere in a node.</summary>
    private static IEnumerable<string> Literals(Node node)
      => node is StringLiteral { Value: var text } ? [text] : node.ChildNodes.SelectMany(Literals);

    /// <summary>The probes <c>typeof require</c> anywhere in a node.</summary>
    private static IEnumerable<UnaryExpression> RequireProbes(Node node) {
      if (node is UnaryExpression { Operator: Operator.TypeOf, Argument: Identifier { Name: "require" } } probe)
        yield return probe;

      foreach (var child in node.ChildNodes)
        foreach (var found in RequireProbes(child))
          yield return found;
    }

    /// <summary>An immediately invoked wrapper: its call is blanked around its body, whose parameters are the global object.</summary>
    private void Wrapper(Statement statement, FunctionExpression wrapper) {
      var body = (FunctionBody)wrapper.Body;
      this.Blank(0, body.Start + 1);
      this.Blank(body.End - 1, this.Source.Length);
      var globals = wrapper.Params.OfType<Identifier>().Select(parameter => parameter.Name).ToList();
      foreach (var inner in body.Body)
        this.Statement(inner, false, globals);
    }

    /// <summary>
    /// The files a probing <c>if</c> requires into a property of the global object - <c>global.X = require('…')</c>, where
    /// <c>global</c> is a parameter of the wrapper or <c>globalThis</c>, <c>window</c>, <c>self</c> - by the name of the property.
    /// </summary>
    private static IEnumerable<(string Name, Expression Required, string Specifier)> GlobalRequires(IfStatement probe, IReadOnlyList<string>? globals) {
      IEnumerable<Statement> statements = probe.Consequent is BlockStatement block ? block.Body : [probe.Consequent];
      foreach (var inner in statements)
        if (inner is ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Computed: false, Object: Identifier { Name: var owner }, Property: Identifier { Name: var name } }, Right: var required } }
            && ((globals ?? []).Contains(owner) || owner is "globalThis" or "window" or "self") && Requires(required) is { } specifier)
          yield return (name, required, specifier);
    }

    /// <summary>Why the file cannot be linked whatever the others are, or <see langword="null"/>.</summary>
    public Diagnostic? Problem { get; private set; }

    /// <summary>Takes a statement of the module's body: kept, or blanked where it only exports, requires or probes the environment.</summary>
    private void Statement(Statement statement, bool factory, IReadOnlyList<string>? globals = null) {
      var modules = this.Requests.Select(request => request.Binding).ToList();
      switch (statement) {
        case Directive or EmptyStatement:
          this.Blank(statement.Start, statement.End);
          return;
        case ReturnStatement { Argument: var value } when factory:
          this.Export(value);
          this.Close(statement);
          return;
        case IfStatement { Test: var test } probe when Probes(test) || IsAbsent(test, modules):
          // if (!global.OpCodes && typeof require !== 'undefined') global.OpCodes = require('…'): the file is required as OpCodes (#2610).
          foreach (var (name, required, specifier) in GlobalRequires(probe, globals))
            this.Requests.Add((name, new Request(required, specifier)));
          foreach (var exported in Assignments(statement))
            this.Export(exported);
          this.Close(statement);
          return;
        // exports.X = … and module.exports.X = … export a member of the module, a name or a value computed there (#3783).
        case ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Computed: false, Property: Identifier { Name: var key } } member, Right: var value } }
            when IsExportsObject(member.Object):
          this.Member(key, value, statement);
          this.Close(statement);
          return;
        case ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression target, Right: var value } }
            when IsExports(target) || target.Object is Identifier { Name: var owner } && (globals ?? []).Contains(owner):
          if (IsExports(target))
            this.Export(value);
          this.Close(statement);
          return;
        // A file required for what it does when it is loaded, require('./gcm.js'); at the top level, comes before the module and binds nothing (#2439).
        case ExpressionStatement when !factory && Loads(statement) is { } loaded:
          this.Requests.Add(($"$loaded{loaded.Start}", new Request(loaded, Specifier(loaded)!)));
          this.Blank(statement.Start, statement.End);
          return;
        case VariableDeclaration declaration when declaration.Declarations.All(declarator => Requires(declarator.Init) is not null || IsTaken(declarator, modules, globals)):
          foreach (var declarator in declaration.Declarations)
            this.Bind(declarator, globals);
          this.Blank(statement.Start, statement.End);
          return;
      }

      this.Kept.Add(statement);
    }

    /// <summary>
    /// Whether a declaration only takes something of a required file: destructures it, gives it another
    /// name (<c>const C = B;</c>) or takes one export under its own name (<c>const x = B.x;</c>).
    /// </summary>
    private static bool IsTaken(VariableDeclarator declarator, List<string> modules, IReadOnlyList<string>? globals) => declarator switch {
      { Id: ObjectPattern or Identifier, Init: Identifier { Name: var bound } } => modules.Contains(bound),
      { Id: ObjectPattern or Identifier } when FromGlobal(declarator.Init, globals) is { } required => modules.Contains(required),
      { Id: Identifier { Name: var name }, Init: MemberExpression { Computed: false, Object: Identifier { Name: var owner }, Property: Identifier { Name: var member } } } => member == name && modules.Contains(owner),
      _ => false
    };

    /// <summary>Binds what a declaration takes from a required file: the file itself, another name of it, or the names it destructures.</summary>
    private void Bind(VariableDeclarator declarator, IReadOnlyList<string>? globals) {
      if (declarator is { Id: Identifier { Name: var alias }, Init: Identifier { Name: var bound } }) {
        this.Requests.Add((alias, this.Requests.First(request => request.Binding == bound).Request));
        return;
      }

      // const OpCodes = global.OpCodes and const { x } = global.B are the file required into the global object (#2610).
      if (FromGlobal(declarator.Init, globals) is { } required) {
        if (declarator.Id is Identifier { Name: var other }) {
          if (other != required)
            this.Requests.Add((other, this.Requests.First(request => request.Binding == required).Request));
        } else {
          this.Destructure((ObjectPattern)declarator.Id, required);
        }

        return;
      }

      // const x = B.x is const { x } = B: the name it has in the module.
      if (declarator is { Id: Identifier { Name: var taken }, Init: MemberExpression { Object: Identifier { Name: var owner } } }) {
        this.Taken.Add((taken, owner, declarator));
        return;
      }

      if (Requires(declarator.Init) is { } specifier) {
        if (declarator.Id is Identifier { Name: var name })
          this.Requests.Add((name, new Request(declarator.Init!, specifier)));
        else
          this.Problem = this.Refuse(declarator, "a required file that is destructured");
        return;
      }

      this.Destructure((ObjectPattern)declarator.Id, ((Identifier)declarator.Init!).Name);
    }

    /// <summary>Takes the names a pattern destructures of a required file.</summary>
    private void Destructure(ObjectPattern pattern, string owner) {
      foreach (var property in pattern.Properties) {
        // Every name a module destructures is the name it has in that module: the script has one scope.
        if (property is not Property { Computed: false, Key: Identifier { Name: var key }, Value: Identifier { Name: var local } } || key != local)
          this.Problem = this.Refuse(property, "a destructured export under another name");
        else
          this.Taken.Add((key, owner, property));
      }
    }

    /// <summary>The name of <c>global.X</c>, where <c>global</c> is a parameter of the wrapper, or <see langword="null"/>.</summary>
    private static string? FromGlobal(Expression? init, IReadOnlyList<string>? globals)
      => init is MemberExpression { Computed: false, Object: Identifier { Name: var owner }, Property: Identifier { Name: var name } } && (globals ?? []).Contains(owner) ? name : null;

    /// <summary>Records what a module exports: an object literal of names, or the name of one object.</summary>
    private void Export(Node? value) {
      switch (value) {
        case null:
          // return; exports nothing.
          break;
        case Identifier { Name: var name }:
          this.Object = name;
          break;
        case ObjectExpression literal:
          foreach (var member in literal.Properties) {
            if (member is Property { Computed: false, Kind: PropertyKind.Init, Method: false, Key: Identifier { Name: var key }, Value: Expression item })
              this.Member(key, item, member);
            else
              this.Dropped(member, member is Property { Computed: false, Key: Identifier { Name: var named } } ? named : this.Source[member.Start..member.End]);
          }

          break;
        default:
          this.Opaque ??= value;
          this.Computed.Add(value);
          break;
      }
    }

    /// <summary>The values a statement that exports computes, which it declares where it stood (#3783), by the name of the export.</summary>
    private readonly List<(string Key, Node Value, Node At)> _computed = [];

    /// <summary>The names the module declares for the values it computes in its exports (#3783).</summary>
    private readonly List<(string Name, Node Node)> _declared = [];

    /// <summary>The statement or member that exports each name (#3783).</summary>
    private readonly Dictionary<string, Node> _exportedAt = new(StringComparer.Ordinal);

    /// <summary>The members set to <c>void 0</c>, as a compiler to CommonJS does in front of the module, by name (#3783).</summary>
    private readonly Dictionary<string, Node> _voided = new(StringComparer.Ordinal);

    private readonly List<Diagnostic> _dropped = [];

    /// <summary>
    /// The exports of values no translation can hand out, each a warning: the import goes on without them (#3783). So is a member that
    /// stays <c>undefined</c>, and one whose variable the module gives another value after the export, which an importer never sees.
    /// </summary>
    public IReadOnlyList<Diagnostic> Warnings => [.. this._dropped,
      .. this._voided.Where(voided => !this.Exports.ContainsKey(voided.Key)).Concat(this._exportedAt.Where(export => this.IsOutdated(export.Key))).Select(export => this.Omitted(export.Value, export.Key))];

    /// <summary>The names of the module's declarations it hands out, each with the value it has at the end of the module (#3783).</summary>
    public IReadOnlyList<string> HandedOut => [.. this.Exports.Where(export => !this.IsOutdated(export.Key)).Select(export => export.Value).Distinct(StringComparer.Ordinal)];

    /// <summary>Whether the module, as it loads, gives the variable of an export another value after the export copied it.</summary>
    private bool IsOutdated(string key)
      => this._exportedAt.TryGetValue(key, out var at) && this.Kept.Any(statement => statement.Start > at.Start && ModuleState.Assigns(statement, this.Exports[key]));

    private Diagnostic Omitted(Node at, string key)
      => JavaScriptFrontend.DroppedExportDescriptor.At($"export '{key}' is not part of the translation", this.Path, at.Location.Start.Line, at.Location.Start.Column + 1);

    /// <summary>
    /// Records one member the module exports (#3783): a name of the module, or a value it computes in the export, which becomes a
    /// declaration of the key where the export stood - one the module declares under that name already is a clash - or, for a value
    /// that is no plain expression, a warning.
    /// </summary>
    private void Member(string key, Node value, Node at) {
      // exports.A = exports.B = value exports both names; exports.A = void 0 is what a compiler writes before the export itself.
      if (value is AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Computed: false, Property: Identifier { Name: var other } } chained, Right: var shared }
          && IsExportsObject(chained.Object)) {
        // A value computed there is declared once, under the last name of the chain.
        if (Last(shared) is Identifier or UnaryExpression { Operator: Operator.Void })
          this.Member(key, Last(shared), at);
        else
          this.Dropped(at, key);
        this.Member(other, shared, at);
        return;
      }

      if (value is UnaryExpression { Operator: Operator.Void, Argument: Literal } or Identifier { Name: "undefined" }) {
        this._voided[key] = at;
        return;
      }

      if (value is Identifier { Name: var local }) {
        this.Exports[key] = local;
        this._exportedAt[key] = at;
        return;
      }

      if (!IsPlain(value)) {
        this.Dropped(at, key);
        return;
      }

      if (this.Declarations.Any(declared => declared.Name == key) || this.Exports.ContainsKey(key)) {
        this.Problem ??= this.Refuse(at, $"the export {key}, whose name the module declares as another value");
        return;
      }

      this._computed.Add((key, value, at));
      this._declared.Add((key, at));
      this.Exports[key] = key;
    }

    /// <summary>An export the translation leaves out, as a warning; a module that takes it from this one is refused for it.</summary>
    private void Dropped(Node at, string key) {
      this.Opaque ??= at;
      this.Computed.Add(at);
      this._dropped.Add(this.Omitted(at, key));
    }

    /// <summary>The value at the end of a chain of assignments.</summary>
    private static Node Last(Node value) => value is AssignmentExpression { Operator: Operator.Assignment, Right: var next } ? Last(next) : value;

    /// <summary>
    /// Whether an exported value is a plain expression a declaration can hold (#3783): a literal, a list of them, an arithmetic of
    /// them, a frozen or typed array of a list; no function, no <c>this</c>, no name of the module system.
    /// </summary>
    private static bool IsPlain(Node value) => value switch {
      Literal => true,
      TemplateLiteral { Expressions.Count: 0 } => true,
      ArrayExpression list => list.Elements.All(item => item is not null && IsPlain(item)),
      UnaryExpression unary => IsPlain(unary.Argument),
      // A logical expression is one of the binary ones.
      BinaryExpression binary => IsPlain(binary.Left) && IsPlain(binary.Right),
      ConditionalExpression choice => IsPlain(choice.Test) && IsPlain(choice.Consequent) && IsPlain(choice.Alternate),
      Identifier { Name: var name } => !_environment.Contains(name) && name != "undefined",
      CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Object" }, Property: Identifier { Name: "freeze" } }, Arguments: [ArrayExpression frozen] } => IsPlain(frozen),
      NewExpression { Callee: Identifier { Name: var typed }, Arguments: [ArrayExpression listed] } => Inference.TypeInference.TypedArrays.ContainsKey(typed) && IsPlain(listed),
      _ => false
    };

    /// <summary>
    /// Blanks a statement that exports, or puts in its place the declarations of the values it computes (#3783), each on the line of its
    /// member: every line of the statement stays, so that every later line of the file does.
    /// </summary>
    private void Close(Statement statement) {
      var computed = this._computed.Where(each => each.At.Start >= statement.Start && each.At.End <= statement.End).ToList();
      if (computed.Count == 0) {
        this.Blank(statement.Start, statement.End);
        return;
      }

      string Lines(int start, int end) => new([.. this.Source[start..end].Select(character => character is '\n' or '\r' ? character : ' ')]);
      var text = new StringBuilder();
      var at = statement.Start;
      foreach (var (key, value, member) in computed) {
        text.Append(Lines(at, member.Start)).Append("const ").Append(key).Append(" = ").Append(this.Source[value.Start..value.End]).Append(';');
        text.Append(new string([.. this.Source[member.Start..value.Start].Where(character => character == '\n')]));
        text.Append(new string([.. this.Source[value.End..member.End].Where(character => character == '\n')]));
        at = member.End;
      }

      text.Append(Lines(at, statement.End));
      this._edits.Add((statement.Start, statement.End, text.ToString()));
      this._computed.RemoveAll(computed.Contains);
    }

    /// <summary>The assignments of <c>module.exports</c> inside a statement, their values.</summary>
    private static IEnumerable<Node> Assignments(Node node) {
      if (node is AssignmentExpression { Left: MemberExpression target, Right: var value } && IsExports(target)) {
        yield return value;
        yield break;
      }

      foreach (var child in node.ChildNodes)
        foreach (var assigned in Assignments(child))
          yield return assigned;
    }

    /// <summary>Whether a node is <c>exports</c> or <c>module.exports</c>, whose members a CommonJS module exports (#3783).</summary>
    private static bool IsExportsObject(Node node) => node is Identifier { Name: "exports" } || node is MemberExpression member && IsExports(member);

    /// <summary>Whether a member is <c>module.exports</c>.</summary>
    private static bool IsExports(MemberExpression member)
      => member is { Computed: false, Object: Identifier { Name: "module" }, Property: Identifier { Name: "exports" } };

    /// <summary>Whether a test only finds out where the code runs: <c>typeof module</c>, <c>module.exports</c>, <c>define.amd</c> and their combinations.</summary>
    private static bool Probes(Node test) => test switch {
      UnaryExpression { Operator: Operator.TypeOf, Argument: Identifier { Name: var name } } => _environment.Contains(name),
      UnaryExpression { Operator: Operator.LogicalNot, Argument: var inner } => Probes(inner),
      MemberExpression { Computed: false, Object: Identifier { Name: var name } } => _environment.Contains(name),
      Identifier { Name: var name } => _environment.Contains(name),
      StringLiteral => true,
      BinaryExpression { Left: var left, Right: var right } => Probes(left) && Probes(right),
      _ => false
    };

    /// <summary>Whether a test asks whether a required module is missing, <c>!B</c>: once linked it never is.</summary>
    private static bool IsAbsent(Node test, List<string> modules)
      => test is UnaryExpression { Operator: Operator.LogicalNot, Argument: Identifier { Name: var name } } && modules.Contains(name);

    /// <summary>The specifier of a <c>require('…')</c> call, or <see langword="null"/>.</summary>
    private static string? Requires(Node? node)
      => node is CallExpression { Callee: Identifier { Name: "require" }, Arguments: [StringLiteral { Value: var specifier }] } ? specifier : null;

    /// <summary>The specifier of a <c>require('…')</c> argument, or <see langword="null"/>.</summary>
    private static string? Specifier(Node node) => Requires(node);

    /// <summary>
    /// The calls <c>require('…');</c> that stand as statements of their own anywhere in a node, in source order; with
    /// <paramref name="bound"/> those that initialize a declaration as well.
    /// </summary>
    private static IEnumerable<CallExpression> Effects(Node node, bool bound = false) {
      if (node is ExpressionStatement { Expression: CallExpression call } && Requires(call) is not null)
        yield return call;
      if (bound && node is VariableDeclarator { Init: CallExpression loaded } && Requires(loaded) is not null)
        yield return loaded;

      foreach (var child in node.ChildNodes)
        foreach (var found in Effects(child, bound))
          yield return found;
    }

    /// <summary>The calls of a named function anywhere in a node.</summary>
    private static IEnumerable<CallExpression> Calls(Node node, string name) {
      if (node is CallExpression { Callee: Identifier { Name: var callee } } call && callee == name)
        yield return call;

      foreach (var child in node.ChildNodes)
        foreach (var found in Calls(child, name))
          yield return found;
    }

    /// <summary>The call of a statement that is only <c>require('…');</c>, or <see langword="null"/>.</summary>
    private static CallExpression? Loads(Statement statement)
      => statement is ExpressionStatement { Expression: CallExpression call } && Requires(call) is not null ? call : null;

    /// <summary>Whether a statement requires a file at the top level.</summary>
    public static string? Requires(Statement statement)
      => statement is VariableDeclaration declaration ? declaration.Declarations.Select(declarator => Requires(declarator.Init)).FirstOrDefault(found => found is not null) : null;

  }

}
