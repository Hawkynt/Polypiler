using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// The live ranges of a <c>Variant</c> local that a <c>ReDim</c> makes an array of (#1755). The
/// definitions of the local and the reads they reach form webs: two definitions are in one web where
/// one read sees either. A web whose every definition is a <c>ReDim</c> holds an array wherever it is
/// read, so it becomes a dynamic array of its own, apart from the webs that hold a scalar; a local all
/// of whose read webs are such is a dynamic array itself. Where a scalar and an array reach one read,
/// the local stays a <c>Variant</c>, which holds the array as a <c>Sequence</c>.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The module with the array webs of each procedure's <c>Variant</c> locals split off.</summary>
  private static VbaModule SplitArrays(VbaModule module) {
    // A procedure declared twice is reported where it is declared; the first stands for both here.
    var procedures = module.Declarations.OfType<VbaProcedure>().GroupBy(procedure => procedure.Name, StringComparer.OrdinalIgnoreCase)
      .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
    VbaDeclaration Split(VbaDeclaration declaration) => declaration switch {
      VbaProcedure procedure => Webs.Split(procedure, procedures),
      VbaClassDeclaration type => type with {
        Members = [.. type.Members.Select(member => Webs.Split(member, type.Members.GroupBy(each => each.ResultName, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase), procedures))]
      },
      _ => declaration
    };

    return module with { Declarations = [.. module.Declarations.Select(Split)] };
  }

  /// <summary>The webs of the <c>Variant</c> locals of one procedure that a <c>ReDim</c> resizes.</summary>
  private sealed class Webs {

    /// <summary>What a definition stores: the <c>Empty</c> a local starts with, an array a <c>ReDim</c> makes, or anything else.</summary>
    private enum Kind { Entry, Array, Other }

    /// <summary>The definitions that reach a point, by local, and whether an error there resumes with the next statement; <see langword="null"/> for a point no path reaches.</summary>
    private sealed class State(Dictionary<string, HashSet<int>> reaching, bool resume) {

      public Dictionary<string, HashSet<int>> Reaching { get; } = reaching;

      public bool Resume { get; set; } = resume;

      public State Copy() => new(this.Reaching.ToDictionary(pair => pair.Key, pair => new HashSet<int>(pair.Value), StringComparer.OrdinalIgnoreCase), this.Resume);

      public bool Covers(State other)
        => (this.Resume || !other.Resume) && other.Reaching.All(pair => this.Reaching[pair.Key].IsSupersetOf(pair.Value));

    }

    /// <summary>A procedure the analysis refuses: a jump, a label, a handler.</summary>
    private sealed class Unanalysable : Exception;

    private readonly HashSet<string> _locals;
    private readonly List<(string Local, Kind Kind)> _definitions = [];
    private readonly List<int> _parent = [];
    private readonly Dictionary<object, int> _defined = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<VbaName, int> _reads = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<(bool For, List<State> Exits)> _loops = new();
    private readonly Func<VbaExpr, int, bool> _writes;

    private Webs(HashSet<string> locals, Func<VbaExpr, int, bool> writes) {
      this._locals = locals;
      this._writes = writes;
    }

    /// <summary>
    /// A procedure with the array webs of its locals split off: each a dynamic array named after the
    /// local, or the local itself a dynamic array where every web it is read in is one.
    /// </summary>
    public static VbaProcedure Split(VbaProcedure procedure, IReadOnlyDictionary<string, VbaProcedure> members, IReadOnlyDictionary<string, VbaProcedure> procedures)
      => Split(procedure, procedures.Concat(members.Where(member => !procedures.ContainsKey(member.Key))).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase));

    /// <inheritdoc cref="Split(VbaProcedure, IReadOnlyDictionary{string, VbaProcedure}, IReadOnlyDictionary{string, VbaProcedure})"/>
    public static VbaProcedure Split(VbaProcedure procedure, IReadOnlyDictionary<string, VbaProcedure> procedures) {
      var locals = Candidates(procedure);
      if (locals.Count == 0)
        return procedure;

      // An argument a procedure of the module may assign as a whole, the procedure passed by reference.
      bool Writes(VbaExpr target, int index) => target switch {
        VbaName callee when procedures.TryGetValue(callee.Name, out var called) => index < called.Parameters.Count && Assigned(called, called.Parameters[index], procedures),
        _ => Reaches(target, procedures)
      };

      var webs = new Webs(locals, Writes);
      try {
        var entry = new State(locals.ToDictionary(local => local, local => new HashSet<int> { webs.Define(local, local, Kind.Entry) }, StringComparer.OrdinalIgnoreCase), false);
        webs.Block(procedure.Body, entry);
      } catch (Unanalysable) {
        return procedure;
      }

      return webs.Rewrite(procedure);
    }

    /// <summary>The <c>Variant</c> locals a procedure declares once and resizes with a <c>ReDim</c>, not its parameters or its result.</summary>
    private static HashSet<string> Candidates(VbaProcedure procedure) {
      var declared = Dims(procedure.Body).SelectMany(dim => dim.Variables).GroupBy(variable => variable.Name, StringComparer.OrdinalIgnoreCase)
        .Where(group => group.Count() == 1 && group.Single() is { IsDynamicArray: false, Bounds.Count: 0 } variable
          && (variable.Type is null || string.Equals(variable.Type.Name, "Variant", StringComparison.OrdinalIgnoreCase)))
        .Select(group => group.Key);
      var resized = All(procedure.Body).OfType<VbaReDim>().Where(redim => !redim.Preserve).SelectMany(redim => redim.Items).Select(item => item.Target).OfType<VbaName>().Select(name => name.Name);
      var locals = new HashSet<string>(declared.Intersect(resized, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
      locals.Remove(procedure.ResultName);
      locals.ExceptWith(procedure.Parameters.Select(parameter => parameter.Name));
      return locals;
    }

    /// <summary>
    /// Whether a procedure may assign a parameter as a whole: one passed by reference that it assigns,
    /// resizes or passes on to a procedure of the module or a member of an object.
    /// </summary>
    private static bool Assigned(VbaProcedure procedure, VbaParameter parameter, IReadOnlyDictionary<string, VbaProcedure> procedures) {
      bool Passes(VbaExpr target, IReadOnlyList<VbaExpr> arguments)
        => Reaches(target, procedures) && arguments.Any(argument => argument is VbaName named && string.Equals(named.Name, parameter.Name, StringComparison.OrdinalIgnoreCase));

      return !parameter.ByVal && (Assigns(procedure.Body, parameter.Name, false)
        || All(procedure.Body).Any(statement => statement is VbaCallStatement call && Passes(call.Target, call.Arguments)
          || Roots(statement).SelectMany(Expressions).OfType<VbaCall>().Any(call => Passes(call.Target, call.Arguments))));
    }

    /// <summary>Whether a call may reach code that assigns what it is passed: a procedure of the module, or a member of an object other than <c>WScript</c>'s; a built-in function does not.</summary>
    private static bool Reaches(VbaExpr target, IReadOnlyDictionary<string, VbaProcedure> procedures) => target switch {
      VbaName callee => procedures.ContainsKey(callee.Name),
      VbaMember { Target: VbaName { Name: var owner } } => !string.Equals(owner, "WScript", StringComparison.OrdinalIgnoreCase),
      _ => true
    };

    #region Union-find

    private int Define(object node, string local, Kind kind) {
      if (this._defined.TryGetValue(node, out var known))
        return known;
      this._definitions.Add((local, kind));
      this._parent.Add(this._parent.Count);
      return this._defined[node] = this._parent.Count - 1;
    }

    private int Find(int definition) {
      while (this._parent[definition] != definition)
        definition = this._parent[definition] = this._parent[this._parent[definition]];
      return definition;
    }

    private void Union(int a, int b) => this._parent[this.Find(a)] = this.Find(b);

    #endregion

    #region Flow

    private static State? Join(params IEnumerable<State?> states) {
      State? joined = null;
      foreach (var state in states.OfType<State>()) {
        if (joined is null) {
          joined = state.Copy();
          continue;
        }

        joined.Resume |= state.Resume;
        foreach (var (local, reaching) in state.Reaching)
          joined.Reaching[local].UnionWith(reaching);
      }

      return joined;
    }

    private State? Block(IReadOnlyList<VbaStatement> body, State? state) {
      foreach (var statement in body)
        state = this.Statement(statement, state);
      return state;
    }

    private State? Statement(VbaStatement statement, State? state) {
      if (state is null)
        return null;

      switch (statement) {
        case VbaAssign assign:
          this.Read(assign.Value, state);
          this.Store(assign.Target, assign, state);
          return state;
        case VbaSet set:
          this.Read(set.Value, state);
          this.Store(set.Target, set, state);
          return state;
        case VbaCallStatement call:
          this.Call(call.Target, call.Arguments, state);
          return state;
        case VbaIf conditional:
          var branches = new List<State?>();
          foreach (var branch in conditional.Branches) {
            this.Read(branch.Condition, state);
            branches.Add(this.Block(branch.Body, state.Copy()));
          }

          branches.Add(conditional.Else is { } otherwise ? this.Block(otherwise, state.Copy()) : state);
          return Join(branches);
        case VbaSelect select:
          this.Read(select.Value, state);
          var arms = new List<State?>();
          foreach (var section in select.Cases) {
            foreach (var clause in section.Clauses) {
              this.Read(clause.Value, state);
              if (clause.Upper is { } upper)
                this.Read(upper, state);
            }

            arms.Add(this.Block(section.Body, state.Copy()));
          }

          arms.Add(select.Else is { } rest ? this.Block(rest, state.Copy()) : state);
          return Join(arms);
        case VbaFor loop:
          this.Read(loop.Start, state);
          this.Read(loop.End, state);
          if (loop.Step is { } step)
            this.Read(step, state);
          return this.Loop(true, state, head => this.Define(loop, loop.Variable, head), loop.Body, null, true);
        case VbaForEach each:
          this.Read(each.Collection, state);
          // An empty collection leaves the variable as it was.
          return Join(state, this.Loop(true, state, head => this.Define(each, each.Variable, head), each.Body, null, true));
        case VbaDo { PreTest: true } loop:
          return this.Loop(false, state, head => {
            if (loop.Condition is { } condition)
              this.Read(condition, head);
          }, loop.Body, null, loop.Condition is not null);
        case VbaDo loop:
          return this.Loop(false, state, _ => { }, loop.Body, loop.Condition, loop.Condition is not null);
        case VbaExit { Kind: "For" or "Do" } exit:
          var target = this._loops.FirstOrDefault(loop => loop.For == (exit.Kind == "For"));
          target.Exits?.Add(state);
          return null;
        case VbaExit:
          return null;
        case VbaReDim redim:
          foreach (var item in redim.Items) {
            foreach (var bound in item.Bounds.SelectMany(Bounds))
              this.Read(bound, state);
            if (!redim.Preserve && item.Target is VbaName name && this._locals.Contains(name.Name))
              this.Define(item, name.Name, Kind.Array, state);
            else
              this.Read(item.Target, state);
          }

          return state;
        case VbaErase erase:
          foreach (var erased in erase.Targets)
            this.Read(erased, state);
          return state;
        case VbaError error:
          this.Read(error.Number, state);
          return state;
        case VbaOnError { Label: null }:
          state.Resume = true;
          return state;
        case VbaOnError { Label: "0" }:
          state.Resume = false;
          return state;
        case VbaOnError or VbaGoTo or VbaLabel or VbaResume:
          throw new Unanalysable();
        default:
          return state;
      }
    }

    /// <summary>
    /// A loop: the state at its head joins the state before it with the end of its body until neither
    /// grows; after it come the head, where the test ends it, and every <c>Exit</c> of it.
    /// </summary>
    private State? Loop(bool counted, State before, Action<State> head, IReadOnlyList<VbaStatement> body, VbaExpr? after, bool tested) {
      State? back = null;
      while (true) {
        var at = Join(before, back)!;
        head(at);
        this._loops.Push((counted, []));
        var end = this.Block(body, at.Copy());
        if (end is not null && after is not null)
          this.Read(after, end);
        var exits = this._loops.Pop().Exits;
        if (end is null || (back is not null && back.Covers(end)))
          return Join([tested ? after is null ? at : end : null, .. exits]);
        back = Join(back, end);
      }
    }

    /// <summary>A definition of a local at a point: it replaces those that reached it, unless an error there resumes with the next statement.</summary>
    private void Define(object node, string local, Kind kind, State state) {
      var definition = this.Define(node, local, kind);
      if (state.Resume)
        state.Reaching[local].Add(definition);
      else
        state.Reaching[local] = [definition];
    }

    private void Define(VbaStatement loop, string variable, State state) {
      if (this._locals.Contains(variable))
        this.Define(loop, variable, Kind.Other, state);
    }

    private void Store(VbaExpr target, VbaStatement statement, State state) {
      if (target is VbaName name && this._locals.Contains(name.Name))
        this.Define(statement, name.Name, Kind.Other, state);
      else
        this.Read(target, state);
    }

    /// <summary>The reads of an expression, each joining the webs of the definitions that reach it.</summary>
    private void Read(VbaExpr expression, State state) {
      switch (expression) {
        case VbaName name when this._locals.Contains(name.Name):
          var reaching = state.Reaching[name.Name];
          foreach (var definition in reaching) {
            if (this._reads.TryGetValue(name, out var web))
              this.Union(web, definition);
            else
              this._reads[name] = definition;
          }

          break;
        case VbaCall call:
          this.Call(call.Target, call.Arguments, state);
          break;
        case VbaMember member:
          this.Read(member.Target, state);
          break;
        case VbaUnary unary:
          this.Read(unary.Operand, state);
          break;
        case VbaBinary binary:
          this.Read(binary.Left, state);
          this.Read(binary.Right, state);
          break;
        case VbaParenthesized parenthesized:
          this.Read(parenthesized.Inner, state);
          break;
      }
    }

    /// <summary>A call: its target and arguments read, and a local passed to a parameter the callee may assign as a whole defined again, in the same web.</summary>
    private void Call(VbaExpr target, IReadOnlyList<VbaExpr> arguments, State state) {
      this.Read(target, state);
      for (var index = 0; index < arguments.Count; ++index) {
        this.Read(arguments[index], state);
        if (arguments[index] is VbaName name && this._locals.Contains(name.Name) && !(target is VbaName own && this._locals.Contains(own.Name)) && this._writes(target, index)) {
          var definition = this.Define(name, name.Name, Kind.Other);
          this.Union(definition, this._reads[name]);
          state.Reaching[name.Name].Add(definition);
        }
      }
    }

    #endregion

    #region Rewrite

    /// <summary>The procedure with the reads of each local's array webs renamed, and the locals declared.</summary>
    private VbaProcedure Rewrite(VbaProcedure procedure) {
      var webs = this._definitions.Select((definition, index) => (definition.Local, definition.Kind, Web: this.Find(index))).ToList();
      var renamed = new Dictionary<VbaName, string>(ReferenceEqualityComparer.Instance);
      var declared = new Dictionary<string, (bool Array, string? Split)>(StringComparer.OrdinalIgnoreCase);
      var names = new HashSet<string>(All(procedure.Body).SelectMany(Roots).SelectMany(Expressions).OfType<VbaName>().Select(name => name.Name)
        .Concat(Dims(procedure.Body).SelectMany(dim => dim.Variables).Select(variable => variable.Name))
        .Concat(procedure.Parameters.Select(parameter => parameter.Name)).Append(procedure.ResultName), StringComparer.OrdinalIgnoreCase);
      foreach (var local in this._locals) {
        var own = webs.Where(definition => string.Equals(definition.Local, local, StringComparison.OrdinalIgnoreCase)).ToList();
        var read = this._reads.Where(pair => string.Equals(pair.Key.Name, local, StringComparison.OrdinalIgnoreCase)).Select(pair => (Name: pair.Key, Web: this.Find(pair.Value))).ToList();
        var arrays = own.GroupBy(definition => definition.Web).Where(web => web.All(definition => definition.Kind == Kind.Array)).Select(web => web.Key).ToHashSet();
        if (arrays.Count == 0)
          continue;
        // The webs that hold no array: those read, and those of a store, whose value is still worked out.
        var scalars = own.Where(definition => !arrays.Contains(definition.Web) && (definition.Kind != Kind.Entry || read.Any(each => each.Web == definition.Web))).ToList();
        if (scalars.Count == 0) {
          declared[local] = (true, null);
          continue;
        }

        var split = Enumerable.Range(1, int.MaxValue).Select(number => $"{local}_{number}").First(name => !names.Contains(name));
        names.Add(split);
        declared[local] = (false, split);
        foreach (var (name, _) in read.Where(each => arrays.Contains(each.Web)))
          renamed[name] = split;
        foreach (var redim in this._defined.Where(pair => pair.Key is VbaReDimItem && arrays.Contains(this.Find(pair.Value))).Select(pair => (VbaReDimItem)pair.Key))
          if (redim.Target is VbaName target)
            renamed[target] = split;
      }

      return declared.Count == 0 ? procedure : procedure with { Body = new Renaming(renamed, declared).Statements(procedure.Body) };
    }

    #endregion

  }

  /// <summary>A body with some names renamed and some locals declared anew: a dynamic array, or the local with its array web beside it.</summary>
  private sealed class Renaming(Dictionary<VbaName, string> renamed, Dictionary<string, (bool Array, string? Split)> declared) {

    public IReadOnlyList<VbaStatement> Statements(IReadOnlyList<VbaStatement> body) => [.. body.Select(this.Statement)];

    private VbaStatement Statement(VbaStatement statement) => statement switch {
      VbaDim dim => dim with { Variables = [.. dim.Variables.SelectMany(this.Declare)] },
      VbaAssign assign => assign with { Target = this.Expression(assign.Target), Value = this.Expression(assign.Value) },
      VbaSet set => set with { Target = this.Expression(set.Target), Value = this.Expression(set.Value) },
      VbaCallStatement call => call with { Target = this.Expression(call.Target), Arguments = [.. call.Arguments.Select(this.Expression)] },
      VbaIf conditional => conditional with {
        Branches = [.. conditional.Branches.Select(branch => new VbaIfBranch(this.Expression(branch.Condition), this.Statements(branch.Body)))],
        Else = conditional.Else is { } otherwise ? this.Statements(otherwise) : null
      },
      VbaSelect select => select with {
        Value = this.Expression(select.Value),
        Cases = [.. select.Cases.Select(section => new VbaCase([.. section.Clauses.Select(clause => clause with { Value = this.Expression(clause.Value), Upper = clause.Upper is { } upper ? this.Expression(upper) : null })], this.Statements(section.Body)))],
        Else = select.Else is { } rest ? this.Statements(rest) : null
      },
      VbaFor loop => loop with { Start = this.Expression(loop.Start), End = this.Expression(loop.End), Step = loop.Step is { } step ? this.Expression(step) : null, Body = this.Statements(loop.Body) },
      // The holder and the loop of a For Each are made from its parts, which a copy would not make again.
      VbaForEach each => new VbaForEach(each.Variable, this.Expression(each.Collection), this.Statements(each.Body), each.Holder, each.Counter, each.Line),
      VbaDo loop => loop with { Condition = loop.Condition is { } condition ? this.Expression(condition) : null, Body = this.Statements(loop.Body) },
      VbaReDim redim => redim with { Items = [.. redim.Items.Select(item => item with { Target = this.Expression(item.Target), Bounds = [.. item.Bounds.Select(this.Bound)] })] },
      VbaErase erase => erase with { Targets = [.. erase.Targets.Select(this.Expression)] },
      VbaError error => error with { Number = this.Expression(error.Number) },
      _ => statement
    };

    private IEnumerable<VbaVariable> Declare(VbaVariable variable) {
      if (!declared.TryGetValue(variable.Name, out var change))
        return [variable];
      if (change.Array)
        return [variable with { IsDynamicArray = true }];
      return [variable, new VbaVariable(change.Split!, null, true, [], variable.Line)];
    }

    private VbaBound Bound(VbaBound bound) => new(bound.Lower is { } lower ? this.Expression(lower) : null, this.Expression(bound.Upper));

    private VbaExpr Expression(VbaExpr expression) => expression switch {
      VbaName name => renamed.TryGetValue(name, out var split) ? name with { Name = split } : name,
      VbaMember member => member with { Target = this.Expression(member.Target) },
      VbaCall call => call with { Target = this.Expression(call.Target), Arguments = [.. call.Arguments.Select(this.Expression)] },
      VbaUnary unary => unary with { Operand = this.Expression(unary.Operand) },
      VbaBinary binary => binary with { Left = this.Expression(binary.Left), Right = this.Expression(binary.Right) },
      VbaParenthesized parenthesized => parenthesized with { Inner = this.Expression(parenthesized.Inner) },
      _ => expression
    };

  }

}
