using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The parts of the variables of any size that have nothing to do with each other: <c>let x = state[0]; x = (x + k) &amp; M; x ^= x &gt;&gt; 17n</c>
/// has a value from outside at first and words from there on, so what is known of the variable is known of neither. A part, a
/// web after Chaitin (SIGPLAN 1982), is all writes that reach one read, and all those that reach another one of theirs. Every
/// part is a variable of its own while <see cref="CppWordFacts"/> looks for words, and <see cref="Join"/> puts those of one
/// variable that are held alike together again; no two of them are ever needed at once.
/// </summary>
internal sealed class CppWordWebs {

  /// <summary>The writes that may have given each variable its value; a point nothing reaches has no state.</summary>
  private sealed class State(Dictionary<IrLocal, HashSet<int>> writes) {

    public State() : this([]) { }

    public IReadOnlyDictionary<IrLocal, HashSet<int>> Writes => writes;

    public State With(IrLocal local, int write) => new(new(writes) { [local] = [write] });

    public static State? Join(State? one, State? other) {
      if (one is null || other is null || ReferenceEquals(one, other))
        return one ?? other;

      var joined = new Dictionary<IrLocal, HashSet<int>>(one.Writes);
      foreach (var (local, reaching) in other.Writes)
        joined[local] = joined.TryGetValue(local, out var before) ? before.IsSupersetOf(reaching) ? before : [.. before, .. reaching] : reaching;
      return new(joined);
    }

    public bool Covers(State? other) => other is null || other.Writes.All(pair => writes.TryGetValue(pair.Key, out var here) && here.IsSupersetOf(pair.Value));

  }

  /// <summary>The variable each part is of, for all functions.</summary>
  private readonly Dictionary<IrLocal, IrLocal> _whole = new(ReferenceEqualityComparer.Instance);

  /// <summary>The variables of the function that are looked at.</summary>
  private HashSet<IrLocal> _candidates = [];

  /// <summary>The number of the write a statement is.</summary>
  private readonly Dictionary<IrStmt, int> _numbers = new(ReferenceEqualityComparer.Instance);

  /// <summary>The write each one is joined to, itself for the first of a part.</summary>
  private readonly List<int> _joined = [];

  /// <summary>A write that reaches the reads of a variable in the expressions of a statement.</summary>
  private readonly Dictionary<IrStmt, Dictionary<IrLocal, int>> _reads = new(ReferenceEqualityComparer.Instance);

  /// <summary>The writes in front of a write of the same variable.</summary>
  private readonly Dictionary<int, int> _before = [];

  /// <summary>Where <c>break</c> and <c>continue</c> of the loop around lead.</summary>
  private State? _broken;

  private State? _continued;

  /// <summary>A function with a variable for each part.</summary>
  /// <param name="function">The function.</param>
  public IrFunction Split(IrFunction function) {
    this._candidates = Candidates(function);
    if (this._candidates.Count == 0)
      return function;

    this._numbers.Clear();
    this._joined.Clear();
    this._reads.Clear();
    this._before.Clear();
    this.Run(function.Body, new());
    // What nobody reads stays with what the variable held, so that it is no variable of its own.
    var read = this._reads.Values.SelectMany(reads => reads.Values).Select(this.Part).ToHashSet();
    foreach (var (write, before) in this._before)
      if (!read.Contains(this.Part(write)))
        this.Unite(write, before);
    // Nor is what a declaration gives that is written over.
    foreach (var writes in this._numbers.GroupBy(pair => Written(pair.Key)!, pair => pair).Select(writes => writes.ToList()))
      if (writes.Find(pair => pair.Key is IrDeclare) is { Key: not null, Value: var first } && !read.Contains(this.Part(first)) && writes.Find(pair => read.Contains(this.Part(pair.Value))) is { Key: not null, Value: var used })
        this.Unite(first, used);

    var names = function.Parameters.Concat(function.Locals).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
    var parts = new Dictionary<int, IrLocal>();
    var added = new Dictionary<IrLocal, List<IrLocal>>();
    // The part its declaration begins keeps the variable; a statement stands in front of those inside of it.
    foreach (var statement in IrBodies.Statements(function.Body).Where(this._numbers.ContainsKey).OrderBy(statement => statement is not IrDeclare)) {
      var (part, local) = (this.Part(this._numbers[statement]), Written(statement)!);
      if (parts.ContainsKey(part))
        continue;

      if (statement is IrDeclare) {
        parts[part] = local;
        continue;
      }

      var own = new IrLocal(Enumerable.Range(2, names.Count + 1).Select(number => $"{local.Name}_{number}").First(names.Add), local.Type);
      parts[part] = own;
      this._whole[own] = local;
      if (!added.TryGetValue(local, out var others))
        added[local] = others = [];
      others.Add(own);
    }

    return added.Count == 0 ? function : new Renaming(this, parts, added).Rename(function);
  }

