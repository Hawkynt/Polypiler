using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// The memories (<c>memory&lt;T&gt;</c>, <c>readonly memory&lt;T&gt;</c>) of a module that an array of their own stands for (#4920):
/// nothing writes an element through one of them, and nothing writes the array one is made of once it is made, so a copy of the
/// part cannot be told from the view. The array is a constant table, one made where the memory is, one only a variable of the
/// function holds, or a parameter whose memory ends with the call. One memory that is none of these leaves the module as it is,
/// and the backend refuses it by name: a shared buffer with a range is #3181's.
/// </summary>
internal sealed class KeptMemories {

  /// <summary>What becomes of a value that names an array or a view, where it stands and through the variables and parameters given it.</summary>
  [Flags]
  private enum Use {

    /// <summary>Its elements are read, its length is.</summary>
    Read = 0,

    /// <summary>An element is written where it stands.</summary>
    Write = 1,

    /// <summary>An element is written through another variable given it, at any time.</summary>
    WriteElsewhere = 2,

    /// <summary>A place that outlives the function, or that the analysis does not follow, holds it.</summary>
    Keep = 4,

    /// <summary>The function gives it back.</summary>
    Return = 8

  }

  /// <summary>An expression of a function with what holds it.</summary>
  /// <param name="Node">The expression.</param>
  /// <param name="Parent">The expression it is an operand of; <see langword="null"/> where the statement holds it.</param>
  /// <param name="Statement">The statement it is evaluated by.</param>
  /// <param name="Index">Its position among the operands, or among the expressions of the statement.</param>
  /// <param name="Position">The position of the statement in the function; the statements of a value's block have that of the statement around them.</param>
  /// <param name="Loops">The loops around it, the outermost first, each from its first to its last position.</param>
  /// <param name="InLambda">Whether the body of a function value holds it.</param>
  private sealed record Site(IrExpr Node, Site? Parent, IrStmt Statement, int Index, int Position, IReadOnlyList<Loop> Loops, bool InLambda);

  /// <summary>A loop: the positions of its first and its last statement.</summary>
  private sealed class Loop(int first) {

    public int First { get; } = first;

    public int Last { get; set; } = first;

  }

  private readonly Dictionary<string, IrFunction> _functions;
  private readonly Dictionary<string, List<Site>> _sites = new(StringComparer.Ordinal);
  private readonly Dictionary<string, List<(IrLocal Local, IReadOnlyList<Loop> Loops)>> _declared = new(StringComparer.Ordinal);
  private readonly Dictionary<string, Dictionary<IrLocal, Use>> _through = new(StringComparer.Ordinal);
  private readonly Dictionary<(string Function, bool OrNull), bool> _fresh = [];

