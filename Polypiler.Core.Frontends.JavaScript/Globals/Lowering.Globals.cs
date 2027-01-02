using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

internal sealed partial class Lowering {

  /// <summary>
  /// A variable as it is read: a local or parameter, or a global of the module. A variable of the
  /// module that a function uses was lowered before the function, or refused, and then no function is.
  /// </summary>
  private static IrExpr Read(Variable variable) => variable.IsGlobal ? new IrGlobalRef(variable.Global!) : new IrLocalRef(variable.Local!);

  /// <summary>An assignment to a variable, a local or a global of the module, that <see cref="Read"/> accepted.</summary>
  private static IrStmt Write(Variable variable, IrExpr value)
    => variable.IsGlobal ? new IrGlobalAssign(variable.Global!, value) : new IrAssign(variable.Local!, value);

  /// <summary>
  /// Lowers a variable of the module to a global, or adds the reason it is refused to the
  /// diagnostics. It has the type the inference found for it from every value that reaches it, and
  /// the value of its initializer in that type; a variable declared without one starts as zero,
  /// which no function can see: a read that an assignment of the same function does not precede is
  /// refused, as for a local. The initializer is an expression, which declares no temporary; an
  /// object new makes is made when the module loads.
  /// </summary>
  public void Global(Variable global, FunctionModel initializers, List<Diagnostic> diagnostics) {
    this._model = initializers;
    this._locals.Clear();
    this._assigned = [];
    types.Enter(initializers);
    try {
      if (global.Problem is { } problem)
        throw this.Unsupported(global.Declaration, problem);

      this.CheckType(global.Type, global.Name, global.Evidence ?? global.Declaration);
      var type = this.Storable(global.Type, global.Initializer ?? global.Declaration);
      if ((type.Element ?? type).IsStruct)
        throw this.Unsupported(global.Declaration, $"an object in the variable {global.Name} of the module");

      if (this.IsInternal(type))
        global.IsExported = false;

      // A string declared without a value would start as undefined, which no string of the IR is.
      if (type.IsString && global.Initializer is null)
        throw this.Unsupported(global.Declaration, $"a string in the variable {global.Name} of the module without an initializer");

      // A class declared after the variable is not yet initialized when the module makes the object: JavaScript throws (#2752).
      if (global.Initializer is NewExpression { Callee: Identifier { Name: var made } } && types.Classes.GetValueOrDefault(made) is { } early
          && early.Declaration.Start > global.Declaration.Start)
        throw this.Unsupported(global.Initializer, $"new {made}, a class the module declares after {global.Name}");

      // A value an earlier import folded is the constant it computes, which is static (#2754).
      if (this.Folded.TryGetValue(global.Name, out var computed) && ModuleState.Constant(type, computed) is { } folded) {
        global.Global = new IrGlobal(global.Name, type, folded) { IsPublic = global.IsExported, Visibility = Visible(global), Mutability = Handed(global) };
        if (global.IsConstant)
          this._constantGlobals.Add(global.Global);

        return;
      }

      var initializer = global.Initializer is null ? null : this.Value(global.Initializer, type);
      // An initializer the IR does not take as static - objects made with new, the length of an array - is assigned by the
      // module's initializer when the module loads, and so is one that reads a variable assigned so, in source order (#2641),
      // and one that calls a function that reads or writes a variable of the module, as those declared before it (#2652).
      if (initializer is not null && (!IrVerifier.IsStaticInitializer(initializer) || this.ReadsDeferred(initializer) || !type.IsArray && types.CallsModuleReader(global.Initializer!))) {
        // An array global holds one array for the whole life of the module: a listed one is made of its length and filled, a
        // computed one of the length it has whatever the module did before (#2660) and filled with a copy of its elements.
        var length = initializer is IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } listed ? listed.Arguments.Count : type.IsArray ? this.StaticLength(initializer) : 0;
        // One of a length only the call knows may fold, once the functions are lowered (#2754); it is refused where it does not.
        if (length is null) {
          if (this.Folded.Count > 0)
            throw this.Unsupported(global.Initializer!, UnsizedText(global.Name));

          this.Unsized.Add(global);
          length = 0;
        }

        // Until then the variable holds an empty value of its type, which nothing reads.
        IrExpr? placeholder = type.Kind switch {
          IrTypeKind.Array => new IrNewArray(type, new IrConst(IrType.I32, length.Value)),
          IrTypeKind.String => new IrStrConst(""),
          IrTypeKind.List => new IrCollection(IrCollectionOp.ListNew, type, []),
          // An object new makes - a parameter set of a class of the file - is null until the module makes it (#2506, #2752).
          IrTypeKind.Object => new IrNull(type),
          _ => null
        };
        global.Global = new IrGlobal(global.Name, type, placeholder) { IsPublic = global.IsExported, Visibility = Visible(global) };
        this.Deferred.Add(new(global, initializer, [.. this._locals]));
        return;
      }

      global.Global = new IrGlobal(global.Name, type, initializer) { IsPublic = global.IsExported, Visibility = Visible(global), Mutability = Handed(global) };
      if (global.IsConstant)
        this._constantGlobals.Add(global.Global);
    } catch (Refusal refusal) {
      diagnostics.Add(refusal.Diagnostic);
    } finally {
      if (global.Global is { Type.IsArray: true } made && types.IsReassigned(global))
        this._replacedArrays.Add(made);
    }
  }

  /// <summary>The array variables of the module a statement gives another Array (#3938).</summary>
  private readonly HashSet<IrGlobal> _replacedArrays = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a statement gives an array variable of the module another Array (#3938).</summary>
  public bool IsReplaced(IrGlobal global) => this._replacedArrays.Contains(global);

  /// <summary>
  /// Whether an expression is an array of the module that holds one array for good: no statement replaces it (#3938), so it is read
  /// again rather than held.
  /// </summary>
  private bool IsOneArray(IrExpr expression) => expression is IrGlobalRef { Type.IsArray: true, Global: var global } && !this._replacedArrays.Contains(global);

  /// <summary>
  /// The array a method reads after its arguments, which JavaScript evaluates before them: a replaced array of the module (#3938) held
  /// in a local where an argument runs code that may replace it, any other as it is.
  /// </summary>
  private IrExpr HeldBefore(IrExpr receiver, IReadOnlyList<Node> arguments, List<IrStmt> into)
    => receiver is IrGlobalRef { Global: var global } && this._replacedArrays.Contains(global) && Changeable(receiver, arguments) ? this.Once(receiver, into) : receiver;

  /// <summary>
  /// Whether an importer would read a value of a type as the translation holds it, not as the source gives it (#3783): a tagged value of several
  /// types, and a row of a table of tuples, an object of a class the source has not (#2843). Such a variable is not exported.
  /// </summary>
  private bool IsInternal(IrType type)
    => type.IsVariant || type.ClassType is { } row && types.Classes.Values.Any(owner => owner.IsMade && owner.Ir == row) || type.Element is { } element && this.IsInternal(element);

  /// <summary>Who may name a variable of the module: a private static field its class alone.</summary>
  private static IrVisibility Visible(Variable global) => global.IsPrivate ? IrVisibility.Private : IrVisibility.Public;

  /// <summary>
  /// How an exported variable is handed out (#3783): a const, which nothing assigns again, read-only, so that a target names and writes it as
  /// the constant it is, a list of rows as much as an array; any other variable as the module's own, which it may write.
  /// </summary>
  private static IrGlobalMutability Handed(Variable global) => global is { IsExported: true, IsConstant: true } ? IrGlobalMutability.ReadOnly : IrGlobalMutability.Mutable;

  /// <summary>The values of the variables of the module an earlier import of the file folded, by name (#2754).</summary>
  public IReadOnlyDictionary<string, object> Folded { get; init; } = new Dictionary<string, object>();

  /// <summary>The array variables of the module computed when it loads to a length no static evaluation finds, which only a fold sizes (#2754).</summary>
  public List<Variable> Unsized { get; } = [];

  /// <summary>Refuses an array variable of the module computed to a length only the module knows when it loads.</summary>
  public Diagnostic UnsizedRefusal(Variable global) => this.Unsupported(global.Initializer!, UnsizedText(global.Name)).Diagnostic;

  private static string UnsizedText(string name) => $"an array in the variable {name} of the module that is computed when the module loads";

  /// <summary>The variables of the module declared <c>const</c> whose initializers are static, which keep their first values (#2660).</summary>
  private readonly HashSet<IrGlobal> _constantGlobals = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The length of an array the module computes when it loads, when it is the same whatever the module ran before (#2660): the
  /// value calls no function and reads constants and the variables of the module this lowering saw declared <c>const</c> with a
  /// static value - a numeric one keeps it, and an array keeps its length - so the interpreter computes it from their initializers.
  /// </summary>
  private int? StaticLength(IrExpr value) {
    var read = new List<IrGlobal>();
    var constants = new HashSet<IrModuleConst>(ReferenceEqualityComparer.Instance);
    var pending = new Queue<IrExpr>([value]);
    while (pending.TryDequeue(out var next)) {
      foreach (var node in IrTree.Nodes(next)) {
        switch (node) {
          case IrCall or IrForeignCall or IrInvoke or IrMethodCall or IrNew:
            return null;
          case IrConstRef constant:
            constants.Add(constant.Constant);
            break;
          case IrGlobalRef reference when !this._constantGlobals.Contains(reference.Global):
            return null;
          case IrGlobalRef reference when !read.Contains(reference.Global):
            read.Add(reference.Global);
            pending.Enqueue(reference.Global.Initializer!);
            break;
        }
      }
    }

    var module = new IrModule("length", [new IrFunction("length", false, IrType.I32, [], [], new IrBlock([new IrReturn(new IrArrayLength(value))]))], [.. constants]) {
      Globals = [.. this._constantGlobals.Where(read.Contains)]
    };
    try {
      return (int)IrInterpreter.Call(module, "length", [])!;
    } catch (IrException) {
      return null;
    }
  }

  /// <summary>The variables of the module whose values the module's initializer assigns, in source order, with the locals their values declare (#2641).</summary>
  public List<DeferredGlobal> Deferred { get; } = [];

  /// <summary>Whether a value reads a variable of the module that the module's initializer assigns (#2641).</summary>
  private bool ReadsDeferred(IrExpr value) {
    var deferred = this.Deferred.Select(each => each.Variable.Global!).ToHashSet(ReferenceEqualityComparer.Instance);
    return IrTree.Nodes(value).Any(node => node is IrGlobalRef reference && deferred.Contains(reference.Global));
  }

  /// <summary>Refuses a statement at the top level of a module that has variables: it would run, and change them, when the module is loaded.</summary>
  public Diagnostic TopLevel(Node statement)
    => this.Unsupported(statement, TypeScriptEnum(statement) is { } named
      ? $"the TypeScript-style enum {named}, an object that maps names to numbers and numbers to names: an enum object is Object.freeze({{ … }})"
      : "a statement at the top level of the module").Diagnostic;

  /// <summary>Refuses a statement the module runs when it is loaded that reads a variable of the module declared after it (#1410).</summary>
  public Diagnostic ReadEarly(Node statement, string name)
    => this.Unsupported(statement, $"{name}, read before the module computes it").Diagnostic;

  /// <summary>Refuses an initializer that calls a function that reads or writes a variable of the module.</summary>
  public Diagnostic Impure(Node initializer, string function)
    => this.Unsupported(initializer, $"an initializer that calls {function}, which reads or writes a variable of the module").Diagnostic;

  /// <summary>Refuses an initializer that runs a function that uses a class the module declares after the variable (#3839).</summary>
  public Diagnostic UsedEarly(Node initializer, string owner, string name)
    => this.Unsupported(initializer, $"a use of {owner}, a class the module declares after {name}").Diagnostic;

}

/// <summary>A variable of the module that the module's initializer gives its value (#2641).</summary>
/// <param name="Variable">The variable, lowered to its global with a placeholder value.</param>
/// <param name="Value">The value of its initializer.</param>
/// <param name="Locals">The locals the value declares.</param>
internal sealed record DeferredGlobal(Variable Variable, IrExpr Value, IReadOnlyList<IrLocal> Locals);