  /// <summary>Puts the parts of a variable that have one type together again.</summary>
  /// <param name="locals">The variables the function had while its words were looked for.</param>
  /// <param name="words">The words by the variables they were.</param>
  /// <param name="function">The function, its words found.</param>
  /// <returns>The function with one variable for each type.</returns>
  public IrFunction Join(IReadOnlyList<IrLocal> locals, IReadOnlyDictionary<IrLocal, IrLocal> words, IrFunction function) {
    var own = locals.Where(this._whole.ContainsKey).ToList();
    if (own.Count == 0)
      return function;

    IrLocal Held(IrLocal local) => words.GetValueOrDefault(local, local);
    // The variable itself is asked first, so that its name stays where it can.
    var names = new Dictionary<IrLocal, IrLocal>();
    foreach (var parts in own.GroupBy(local => this._whole[local]))
      foreach (var alike in parts.Prepend(parts.Key).Select(Held).GroupBy(local => local.Type))
        foreach (var part in alike.Skip(1))
          names[part] = alike.First();
    function = names.Count == 0 ? function : new Joining(names).Rename(function);
    return function with { Body = own.Select(part => this._whole[part]).Distinct().Concat(own).Select(Held).Where(part => !names.ContainsKey(part)).Aggregate(function.Body, Declared) };
  }

  /// <summary>
  /// The words a function gains nothing by: those of a variable that is one of any size elsewhere, where every read makes such
  /// a number of the word again.
  /// </summary>
  /// <param name="locals">The variables the function had while its words were looked for.</param>
  /// <param name="words">The words by the variables they were.</param>
  /// <param name="function">The function, its words found.</param>
  public IReadOnlyList<IrLocal> Idle(IReadOnlyList<IrLocal> locals, IReadOnlyDictionary<IrLocal, IrLocal> words, IrFunction function) {
    var mixed = locals.Where(this._whole.ContainsKey).GroupBy(local => this._whole[local]).Select(parts => parts.Prepend(parts.Key).ToList()).Where(parts => !parts.TrueForAll(words.ContainsKey)).ToList();
    if (mixed.Count == 0)
      return [];

    var nodes = IrTree.Nodes(function.Body).ToList();
    var widened = nodes.OfType<IrConvert>().Where(conversion => conversion.Type.IsBigInt).Select(conversion => conversion.Operand).OfType<IrLocalRef>().ToHashSet<IrLocalRef>(ReferenceEqualityComparer.Instance);
    var used = nodes.OfType<IrLocalRef>().Where(read => !widened.Contains(read)).Select(read => read.Local).ToHashSet();
    return [.. mixed.Where(parts => !parts.Exists(part => words.TryGetValue(part, out var word) && used.Contains(word))).SelectMany(parts => parts.Where(words.ContainsKey))];
  }

  /// <summary>The statements with a variable that is declared empty declared where it is first written, in the innermost block that has all of it.</summary>
  private static IrBlock Declared(IrBlock block, IrLocal local) {
    var statements = block.Statements.ToList();
    var at = statements.FindIndex(statement => statement is IrDeclare { Initializer: null } declaration && declaration.Local == local);
    if (at < 0)
      return new([.. statements.Select(statement => With(statement, [.. IrTree.Blocks(statement).Select(inner => Declared(inner, local))]))]) { Origins = block.Origins };

    var rest = new IrBlock([.. statements.Skip(at + 1)]);
    return Begun(rest, local) is { } begun ? new([.. statements.Take(at), .. begun.Statements]) { Origins = block.Origins } : block;
  }

  /// <summary>The statements with the declaration of a variable in place of its first write; <see langword="null"/> where that is not in front of all else that names it.</summary>
  private static IrBlock? Begun(IrBlock block, IrLocal local) {
    var statements = block.Statements.ToList();
    var naming = statements.FindAll(statement => Named(new([statement])).Contains(local));
    if (naming.Count == 0)
      return null;

    var at = statements.IndexOf(naming[0]);
    if (naming[0] is IrAssign { Local: var written } assignment && written == local && !Reads(assignment, local)) {
      statements[at] = new IrDeclare(local, assignment.Value) { Origins = assignment.Origins };
      return new(statements) { Origins = block.Origins };
    }

    var blocks = IrTree.Blocks(naming[0]).ToList();
    var inside = blocks.FindIndex(inner => Named(inner).Contains(local));
    if (naming.Count > 1 || Reads(naming[0], local) || inside < 0 || blocks.FindLastIndex(inner => Named(inner).Contains(local)) != inside || Begun(blocks[inside], local) is not { } begun)
      return null;

    blocks[inside] = begun;
    statements[at] = With(naming[0], blocks);
    return new(statements) { Origins = block.Origins };
  }