  private KeptMemories(IrModule module) => this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);

  /// <summary>The module with its memories written as arrays, or the module itself where it has none or one of them has to stay.</summary>
  /// <param name="module">The module, its optional references not lowered yet.</param>
  public static IrModule Run(IrModule module)
    => RetypedMemories.Mentioned(module) && RetypedMemories.CanChange(module) && StoredMemories.All(module) && new KeptMemories(module) is var memories && memories.Qualifies()
      // A memory of all of an array made where the memory is takes the array itself, where it is never null, of which no view is.
      ? RetypedMemories.Run(module, source => memories.IsFresh(source, false)) : module;

  private bool Qualifies() => this._functions.Values.All(function => this.Sites(function).All(site => this.Qualifies(function, site)));

  /// <summary>Whether an expression is none that keeps a memory from being an array.</summary>
  private bool Qualifies(IrFunction function, Site site) => site.Node switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Arguments: [var source, ..] } view
      => view.Type.IsMemory ? source.Type.IsMemory || this.IsUnwritten(function, site, source) : !source.Type.IsMemory || this.Of(function, site) == Use.Read,
    // Two memories of one array are equal as views; their copies would not be as references.
    IrReferenceEquals or IrGenericEquals or IrStructEquals or IrGenericCompare => !IrTree.Operands(site.Node).Any(operand => operand.Type.IsMemory),
    _ => true
  };

  /// <summary>Whether nothing writes the array a memory is made of from then on, for as long as somebody may read the memory.</summary>
  private bool IsUnwritten(IrFunction function, Site made, IrExpr source) {
    if (source is IrConstRef || this.IsFresh(source, true))
      return true;
    if (source is not IrLocalRef { Local: var local } || made.InLambda)
      return false;

    var given = Given(function, local).ToList();
    var isParameter = function.Parameters.Any(parameter => ReferenceEquals(parameter, local));
    // A parameter's array is the caller's: it stays as it is until the call ends, and the memory must not outlive that.
    if (isParameter ? given.Count > 0 || Suspends(function) || this.Of(function, made) != Use.Read : !given.All(array => this.IsFresh(array, true)))
      return false;

    // A variable declared in the body of a loop is a new one each round, so only the loops inside its scope run again on its array.
    var scope = isParameter ? [] : this.LoopsOfDeclaration(function, local);
    var loop = made.Loops.FirstOrDefault(candidate => !scope.Contains(candidate));
    foreach (var site in this.Sites(function).Where(site => Names(site, local))) {
      var use = site.InLambda ? Use.Keep : this.Of(function, site);
      if ((use & ~Use.Write) != Use.Read || use == Use.Write && (site.Position >= made.Position || loop is not null && site.Position >= loop.First))
        return false;
    }

    return true;
  }

  /// <summary>The values a variable is given, each of its declarations, assignments and binds.</summary>
  private static IEnumerable<IrExpr> Given(IrFunction function, IrLocal local) => IrClosures.Within(function.Body).SelectMany(statement => (statement switch {
    IrDeclare { Local: var declared, Initializer: { } value } when ReferenceEquals(declared, local) => [value],
    IrAssign { Local: var assigned, Value: var value } when ReferenceEquals(assigned, local) => [value],
    _ => (IEnumerable<IrExpr>)[]
  }).Concat(IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrBind>().Where(bind => ReferenceEquals(bind.Local, local)).Select(bind => bind.Value)));

  /// <summary>The loops around the declaration of a variable; none where it is declared nowhere or in two places.</summary>
  private IReadOnlyList<Loop> LoopsOfDeclaration(IrFunction function, IrLocal local) {
    this.Sites(function);
    return this._declared[function.Name].Where(declared => ReferenceEquals(declared.Local, local)).ToList() is [var only] ? only.Loops : [];
  }

  /// <summary>Whether a function's body runs on after the call of it has returned.</summary>
  private static bool Suspends(IrFunction function) => function.IsAsync || function.ReturnType.Kind is IrTypeKind.Sequence or IrTypeKind.Cursor;

  private static bool Names(Site site, IrLocal local) => site.Node is IrLocalRef { Local: var named } && ReferenceEquals(named, local);

  /// <summary>Whether an expression gives a new array nothing else holds, or null where that is allowed.</summary>
  private bool IsFresh(IrExpr value, bool orNull) => value switch {
    IrNull => orNull,
    IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.ViewToArray } => true,
    IrConditional choice => this.IsFresh(choice.WhenTrue, orNull) && this.IsFresh(choice.WhenFalse, orNull),
    IrCall call => this.GivesFresh(call.Function, orNull),
    IrMethodCall { Kind: IrMethodCallKind.Direct } call => this.GivesFresh(call.Method.Function, orNull),
    _ => false
  };

  /// <summary>Whether every array a function gives back is a new one that nothing else holds.</summary>
  private bool GivesFresh(string name, bool orNull) {
    if (this._fresh.TryGetValue((name, orNull), out var known))
      return known;
    // A function that gives back what a call of itself does: not shown.
    this._fresh[(name, orNull)] = false;
    return this._fresh[(name, orNull)] = this._functions.TryGetValue(name, out var function) && !Suspends(function)
      && this.Returned(function).All(site => this.IsFresh(site.Node, orNull) || this.IsOwnVariable(function, site.Node, orNull));
  }

  /// <summary>Whether what a function returns is a variable that only ever held new arrays, which the function only reads, writes and returns.</summary>
  private bool IsOwnVariable(IrFunction function, IrExpr value, bool orNull)
    => value is IrLocalRef { Local: var local } && !function.Parameters.Any(parameter => ReferenceEquals(parameter, local))
      && Given(function, local).ToList() is { Count: > 0 } given && given.All(array => this.IsFresh(array, orNull))
      && this.Sites(function).Where(site => Names(site, local)).All(site => !site.InLambda
        && (this.Of(function, site) & ~Use.Write) is var use && (use == Use.Read || use == Use.Return && site.Parent is null));

  private IEnumerable<Site> Returned(IrFunction function) => this.Sites(function).Where(site => site is { Parent: null, Statement: IrReturn, InLambda: false });

  /// <summary>What becomes of a value where it stands.</summary>
  private Use Of(IrFunction function, Site site) {
    if (site.Parent is not { } parent)
      return site.Statement switch {
        IrStore when site.Index == 0 => Use.Write,
        IrDeclare { Local: var local } => this.Through(function, local),
        IrAssign { Local: var local } => this.Through(function, local),
        IrExprStmt or IrWriteLine or IrForEachCollection => Use.Read,
        IrReturn when !site.InLambda => Use.Return,
        _ => Use.Keep | Use.WriteElsewhere
      };

    return parent.Node switch {
      IrArrayLoad => parent.Parent?.Node is IrStep ? Use.Write : Use.Read,
      IrArrayLength or IrIsNull or IrIsNone => Use.Read,
      IrConditional or IrCoalesce or IrSome or IrUnwrap => this.Of(function, parent),
      IrBind { Local: var local } => this.Through(function, local) | this.Of(function, parent),
      IrIntrinsic intrinsic => intrinsic.Op switch {
        // A memory of the value is a place of its own, which every view made of it is asked about.
        IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice when intrinsic.Type.IsMemory => site.Node.Type.IsMemory ? this.Of(function, parent) : Use.Read,
        IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret => this.Of(function, parent),
        IrIntrinsicOp.ViewLength or IrIntrinsicOp.ViewToArray or IrIntrinsicOp.ViewEqual or IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig => Use.Read,
        IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy or IrIntrinsicOp.ArrayCopy => site.Index == 0 ? Use.Read : Use.Write,
        IrIntrinsicOp.ViewFill or IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig => Use.Write,
        _ => Use.Keep | Use.WriteElsewhere
      },
      IrCall call => this.Given(function, parent, call.Function, site.Index),
      IrNew creation => this.Given(function, parent, creation.Constructor.Function, site.Index + 1),
      IrMethodCall { Kind: IrMethodCallKind.Direct } call => this.Given(function, parent, call.Method.Function, site.Index),
      _ => Use.Keep | Use.WriteElsewhere
    };
  }

  /// <summary>What becomes of an argument: what the function does with its parameter, at the call, and what the caller does with it where the function gives it back.</summary>
  private Use Given(IrFunction function, Site call, string callee, int index) {
    if (!this._functions.TryGetValue(callee, out var called) || Suspends(called) || index >= called.Parameters.Count)
      return Use.Keep | Use.WriteElsewhere;

    var use = this.Through(called, called.Parameters[index]);
    if (use.HasFlag(Use.WriteElsewhere))
      use = use & ~Use.WriteElsewhere | Use.Write;
    return use.HasFlag(Use.Return) ? use & ~Use.Return | this.Of(function, call) : use;
  }

  /// <summary>What becomes of a value a variable is given: of every use of the variable, whatever else it holds.</summary>
  private Use Through(IrFunction function, IrLocal local) {
    if (!this._through.TryGetValue(function.Name, out var uses))
      this._through[function.Name] = uses = new(ReferenceEqualityComparer.Instance);
    if (uses.TryGetValue(local, out var known))
      return known;

    // What a variable is given of its own value, or a function of its own parameter, is not followed: held until all is seen.
    uses[local] = Use.Keep | Use.WriteElsewhere;
    var use = Use.Read;
    foreach (var site in this.Sites(function).Where(site => Names(site, local)))
      use |= site.InLambda ? Use.Keep | Use.WriteElsewhere : this.Of(function, site);
    return uses[local] = use.HasFlag(Use.Write) ? use & ~Use.Write | Use.WriteElsewhere : use;
  }

  /// <summary>Every expression of a function with what holds it, in the order of the statements.</summary>
  private List<Site> Sites(IrFunction function) {
    if (this._sites.TryGetValue(function.Name, out var known))
      return known;

    var sites = this._sites[function.Name] = [];
    var declared = this._declared[function.Name] = [];
    var position = 0;
    Block(function.Body, [], null, false);
    return sites;

    // The statements of a block inside an expression count as the statement that evaluates it.
    void Block(IrBlock block, IReadOnlyList<Loop> loops, int? held, bool inLambda) {
      foreach (var statement in block.Statements) {
        var at = held ?? position++;
        Loop? loop = statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence ? new(at) : null;
        IReadOnlyList<Loop> around = loop is null ? loops : [.. loops, loop];
        if (statement is IrDeclare { Local: var local })
          declared.Add((local, loops));
        var expressions = IrTree.Expressions(statement);
        for (var index = 0; index < expressions.Count; ++index)
          Expression(expressions[index], null, statement, index, at, around, inLambda);
        foreach (var inner in statement is IrBlock nested ? [nested] : IrTree.Blocks(statement))
          Block(inner, around, held, inLambda);
        if (loop is not null)
          loop.Last = Math.Max(at, position - 1);
      }
    }

    void Expression(IrExpr expression, Site? parent, IrStmt statement, int index, int at, IReadOnlyList<Loop> loops, bool inLambda) {
      var site = new Site(expression, parent, statement, index, at, loops, inLambda);
      sites.Add(site);
      if (expression is IrLambda lambda)
        Block(lambda.Body, loops, at, true);
      else if (expression is IrBlockValue value)
        Block(value.Body, loops, at, inLambda);
      var operands = IrTree.Operands(expression);
      for (var position = 0; position < operands.Count; ++position)
        Expression(operands[position], site, statement, position, at, loops, inLambda);
    }
  }

}
