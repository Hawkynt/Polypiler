using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Whether a variable of a nullable type surely holds a value where a name reads it (#4639): the flow of control from its
/// declaration to the read, over the syntax alone. A test for <c>null</c>, a jump out of the branch where it is <c>null</c>,
/// <c>!!</c>, <c>requireNotNull</c> and its kin and the assignment of a value prove it, as kotlinc's smart casts do; whatever
/// this does not know proves nothing, so an answer of <see langword="false"/> keeps the <c>null</c> and is never wrong.
/// </summary>
/// <param name="root">The program.</param>
/// <param name="declares">Whether the program declares a function of a name, which then is not the library's.</param>
/// <param name="gives">Whether a call gives a value that is never <c>null</c>.</param>
internal sealed class KotlinPresence(KNode root, Func<string, bool> declares, Func<KCall, bool> gives) {

  /// <summary>What is known of the variable at a place: that no way leads there, nothing, or that it holds a value.</summary>
  private enum Fact {
    Unreached,
    Unknown,
    Present
  }

  /// <summary>A loop a jump leaves or goes on with, and what the jumps to it knew.</summary>
  private sealed class Loop(string? label) {
    public string? Label { get; } = label;
    public Fact Left { get; set; } = Fact.Unreached;
    public Fact Next { get; set; } = Fact.Unreached;
  }

  /// <summary>The functions of the library that run their lambda where they stand, and not later.</summary>
  private static readonly HashSet<string> _inPlace = new(StringComparer.Ordinal) {
    "let", "also", "run", "apply", "with", "takeIf", "takeUnless", "use", "synchronized", "repeat", "buildString", "buildList", "buildSet", "buildMap", "runCatching",
    "forEach", "forEachIndexed", "map", "mapIndexed", "mapNotNull", "mapValues", "mapKeys", "filter", "filterNot", "filterIndexed", "filterKeys", "filterValues", "any", "all", "none",
    "count", "sumOf", "first", "last", "firstOrNull", "lastOrNull", "find", "indexOfFirst", "indexOfLast", "maxOf", "minOf", "maxOfOrNull", "minOfOrNull", "maxByOrNull", "minByOrNull",
    "maxBy", "minBy", "fold", "flatMap", "associate", "associateWith", "associateBy", "groupBy", "joinToString", "sortedBy", "sortedByDescending", "firstNotNullOfOrNull", "getOrElse",
    "getOrPut", "ifEmpty"
  };

  /// <summary>Those of them whose lambda may have a receiver, whose members come before a property around the lambda.</summary>
  private static readonly HashSet<string> _withReceiver = new(StringComparer.Ordinal) { "run", "apply", "with", "buildString", "buildList", "buildSet", "buildMap" };

  /// <summary>The functions of a text that give a text.</summary>
  private static readonly HashSet<string> _texts = new(StringComparer.Ordinal) { "toString", "trim", "lowercase", "uppercase", "substring", "replace", "joinToString" };

  /// <summary>The types of the library whose values are never <c>null</c>; a type parameter or another name may stand for a nullable one.</summary>
  private static readonly HashSet<string> _values = new(StringComparer.Ordinal) {
    "String", "Int", "Long", "Short", "Byte", "Double", "Float", "Boolean", "Char", "List", "MutableList", "Set", "MutableSet", "Map", "MutableMap"
  };

  /// <summary>The names of types that may stand for a nullable one, of which a test or a cast proves nothing: type parameters and aliases.</summary>
  private readonly HashSet<string> _open = [.. KotlinPresence.Below(root).SelectMany(node => node switch {
    KFunction function => function.TypeParameters,
    KClass type => type.TypeParameters,
    KTypeAlias alias => [alias.Name],
    _ => []
  })];

  private readonly Dictionary<KNode, KNode> _parents = Parents(root);
  private readonly HashSet<KNode> _asked = new(ReferenceEqualityComparer.Instance);

  private static IEnumerable<KNode> Below(KNode node) => Parts(node).SelectMany(part => Below(part).Prepend(part));

  private static Dictionary<KNode, KNode> Parents(KNode root) {
    var parents = new Dictionary<KNode, KNode>(ReferenceEqualityComparer.Instance);
    var pending = new Stack<KNode>([root]);
    while (pending.TryPop(out var parent))
      foreach (var child in Parts(parent)) {
        // A node the lowerer's rewriting placed twice has no one place.
        if (!parents.TryAdd(child, parent))
          parents[child] = child;
        else
          pending.Push(child);
      }

    return parents;
  }

  /// <summary>The children of a node, those of a class and an object among them, which the walker leaves out.</summary>
  private static IEnumerable<KNode> Parts(KNode node) => node switch {
    KClass type => [.. (type.Constructor ?? []).Select(parameter => parameter.Default).OfType<KNode>(), .. type.Supertypes.SelectMany(super => super.Arguments ?? []),
      .. type.Entries.SelectMany(entry => entry.Arguments), .. type.Members],
    KObject single => [.. single.Supertypes.SelectMany(super => super.Arguments ?? []), .. single.Members],
    _ => KotlinAstWalker.Children(node)
  };

  /// <summary>Whether the variable or the property a read names surely holds a value there.</summary>
  /// <param name="read">The read: a name, or members of one, <c>a.b</c>.</param>
  /// <param name="isLocal">Whether the name is a local variable or a parameter, and not a property or <c>this</c>.</param>
  /// <param name="cast">Whether the read has to be of the type without <c>null</c> for kotlinc too, which the initializer of a variable declared <c>T?</c> does not make it (#4853).</param>
  /// <returns>Whether it does.</returns>
  public bool Holds(KExpression read, bool isLocal, bool cast = false) {
    if (PathOf(read) is not { } path || !this._parents.ContainsKey(read) || !this._asked.Add(read))
      return false;

    try {
      var (region, start, binder) = this.Region(read, path[0]);
      if (region is null || isLocal != binder is not null)
        return false;

      var walk = new Walk(this, read, path, isLocal, cast);
      return !walk.IsUnstable(region, start) && walk.Proves(region, start, binder);
    } finally {
      this._asked.Remove(read);
    }
  }

  /// <summary>The names of a read, <c>a</c> or <c>a.b.c</c>; <see langword="null"/> for any other expression.</summary>
  private static IReadOnlyList<string>? PathOf(KExpression read) => read switch {
    KName name => [name.Name],
    KMember { Safe: false } member when PathOf(member.Receiver) is { } rest => [.. rest, member.Name],
    _ => null
  };

  /// <summary>
  /// The part of the program a name is seen in: the statements of a block from its declaration on, or the whole of what
  /// declares it; for a name no local declaration has, the function, the initializer or the accessor around the read.
  /// </summary>
  private (KNode? Region, int Start, KNode? Binder) Region(KNode read, string name) {
    var child = read;
    while (this._parents.TryGetValue(child, out var node)) {
      if (ReferenceEquals(node, child))
        return default;

      if (StatementsOf(node) is { } statements) {
        var at = IndexOf(statements, child);
        for (var index = at - 1; index >= 0; --index)
          if (Declares(statements[index], name))
            return (node, index, statements[index]);
      }

      if (Binds(node, child, name))
        return (node, 0, node);

      // A member or a declaration of the file: what stands further out is another function.
      if (child is KDeclaration && node is KFile or KClass or KObject or KObjectExpression)
        return (child, 0, null);

      child = node;
    }

    return default;
  }

  private static IReadOnlyList<KStatement>? StatementsOf(KNode node) => node switch { KBlock block => block.Statements, KLambda lambda => lambda.Body, _ => null };

  private static int IndexOf(IReadOnlyList<KStatement> statements, KNode child) => statements.TakeWhile(statement => !ReferenceEquals(statement, child)).Count();

  /// <summary>Whether a statement declares a variable of a name, which the statements after it see.</summary>
  private static bool Declares(KStatement statement, string name) => statement switch {
    KVariable variable => variable.Name == name,
    KDestructuring destructuring => destructuring.Names.Contains(name),
    _ => false
  };

  /// <summary>Whether a loop declares a variable of a name, its own or one it takes its element apart into.</summary>
  private static bool Names(KFor loop, string name) => loop.Variable == name || loop.Names.Contains(name);

  /// <summary>Whether a node declares a variable of a name that the part of it a child is sees.</summary>
  private static bool Binds(KNode node, KNode child, string name) => node switch {
    KLambda lambda => lambda.Parameters.Count == 0 ? name == "it" : lambda.Parameters.Any(parameter => parameter.Name == name),
    KFor loop => Names(loop, name) && ReferenceEquals(loop.Body, child),
    KCatch clause => clause.Name == name,
    KWhen { Subject: KWhenVariable subject } => subject.Name == name && !ReferenceEquals(subject, child),
    KFunction function => function.Parameters.Any(parameter => parameter.Name == name),
    KClass type => child is not KFunction && (type.Constructor ?? []).Any(parameter => parameter.Binding is null && parameter.Name == name),
    _ => false
  };

  /// <summary>One question answered: the walk from the declaration of a variable to a read of it.</summary>
  private sealed class Walk(KotlinPresence program, KExpression read, IReadOnlyList<string> path, bool isLocal, bool cast) {

    private readonly List<Loop> _loops = [];

    /// <summary>What every way to the read knew.</summary>
    private Fact _seen = Fact.Unreached;

    /// <summary>How many declarations of the same name are in force, whose variable is another one.</summary>
    private int _hidden;

    /// <summary>Whether the variable is assigned after its declaration, apart from the one value a <c>val</c> gets later.</summary>
    private bool _changes;

    /// <summary>Whether the variable is assigned in a lambda or a function in its scope, which may run at any time.</summary>
    public bool IsUnstable(KNode region, int start) {
      var nodes = StatementsOf(region) is { } statements ? statements.Skip(start).Cast<KNode>() : Parts(region);
      this._changes = !(StatementsOf(region) is { } from && from[start] is KVariable { Mutable: false }) && nodes.Any(node => this.Assigns(node, false));
      return nodes.Any(node => this.Assigns(node, true));
    }

    /// <summary>Whether a node assigns the variable, or what it is a member of: anywhere, or in a lambda or a function alone.</summary>
    private bool Assigns(KNode node, bool later) => node switch {
      KAssignment { Target: var target } when !later && PathOf(target) is { } assigned && assigned.Count <= path.Count && assigned.SequenceEqual(path.Take(assigned.Count)) => true,
      KLambda or KFunction or KObjectExpression or KClass => Parts(node).Any(part => this.Assigns(part, false)),
      _ => Parts(node).Any(part => this.Assigns(part, later))
    };

    public bool Proves(KNode region, int start, KNode? binder) {
      switch (region) {
        case KBlock or KLambda when binder is KVariable variable: {
          if (variable.Delegate is not null)
            return false;

          var statements = StatementsOf(region)!;
          // What the initializer evaluates comes before the variable; only whether it is a value counts.
          var fact = path.Count == 1 && !(cast && variable.Type is not null) && variable.Initializer is { } value && this.Gives(value, Fact.Unknown) ? Fact.Present : Fact.Unknown;
          this.Statements(statements, start + 1, fact);
          break;
        }
        case KBlock or KLambda when !ReferenceEquals(binder, region):
          this.Statements(StatementsOf(region)!, start + 1, Fact.Unknown);
          break;
        case KLambda lambda:
          this.Statements(lambda.Body, 0, Fact.Unknown);
          break;
        case KFor loop:
          this.Visit(loop.Body, Fact.Unknown);
          break;
        case KWhen choice:
          this.When(choice, Fact.Unknown, subjectSeen: true);
          break;
        default:
          foreach (var part in Parts(region))
            this.Visit(part, Fact.Unknown);

          break;
      }

      return this._seen == Fact.Present;
    }

    private static Fact Join(Fact left, Fact right)
      => left == Fact.Unreached ? right : right == Fact.Unreached ? left : left == right ? left : Fact.Unknown;

    /// <summary>Whether an expression is a read of the variable.</summary>
    private bool IsIt(KExpression expression) => this._hidden == 0 && PathOf(expression) is { } other && other.SequenceEqual(path);

    /// <summary>Whether an expression is the variable or safe calls of it alone, <c>x?.a?.f()</c>, which is <c>null</c> where the variable is.</summary>
    private bool IsNullWithIt(KExpression expression) => this.IsIt(expression) || expression switch {
      KMember { Safe: true } member => this.IsNullWithIt(member.Receiver),
      KCall { Callee: KMember { Safe: true } member } => this.IsNullWithIt(member.Receiver),
      _ => false
    };

    /// <summary>Runs a step where a declaration of the same name is in force.</summary>
    private Fact Hidden(bool hides, Func<Fact> step) {
      if (!hides)
        return step();

      ++this._hidden;
      try {
        return step();
      } finally {
        --this._hidden;
      }
    }

    private Fact Statements(IReadOnlyList<KStatement> statements, int start, Fact fact) {
      for (var index = start; index < statements.Count; ++index) {
        fact = this.Visit(statements[index], fact);
        if (Declares(statements[index], path[0]))
          return this.Hidden(true, () => this.Statements(statements, index + 1, fact));
      }

      return fact;
    }

    /// <summary>What is known after a node, from what is known before it.</summary>
    private Fact Visit(KNode node, Fact fact) {
      if (ReferenceEquals(node, read))
        this._seen = Join(this._seen, fact);

      switch (node) {
        case KBlock block:
          return this.Statements(block.Statements, 0, fact);
        case KLambda lambda:
          this.Later(lambda, fact, this._changes, lambda.Parameters.Count == 0 ? path[0] == "it" : lambda.Parameters.Any(parameter => parameter.Name == path[0]));
          return fact;
        case KFunction function:
          this.Later(function, fact, this._changes, function.Parameters.Any(parameter => parameter.Name == path[0]));
          return fact;
        case KObjectExpression or KClass:
          this.Later(node, isLocal ? fact : Fact.Unknown, this._changes, false);
          return fact;
        case KReturn or KThrowExpression:
          this.InTurn(Parts(node), fact);
          return Fact.Unreached;
        case KBreak { Label: var label }:
          if (this.Target(label) is { } left)
            left.Left = Join(left.Left, fact);

          return Fact.Unreached;
        case KContinue { Label: var label }:
          if (this.Target(label) is { } next)
            next.Next = Join(next.Next, fact);

          return Fact.Unreached;
        case KAssignment assignment:
          return this.Assigned(assignment, fact);
        case KIf conditional: {
          var (holds, fails) = this.Test(conditional.Condition, fact);
          return Join(this.Visit(conditional.Then, holds), conditional.Else is { } otherwise ? this.Visit(otherwise, fails) : fails);
        }
        case KWhen choice:
          return this.When(choice, fact, subjectSeen: false);
        case KTry attempt:
          return this.Try(attempt, fact);
        case KWhile loop:
          return this.Looped(loop.Label, fact, entry => {
            var (holds, fails) = this.Test(loop.Condition, entry);
            return (this.Visit(loop.Body, holds), fails);
          });
        case KDoWhile loop:
          return this.Looped(loop.Label, fact, entry => {
            var after = Join(this.Visit(loop.Body, entry), this._loops[^1].Next);
            // The condition sees what the body declares.
            var hides = loop.Body is KBlock block && block.Statements.Any(statement => Declares(statement, path[0]));
            var (holds, fails) = hides ? (after, after) : this.Test(loop.Condition, after);
            return (holds, fails);
          });
        case KFor loop: {
          var ranged = this.Visit(loop.Range, fact);
          return this.Looped(loop.Label, ranged, entry => (this.Hidden(Names(loop, path[0]), () => this.Visit(loop.Body, entry)), entry));
        }
        case KBinary or KPrefix { Operator: "!" } or KIs or KPostfix { Operator: "!!" } or KAs or KCall: {
          var (holds, fails) = this.Test((KExpression)node, fact);
          return Join(holds, fails);
        }
        default:
          return this.InTurn(Parts(node), fact);
      }
    }

    private Fact InTurn(IEnumerable<KNode> nodes, Fact fact) => nodes.Aggregate(fact, (known, node) => this.Visit(node, known));

    /// <summary>The body of a lambda, a function or an object: what it runs later than it stands sees a variable that changes as it is then.</summary>
    private void Later(KNode node, Fact fact, bool changes, bool hides) => this.Hidden(hides, () => {
      // Its own loops are no target of a jump further in, and a function's jumps are none of the loops around it.
      var entry = changes && fact == Fact.Present ? Fact.Unknown : fact;
      return StatementsOf(node) is { } statements ? this.Statements(statements, 0, entry) : this.InTurn(Parts(node), entry);
    });

    private Loop? Target(string? label) => this._loops.LastOrDefault(loop => label is null || loop.Label == label);

    private Fact Assigned(KAssignment assignment, Fact fact) {
      if (!this.IsIt(assignment.Target)) {
        var known = this.InTurn(Parts(assignment), fact);
        // Of a.b, an assignment of a makes it another one's.
        return this._hidden == 0 && PathOf(assignment.Target) is { } prefix && prefix.Count < path.Count && prefix.SequenceEqual(path.Take(prefix.Count)) && known == Fact.Present ? Fact.Unknown : known;
      }

      // a += b reads a first.
      if (assignment.Operator != "=")
        fact = this.Visit(assignment.Target, fact);

      var after = this.Visit(assignment.Value, fact);
      return after == Fact.Unreached ? after : (assignment.Operator == "=" ? this.Gives(assignment.Value, fact) : program.OperatorGivesValue(assignment.Operator[..^1])) ? Fact.Present : Fact.Unknown;
    }

    private Fact Looped(string? label, Fact fact, Func<Fact, (Fact Again, Fact Done)> pass) {
      var loop = new Loop(label);
      this._loops.Add(loop);
      try {
        // Two passes settle it: what is known at the start can only become less, once.
        var (again, done) = pass(fact);
        var entry = Join(fact, Join(again, loop.Next));
        if (entry != fact)
          (_, done) = pass(entry);

        return Join(done, loop.Left);
      } finally {
        this._loops.RemoveAt(this._loops.Count - 1);
      }
    }

    private Fact Try(KTry attempt, Fact fact) {
      // A handler runs after any part of the body, and the finally block after any part of either.
      Fact After(Fact before, params IEnumerable<KNode> nodes) => before == Fact.Present && nodes.Any(node => this.Assigns(node, false)) ? Fact.Unknown : before;
      var caught = After(fact, attempt.Body);
      var result = this.Visit(attempt.Body, fact);
      foreach (var clause in attempt.Catches)
        result = Join(result, this.Hidden(clause.Name == path[0], () => this.Visit(clause.Body, caught)));

      if (attempt.Finally is not { } last)
        return result;

      _ = this.Visit(last, After(caught, attempt.Catches));
      return this.Visit(last, result);
    }

    private Fact When(KWhen choice, Fact fact, bool subjectSeen) {
      var hides = !subjectSeen && choice.Subject is KWhenVariable declared && declared.Name == path[0];
      var subject = choice.Subject is KWhenVariable { Value: var value } ? value : choice.Subject;
      if (!subjectSeen && subject is not null)
        fact = this.Visit(subject, fact);

      // when (val x = …) tests x itself, of which the value's own variable knows nothing.
      var tests = subjectSeen && path.Count == 1 || !subjectSeen && subject is not null && this.IsNullWithIt(subject);
      return this.Hidden(hides, () => {
        var result = Fact.Unreached;
        foreach (var entry in choice.Entries) {
          var taken = entry.Conditions.Count == 0 ? fact : Fact.Unreached;
          foreach (var condition in entry.Conditions) {
            if (choice.Subject is null) {
              (var holds, fact) = this.Test(condition, fact);
              taken = Join(taken, holds);
              continue;
            }

            fact = this.Visit(condition, fact);
            taken = Join(taken, tests && fact != Fact.Unreached && (IsValue(condition) || condition is KWhenIs { Negated: false } match && program.IsValueType(match.Type)) ? Fact.Present : fact);
            if (tests && fact != Fact.Unreached && (condition is KNull || condition is KWhenIs { Negated: true } other && program.IsValueType(other.Type)))
              fact = Fact.Present;
          }

          result = Join(result, this.Visit(entry.Body, taken));
          if (entry.Conditions.Count == 0)
            fact = Fact.Unreached;
        }

        return Join(result, fact);
      });
    }

    /// <summary>What is known where an expression is true and where it is false; the same of one that is no condition.</summary>
    private (Fact Holds, Fact Fails) Test(KExpression condition, Fact fact) {
      switch (condition) {
        case KBoolean constant:
          return constant.Value ? (fact, Fact.Unreached) : (Fact.Unreached, fact);
        case KPrefix { Operator: "!" } not: {
          var (holds, fails) = this.Test(not.Operand, fact);
          return (fails, holds);
        }
        case KBinary { Operator: "&&" } both: {
          var (holds, fails) = this.Test(both.Left, fact);
          var right = this.Test(both.Right, holds);
          return (right.Holds, Join(fails, right.Fails));
        }
        case KBinary { Operator: "||" } either: {
          var (holds, fails) = this.Test(either.Left, fact);
          var right = this.Test(either.Right, fails);
          return (Join(holds, right.Holds), right.Fails);
        }
        case KBinary { Operator: "==" or "!=" or "===" or "!==" } equality: {
          var after = this.InTurn([equality.Left, equality.Right], fact);
          var other = this.IsNullWithIt(equality.Left) ? equality.Right : this.IsNullWithIt(equality.Right) ? equality.Left : null;
          if (after == Fact.Unreached || other is null)
            return (after, after);

          var (same, different) = other is KNull ? (after, Fact.Present) : IsValue(other) ? (Fact.Present, after) : (after, after);
          return equality.Operator[0] == '=' ? (same, different) : (different, same);
        }
        case KBinary { Operator: "?:" } elvis: {
          var left = this.Visit(elvis.Left, fact);
          // The right runs where the left is null, which says nothing where it is not the variable itself.
          var right = this.Visit(elvis.Right, left);
          var held = left != Fact.Unreached && this.IsNullWithIt(elvis.Left) ? Fact.Present : left;
          var joined = Join(held, right);
          return (joined, joined);
        }
        case KIs { Value: var tested } test when program.IsValueType(test.Type): {
          var after = this.Visit(tested, fact);
          if (after == Fact.Unreached || !this.IsNullWithIt(tested))
            return (after, after);

          return test.Negated ? (after, Fact.Present) : (Fact.Present, after);
        }
        case KPostfix { Operator: "!!", Operand: var operand }:
          return this.Proven(operand, this.Visit(operand, fact));
        case KAs { Safe: false, Value: var cast, Type: var type } when program.IsValueType(type):
          return this.Proven(cast, this.Visit(cast, fact));
        case KCall call:
          return this.Called(call, fact);
        default:
          fact = condition is KBinary or KIs or KPostfix or KAs or KPrefix ? this.InTurn(Parts(condition), fact) : this.Visit(condition, fact);
          return (fact, fact);
      }
    }

    /// <summary>What is known after an expression that goes on only where an operand is a value.</summary>
    private (Fact Holds, Fact Fails) Proven(KExpression operand, Fact after) {
      after = after != Fact.Unreached && this.IsNullWithIt(operand) ? Fact.Present : after;
      return (after, after);
    }

    private (Fact Holds, Fact Fails) Called(KCall call, Fact fact) {
      var name = call.Callee switch { KName called => called.Name, KMember called => called.Name, _ => "" };
      var library = !program.DeclaresFunction(name);
      switch (call) {
        case { Callee: KName { Name: "requireNotNull" or "checkNotNull" }, Arguments: [var value] } when library: {
          var after = this.Visit(value, fact);
          this.Message(call, after);
          return this.Proven(value, after);
        }
        case { Callee: KName { Name: "require" or "check" }, Arguments: [var condition] } when library: {
          var (holds, fails) = this.Test(condition, fact);
          this.Message(call, fails);
          return (holds, holds);
        }
        case { Callee: KName { Name: "error" or "TODO" } } when library:
          this.InTurn(Parts(call), fact);
          return (Fact.Unreached, Fact.Unreached);
        case { Callee: KMember { Name: "isNullOrEmpty" or "isNullOrBlank", Safe: false } member, Arguments.Count: 0 } when library: {
          var after = this.Visit(member.Receiver, fact);
          return (after, after != Fact.Unreached && this.IsNullWithIt(member.Receiver) ? Fact.Present : after);
        }
      }

      var (known, after2) = (fact, fact);
      if (call.Callee is KMember callee) {
        known = after2 = this.Visit(callee.Receiver, fact);
        // The arguments of a safe call are evaluated only where its receiver is a value.
        if (callee.Safe && known != Fact.Unreached && this.IsNullWithIt(callee.Receiver))
          known = Fact.Present;
      } else {
        known = after2 = this.Visit(call.Callee, fact);
      }

      foreach (var argument in call.Arguments.Concat(call.Trailing is { } trailing ? [trailing] : Array.Empty<KExpression>()))
        known = (argument is KNamedArgument named ? named.Value : argument) is KLambda lambda ? this.LambdaOf(lambda, name, library, known) : this.Visit(argument, known);

      // The arguments of a safe call may not have run.
      var result = call.Callee is KMember { Safe: true } ? Join(after2, known) : known;
      return (result, result);
    }

    /// <summary>The lambda of a call, run in its place by a function of the library known to; what it proves stays in it.</summary>
    private Fact LambdaOf(KLambda lambda, string function, bool library, Fact fact) {
      var inPlace = library && _inPlace.Contains(function);
      // A property around a lambda with a receiver may be another one's in it.
      var entry = !isLocal && (!inPlace || _withReceiver.Contains(function)) && fact == Fact.Present ? Fact.Unknown : fact;
      this.Later(lambda, entry, this._changes && !inPlace, lambda.Parameters.Count == 0 ? path[0] == "it" : lambda.Parameters.Any(parameter => parameter.Name == path[0]));
      return fact;
    }

    private void Message(KCall call, Fact fact) {
      if (call.Trailing is { } message)
        this.Statements(message.Body, 0, fact);
    }

    /// <summary>Whether an expression is a constant that is a value.</summary>
    private static bool IsValue(KExpression expression) => expression is KString or KTemplate or KInteger or KFloat or KChar or KBoolean;

    /// <summary>Whether an expression surely gives a value where it is evaluated.</summary>
    private bool Gives(KNode? value, Fact fact) => value switch {
      KExpression it when this.IsIt(it) => fact == Fact.Present,
      KName name => program.HoldsLocal(name),
      KExpression constant when IsValue(constant) => true,
      KExpressionStatement statement => this.Gives(statement.Expression, fact),
      KBlock { Statements: [var only] } => this.Gives(only, fact),
      KReturn or KBreak or KContinue or KThrowExpression or KJumpExpression => true,
      KPostfix { Operator: "!!" } or KObjectExpression or KLambda => true,
      KBinary { Operator: "?:", Right: var right } => this.Gives(right, fact),
      KBinary { Operator: "+", Left: KString or KTemplate } => true,
      KBinary { Operator: "&&" or "||" or "==" or "!=" or "===" or "!==" } => true,
      KBinary { Operator: not "?:" and var op } => program.OperatorGivesValue(op),
      KIf { Else: { } otherwise } conditional => this.Gives(conditional.Then, Fact.Unknown) && this.Gives(otherwise, Fact.Unknown),
      KWhen choice => choice.Entries.All(entry => this.Gives(entry.Body, Fact.Unknown)),
      KCall { Callee: KName { Name: "requireNotNull" or "checkNotNull" or "error" or "TODO" } called } when !program.DeclaresFunction(called.Name) => true,
      KCall { Callee: KMember { Safe: false } member } when _texts.Contains(member.Name) && !program.DeclaresFunction(member.Name) => true,
      KCall call => program.GivesValue(call),
      _ => false
    };

  }

  /// <summary>Whether no value of a type is <c>null</c>.</summary>
  private bool IsValueType(KTypeRef type) => !type.Nullable && !this._open.Contains(type.Name);

  private bool DeclaresFunction(string name) => declares(name);

  private bool GivesValue(KCall call) => gives(call);

  /// <summary>Whether a binary operator gives a value that is never <c>null</c>: the library's do, one of the program by its declared result (#4853).</summary>
  private bool OperatorGivesValue(string op) => KotlinLowerer.FunctionOf(op) is { } name
    && Below(root).OfType<KFunction>().Where(function => function.Name == name).All(function => function.Result is { } result && this.IsValueType(result));

  /// <summary>Whether a local variable that is not the one asked for surely holds a value: <c>val z = x</c> after a test of <c>x</c>.</summary>
  private bool HoldsLocal(KName name) => this.Region(name, name.Name).Binder switch {
    KFunction function => function.Parameters.First(parameter => parameter.Name == name.Name).Type is { Nullable: false } type && _values.Contains(type.Name),
    KVariable { Type: { Nullable: false } type } => _values.Contains(type.Name),
    _ => this.Holds(name, true)
  };

}
