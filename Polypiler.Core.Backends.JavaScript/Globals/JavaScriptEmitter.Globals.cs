using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.JavaScript.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.JavaScript;

public static partial class JavaScriptEmitter {

  private sealed partial class Writer {

    /// <summary>The name each global of the module is written with.</summary>
    private readonly Dictionary<IrGlobal, string> _globals = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Gives every global of the module its name: the source name, unless a parameter or a local of a
    /// function has it, which would hide the global inside that function. Such a global gets
    /// <c>$g</c> appended, which no name of a source and no other name the emitter makes has.
    /// </summary>
    private void NameGlobals(IrModule module) {
      var variables = module.Functions.SelectMany(function => function.Parameters.Concat(function.Locals)).Select(variable => this.Name(variable.Name)).ToHashSet();
      foreach (var global in module.Globals) {
        var name = this.Name(global.Name);
        this._globals[global] = variables.Contains(name) ? name + "$g" : name;
      }
    }

    /// <summary>
    /// The globals of the module, declared after its constants and before its functions, in the
    /// module itself, in the body of a CommonJS module or inside the function of a script, and so
    /// private to the module in every format: <c>let</c> where the level has it, <c>var</c> where it
    /// has not, and <c>const</c> for an array no statement replaces (#3938). A global without an
    /// initializer starts as the zero of its type, as it does in the IR, an object as <c>null</c>. A 64-bit integer is a
    /// <c>BigInt</c>, or the object of its halves where the level has no <c>BigInt</c>, as everywhere.
    /// </summary>
    private List<JsStatement> Globals(IrModule module) {
      var declarations = new List<JsStatement>();
      var owned = module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields).ToHashSet();
      var replaced = IrReplacedGlobals.Of(module);
      foreach (var global in module.Globals.Where(global => !owned.Contains(global))) {
        var name = this._globals[global];
        this._construct = $"the global '{global.Name}'";
        this.Describe(global.Type);
        // An array no statement replaces (#3938), a read-only global never assigned again (#3783): a const where the profile has one.
        var keyword = (global.Type.IsArray && !replaced.Contains(global.Name) || global.Mutability != IrGlobalMutability.Mutable) && this.Native("const") ? "const" : this.Let;
        var value = this.PlainArrays.Contains(global.Name) ? this.Listed(global.Initializer!)
          : global.Initializer is { } initializer ? this.Value(initializer)
          : global.Type.IsObject ? this.Value(new IrNull(global.Type))
          // An optional starts as the first missing value of its type (#2029).
          : global.Type.IsOptional ? this.Value(new IrNone(global.Type))
          : this.Constant(global.Type, 0).Node;
        JsStatement declaration = new JsVariableDeclaration(keyword, [new JsDeclarator(name, value)]);
        declarations.Add(this.Exporting(global.IsPublic, global.Name, name, declaration, global.Mutability == IrGlobalMutability.Mutable && (!global.Type.IsArray || replaced.Contains(global.Name))) with {
          Leading = declarations.Count == 0 ? JsTrivia.Blank : JsTrivia.None
        });
      }

      return declarations;
    }

    private IReadOnlySet<string>? _plainArrays;

    /// <summary>
    /// The exported array globals written as plain Arrays, by name. An exported Array the source lists stays a plain Array, as the source
    /// made it, where the module only reads and writes its elements (#3783); so does one a statement replaces, where each Array that
    /// replaces it is listed too (#3938).
    /// </summary>
    private IReadOnlySet<string> PlainArrays {
      get {
        if (this._plainArrays is not null)
          return this._plainArrays;

        var computed = IrReplacedGlobals.Assignments(this._module!).Where(assign => !IsListed(assign.Value)).Select(assign => assign.Global.Name).ToHashSet(System.StringComparer.Ordinal);
        return this._plainArrays = this._module!.Globals.Where(global => global.IsPublic && IsListed(global.Initializer) && !computed.Contains(global.Name) && OnlyElements(this._module!, global))
          .Select(global => global.Name).ToHashSet(System.StringComparer.Ordinal);
      }
    }

    /// <summary>Whether a value is an Array the source lists, element by element.</summary>
    private static bool IsListed(IrExpr? value) => value is IrIntrinsic { Op: IrIntrinsicOp.ArrayOf };

    /// <summary>A listed Array as the plain Array the source made.</summary>
    private JsArray Listed(IrExpr value) => new([.. ((IrIntrinsic)value).Arguments.Select(this.Value)]);

    /// <summary>
    /// Whether the module names an array global only to read, write or measure its elements (#3783), which a plain Array does as a typed array
    /// does: no copy, fill or call that a typed array's own methods would serve.
    /// </summary>
    private static bool OnlyElements(IrModule module, IrGlobal global) {
      bool Named(IrExpr expression) => expression is IrGlobalRef reference && reference.Global.Name == global.Name;
      var bodies = module.Functions.Select(function => function.Body).ToList();
      var nodes = bodies.SelectMany(IrTree.Nodes).Concat(module.Globals.Select(other => other.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)).ToList();
      var elements = nodes.Count(node => node is IrArrayLoad load && Named(load.Array) || node is IrArrayLength length && Named(length.Array))
        + bodies.SelectMany(IrBodies.Statements).OfType<IrStore>().Count(store => Named(store.Array));
      return nodes.Count(Named) == elements;
    }

    /// <summary>A global of the module as an expression of its type.</summary>
    private JsExpression GlobalName(IrGlobal global) => Dotted(this._globals[global]) with { Type = global.Type };

    /// <summary>An assignment to a global of the module.</summary>
    private JsAssignment GlobalAssignment(IrGlobalAssign assign) {
      var target = this.GlobalName(assign.Global);
      return new JsAssignment(target, "=", this.PlainArrays.Contains(assign.Global.Name) ? this.Listed(assign.Value) : this.Value(assign.Value));
    }

  }

}