  private static IrStmt With(IrStmt statement, IReadOnlyList<IrBlock> blocks) => statement is IrBlock ? blocks[0] : IrTree.With(statement, [.. IrTree.Expressions(statement)], blocks);

  private static bool Reads(IrStmt statement, IrLocal local) => IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node is IrLocalRef read && read.Local == local);

  /// <summary>Gives the variables of a function other names.</summary>
  private abstract class Renamer : CppMapper {

    protected static IrStmt To(IrStmt statement, IrLocal local) => statement switch {
      IrDeclare declaration => declaration with { Local = local },
      IrAssign assignment => assignment with { Local = local },
      _ => statement
    };

  }

  /// <summary>Gives each part of a variable a name and declares it behind the variable.</summary>
  private sealed class Renaming(CppWordWebs webs, Dictionary<int, IrLocal> parts, Dictionary<IrLocal, List<IrLocal>> added) : Renamer {

    /// <summary>The variables the expressions of the statement read, by those they were.</summary>
    private Dictionary<IrLocal, IrLocal> _here = [];

    public IrFunction Rename(IrFunction function) => function with { Locals = [.. function.Locals, .. added.Values.SelectMany(own => own)], Body = this.Block(function.Body) };

    protected override IrBlock Block(IrBlock block) => new([.. block.Statements.SelectMany(statement => statement is IrDeclare { Local: var local } && added.TryGetValue(local, out var own)
      ? own.Select(part => (IrStmt)new IrDeclare(part, null) { Origins = statement.Origins }).Prepend(this.Statement(statement)) : [this.Statement(statement)])]) { Origins = block.Origins };

    protected override IrStmt Statement(IrStmt statement) {
      if (statement is IrBlock block)
        return this.Block(block);

      this._here = webs._reads.TryGetValue(statement, out var reads) ? reads.ToDictionary(read => read.Key, read => parts[webs.Part(read.Value)]) : [];
      IrExpr[] expressions = [.. IrTree.Expressions(statement).Select(this.Value)];
      var renamed = IrTree.With(statement, expressions, [.. IrTree.Blocks(statement).Select(this.Block)]);
      return webs._numbers.TryGetValue(statement, out var number) ? To(renamed, parts[webs.Part(number)]) : renamed;
    }

    protected override IrExpr Value(IrExpr expression) => expression is IrLocalRef { Local: var local } read && this._here.TryGetValue(local, out var part) ? read with { Local = part } : this.Inside(expression);

  }

  /// <summary>Gives the parts that are one variable again its name, which is declared once.</summary>
  private sealed class Joining(Dictionary<IrLocal, IrLocal> names) : Renamer {

    public IrFunction Rename(IrFunction function) => function with { Locals = [.. function.Locals.Where(local => !names.ContainsKey(local))], Body = this.Block(function.Body) };

    protected override IrBlock Block(IrBlock block) => new([.. block.Statements.Where(statement => statement is not IrDeclare { Local: var local } || !names.ContainsKey(local)).Select(this.Statement)]) { Origins = block.Origins };

    protected override IrStmt Statement(IrStmt statement) => base.Statement(statement) is var renamed && renamed is IrAssign { Local: var local } && names.TryGetValue(local, out var name) ? To(renamed, name) : renamed;

    protected override IrExpr Value(IrExpr expression) => expression is IrLocalRef { Local: var local } read && names.TryGetValue(local, out var name) ? read with { Local = name } : this.Inside(expression);

  }

  /// <summary>The variables that are declared once, and written and read by nothing but the statements <see cref="Run(IrStmt, State)"/> follows.</summary>
  private static HashSet<IrLocal> Candidates(IrFunction function) {
    var statements = IrBodies.Statements(function.Body).ToList();
    var candidates = statements.OfType<IrAssign>().Select(assignment => assignment.Local).Where(local => local.Type.IsBigInt).ToHashSet();
    if (candidates.Count == 0)
      return candidates;

    candidates.ExceptWith(function.Parameters);
    candidates.ExceptWith(CppWordFacts.Hidden(function));
    candidates.IntersectWith(statements.OfType<IrDeclare>().GroupBy(declaration => declaration.Local).Where(declarations => declarations.Count() == 1).Select(declarations => declarations.Key));
    foreach (var statement in statements.Where(statement => !IsFollowed(statement)))
      candidates.ExceptWith(Named(new IrBlock([statement])));
    candidates.ExceptWith(statements.OfType<IrFor>().SelectMany(loop => loop.PerIteration));
    candidates.ExceptWith(statements.OfType<IrForEachCollection>().SelectMany(loop => new[] { loop.Element, loop.Value }).OfType<IrLocal>());
    foreach (var value in IrTree.Nodes(function.Body).OfType<IrBlockValue>())
      candidates.ExceptWith(Named(value.Body));
    candidates.ExceptWith(IrTree.Nodes(function.Body).OfType<IrStep>().Select(step => step.Target).OfType<IrLocalRef>().Select(target => target.Local));
    return candidates;
  }

  private static bool IsFollowed(IrStmt statement) => statement is IrBlock or IrDeclare or IrAssign or IrStore or IrFieldStore or IrGlobalAssign or IrExprStmt or IrWriteLine or IrIf or IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrBreak or IrContinue or IrReturn or IrThrow;

  private static IEnumerable<IrLocal> Named(IrBlock block) => IrTree.Nodes(block).OfType<IrLocalRef>().Select(read => read.Local).Concat(IrBodies.Statements(block).Select(Written).OfType<IrLocal>());

  private static IrLocal? Written(IrStmt statement) => statement switch {
    IrDeclare declaration => declaration.Local,
    IrAssign assignment => assignment.Local,
    _ => null
  };

  // ---- the writes that reach a read ----

  private int Part(int write) {
    while (this._joined[write] != write)
      write = this._joined[write] = this._joined[this._joined[write]];
    return write;
  }

  private void Unite(int one, int other) => this._joined[this.Part(one)] = this.Part(other);

  /// <summary>Joins the writes that reach the variables the expressions of a statement read.</summary>
  private void Read(IrStmt statement, State state) {
    foreach (var local in IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrLocalRef>().Select(read => read.Local).Where(this._candidates.Contains))
      if (state.Writes.TryGetValue(local, out var reaching)) {
        if (!this._reads.TryGetValue(statement, out var reads))
          this._reads[statement] = reads = [];
        var first = reads.TryGetValue(local, out var before) ? before : reads[local] = reaching.First();
        foreach (var write in reaching)
          this.Unite(write, first);
      }
  }

  private State Write(IrStmt statement, IrLocal local, State state) {
    if (!this._numbers.TryGetValue(statement, out var number)) {
      this._numbers[statement] = number = this._joined.Count;
      this._joined.Add(number);
    }

    // In a loop a declaration begins anew.
    if (statement is not IrDeclare && state.Writes.TryGetValue(local, out var before))
      this._before[number] = before.First();
    return state.With(local, number);
  }

  /// <summary>Goes through a statement with the writes in front of it, and gives those behind it; none where nothing goes on there.</summary>
  private State? Run(IrStmt statement, State? state) {
    if (state is null)
      return null;

    switch (statement) {
      case IrBlock block:
        return block.Statements.Aggregate((State?)state, (before, inner) => this.Run(inner, before));
      case IrIf choice:
        this.Read(choice, state);
        return State.Join(this.Run(choice.Then, state), choice.Else is { } other ? this.Run(other, state) : state);
      case IrWhile or IrFor or IrForEachCollection or IrDoWhile:
        return this.Loop(statement, state);
      case IrBreak:
        this._broken = State.Join(this._broken, state);
        return null;
      case IrContinue:
        this._continued = State.Join(this._continued, state);
        return null;
      case IrReturn or IrThrow:
        this.Read(statement, state);
        return null;
    }

    this.Read(statement, state);
    if (Written(statement) is { } local && this._candidates.Contains(local))
      return this.Write(statement, local, state);

    if (!IsFollowed(statement)) {
      // No variable that is looked at stands in it, but it may leave the loop around.
      this._broken = State.Join(this._broken, state);
      this._continued = State.Join(this._continued, state);
    }

    return state;
  }

  private State? Loop(IrStmt loop, State state) {
    var (broken, continued) = (this._broken, this._continued);
    var body = IrTree.Blocks(loop)[0];
    this._broken = null;
    State? tested;
    for (var head = state; ;) {
      this._continued = null;
      if (loop is not IrDoWhile)
        this.Read(loop, head);
      var end = State.Join(this.Run(body, head), this._continued);
      if (loop is IrFor counted)
        end = this.Run(counted.Step, end);
      if (loop is IrDoWhile && end is not null)
        this.Read(loop, end);
      tested = loop is IrDoWhile ? end : head;
      if (head.Covers(end))
        break;

      head = State.Join(head, end)!;
    }

    var after = State.Join(tested, this._broken);
    (this._broken, this._continued) = (broken, continued);
    return after;
  }

}
