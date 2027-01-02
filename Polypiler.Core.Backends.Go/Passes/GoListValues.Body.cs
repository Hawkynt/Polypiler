using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoListValues {

  /// <summary>The most functions a question goes through.</summary>
  private const int Deepest = 5;

  /// <summary>Reads what a function does with its variables and its parameters.</summary>
  private sealed class Body(Package package, Function function) {

    private readonly HashSet<string> _declared = [.. GoSyntaxRewriter.Declared(function.Declaration), .. function.Declaration.Receiver?.Names ?? []];

    /// <summary>Whether what is read runs later: a closure or a deferred call.</summary>
    private bool _isLater;

    /// <summary>What stands behind the statement that is read, in the same block, and the statements in front of it.</summary>
    private (IReadOnlyList<GoStmt> Block, int At) _around = ([], 0);

    /// <summary>How often the function takes the address of a variable, and how often for its result.</summary>
    private readonly Lazy<(ILookup<string, GoNode> All, ILookup<string, GoNode> Returned)> _addresses = new(() => (
      GoSyntaxRewriter.DescendantsAndSelf(function.Declaration.Body).Where(node => AddressOf(node) is not null).ToLookup(node => AddressOf(node)!),
      GoSyntaxRewriter.DescendantsAndSelf(function.Declaration.Body).OfType<GoReturn>().Where(node => node.Results is [var result] && AddressOf(result) is not null).ToLookup(node => AddressOf(node.Results[0])!, node => (GoNode)node)));

    /// <summary>The names a closure of the function has a use for.</summary>
    private readonly Lazy<HashSet<string>> _enclosed = new(() => [.. GoSyntaxRewriter.DescendantsAndSelf(function.Declaration.Body).OfType<GoFuncLit>().SelectMany(GoSyntaxRewriter.Names)]);

    /// <summary>The variables that only ever hold slices the function makes.</summary>
    private readonly Lazy<HashSet<string>> _made = new(() => Made(function.Declaration));

    #region Reading

    /// <summary>Gives the function its places.</summary>
    public void Declare() {
      var declaration = function.Declaration;
      var once = GoSyntaxRewriter.Declared(declaration).GroupBy(name => name).Where(group => group.Key != "_" && group.Count() == 1).Select(group => group.Key).ToHashSet();
      foreach (var field in declaration.Signature.Parameters)
        foreach (var name in field.Names.DefaultIfEmpty("_")) {
          var place = IsList(field.FieldType) ? new Place(true) { IsFixed = !once.Contains(name) } : null;
          function.Parameters.Add(place);
          if (place is { IsFixed: false })
            function.Places.Add(name, place);
        }

      var parameters = declaration.Signature.Parameters.SelectMany(field => field.Names).ToHashSet();
      foreach (var name in GoSyntaxRewriter.Declared(declaration.Body).Where(name => once.Contains(name) && !parameters.Contains(name)))
        function.Places.TryAdd(name, new(false));
    }

    /// <summary>Reads the body.</summary>
    public void Read() => this.Statements(function.Declaration.Body.Statements);

    private void Statements(IReadOnlyList<GoStmt> statements) {
      var around = this._around;
      foreach (var (index, statement) in statements.Index()) {
        this._around = (statements, index);
        this.Statement(statement, true);
      }

      this._around = around;
    }

    /// <summary>Reads a statement; one that stands in no list, as the first of a loop, gives no variable another form.</summary>
    private void Statement(GoStmt? statement, bool isListed = false) {
      switch (statement) {
        case GoAssign { Left: [GoIdent { Name: var name }], Op: ":=" or "=", Right: [var value] }:
          this.Give(name, value, isListed);
          break;
        case GoAssign assignment:
          foreach (var left in assignment.Left)
            this.Store(left);

          this.All(assignment.Right);
          break;
        case GoIncDec step:
          this.Store(step.Target);
          break;
        case GoVarStmt { Spec: { Names: [var name], Values: [var value] } spec } when spec.SpecType is not { } type || IsList(type):
          this.Give(name, value, isListed);
          break;
        case GoVarStmt { Spec: var spec }:
          foreach (var name in spec.Names)
            this.Fix(name);

          this.All(spec.Values);
          break;
        case GoReturn { Results: [var result] } when !this._isLater:
          this.Return(result);
          break;
        case GoReturn many:
          if (!this._isLater)
            function.Returned.Add(null);

          this.All(many.Results);
          break;
        case GoRange range:
          foreach (var target in new[] { range.Key, range.Value }.OfType<GoIdent>())
            this.Fix(target.Name);

          this.Expression(range.Over);
          this.Statements(range.Body.Statements);
          break;
        case GoFor loop:
          this.Statement(loop.Init);
          this.Expression(loop.Condition);
          this.Statements(loop.Body.Statements);
          this.Statement(loop.Post);
          break;
        case GoIf choice:
          this.Statement(choice.Init);
          this.Expression(choice.Condition);
          this.Statements(choice.Then.Statements);
          this.Statement(choice.Else);
          break;
        case GoBlockStmt block:
          this.Statements(block.Body.Statements);
          break;
        case GoSwitch choice:
          this.Statement(choice.Init);
          this.Expression(choice.Tag);
          foreach (var clause in choice.Clauses) {
            this.All(clause.Values ?? []);
            this.Statements(clause.Body);
          }

          break;
        case GoLabeled labeled:
          this.Statement(labeled.Statement);
          break;
        case GoExprStmt { Expression: var expression }:
          this.Dropped(expression);
          break;
        case GoDefer { Call: var call }:
          this.Later(() => this.Dropped(call));
          break;
      }
    }

    /// <summary>Reads an expression whose value nobody takes: a list a call gives may be a slice as well.</summary>
    private void Dropped(GoExpr expression) {
      if (this.Called(expression) is { Declaration.Signature.Results: [{ FieldType: var type }] } made && IsList(type)) {
        made.Takers.Add(new(IsRead: true));
        this.Call((GoCall)expression, made);
      } else
        this.Expression(expression);
    }

    private void Later(Action body) {
      var isLater = this._isLater;
      this._isLater = true;
      body();
      this._isLater = isLater;
    }

    private void Fix(string name) {
      if (function.Places.GetValueOrDefault(name) is { } place)
        place.IsFixed = true;
    }

    /// <summary>A variable is given a value.</summary>
    private void Give(string name, GoExpr value, bool isListed) {
      if (!this._declared.Contains(name)) {
        function.IsSeen = true;
        function.Resizes |= package.Addressed.Contains(name);
      }

      if (function.Places.GetValueOrDefault(name) is not { } place) {
        this.Expression(value);
        return;
      }

      place.IsFixed |= this._isLater || !isListed;
      if (this.List(value) is not { } given) {
        // What is no list as far as the pass knows: a number, or a list somebody else may have.
        place.IsFixed = true;
        this.Expression(value);
        return;
      }

      place.Given.Add(given);
      if (given.Named is { } from)
        from.Copies.Add(place);
      this.Hand(value, given, new(Variable: place));
    }

    private void Return(GoExpr result) {
      var given = this.List(result);
      function.Returned.Add(given);
      if (given is null) {
        this.Expression(result);
        return;
      }

      if (given.Named is { } named)
        named.IsReturned = true;
      this.Hand(result, given, new(Returned: function));
    }

    /// <summary>Reads a list that is handed over: a call has its taker, and a literal its elements.</summary>
    private void Hand(GoExpr value, Given given, Taker taker) {
      if (given.From is { } from) {
        from.Takers.Add(taker);
        this.Call((GoCall)value, from);
      } else if (value is GoUnary { Operand: GoComposite { Elements: var elements } })
        this.All(elements);
    }

    /// <summary>What a value is where it is a list no one else has, or one a variable holds: <c>&amp;[]T{…}</c>, <c>&amp;t</c>, <c>f(x)</c>, <c>v</c>.</summary>
    private Given? List(GoExpr value) => value switch {
      GoIdent { Name: var name } when function.Places.GetValueOrDefault(name) is { } place && !this._isLater => new(null, place, false),
      GoUnary { Op: "&", Operand: GoComposite { LiteralType: GoArrayType { Length: null } } } => new(null, null, true),
      GoUnary { Op: "&", Operand: GoIdent { Name: var name } } when function.Places.GetValueOrDefault(name) is not ({ IsParameter: true } or { Given.Count: > 0 }) && this.IsHandedOver(name) => new(null, null, true),
      GoCall call when this.Called(call) is { Declaration.Signature.Results: [{ FieldType: var type }] } called && IsList(type) => new(called, null, false) { Call = call },
      _ => null
    };

    /// <summary>Whether a slice has no other holder than what its address is given: a variable of the function whose address goes nowhere but into its <c>return</c>, or that nothing names behind the statement.</summary>
    private bool IsHandedOver(string name) {
      if (this._isLater || !function.Places.ContainsKey(name) && GoSyntaxRewriter.Declared(function.Declaration.Body).Count(declared => declared == name) != 1 || this._enclosed.Value.Contains(name))
        return false;

      var (block, at) = this._around;
      var count = this._addresses.Value.All[name].Count();
      return count == this._addresses.Value.Returned[name].Count()
        || count == 1 && block.Take(at).Any(statement => GoSyntaxRewriter.Declared(statement, false).Contains(name)) && !block.Skip(at + 1).SelectMany(GoSyntaxRewriter.Names).Contains(name);
    }

    private static string? AddressOf(GoNode node) => node is GoUnary { Op: "&", Operand: GoIdent { Name: var name } } ? name : null;

    /// <summary>Reads what is written: a list whose slice is given is another length, one of its elements is not.</summary>
    private void Store(GoExpr target) {
      switch (target) {
        case GoStar { Operand: GoIdent { Name: var name } } when function.Places.GetValueOrDefault(name) is { } place:
          place.IsResized = true;
          place.IsFixed |= this._isLater;
          function.IsSeen |= place.IsParameter;
          break;
        case GoStar pointer:
          (function.Resizes, function.IsSeen) = (true, true);
          this.Expression(pointer.Operand);
          break;
        case GoIdent { Name: var name }:
          this.Fix(name);
          function.IsSeen |= !this._declared.Contains(name);
          function.Resizes |= !this._declared.Contains(name) && package.Addressed.Contains(name);
          break;
        default:
          function.IsSeen |= !this.IsMade(target);
          function.Resizes |= Package.Name(target) is { } written && package.Addressed.Contains(written);
          this.Expression(target);
          break;
      }
    }

    /// <summary>Whether what is written is a part of a slice the function has made.</summary>
    private bool IsMade(GoExpr target) => target switch {
      GoIndex { Target: var whole } => this.IsMade(whole),
      GoStar { Operand: var whole } => this.IsMade(whole),
      GoIdent { Name: var name } => this._made.Value.Contains(name),
      _ => false
    };

    private static HashSet<string> Made(GoFuncDecl declaration) {
      var made = GoSyntaxRewriter.Declared(declaration.Body).ToHashSet();
      made.ExceptWith(declaration.Signature.Parameters.SelectMany(field => field.Names));
      foreach (var node in GoSyntaxRewriter.DescendantsAndSelf(declaration.Body))
        switch (node) {
          case GoAssign { Left: [GoIdent], Right: [GoComposite { LiteralType: GoArrayType } or GoUnary { Operand: GoComposite { LiteralType: GoArrayType } } or GoCall { Callee: GoIdent { Name: "make" } }] }:
          case GoAssign { Left: [GoIdent { Name: var grown }], Right: [GoCall { Callee: GoIdent { Name: "append" }, Arguments: [GoIdent { Name: var list }, ..] }] } when grown == list:
            break;
          case GoAssign assignment:
            made.ExceptWith(assignment.Left.OfType<GoIdent>().Select(name => name.Name));
            break;
          case GoRange range:
            made.ExceptWith(new[] { range.Key, range.Value }.OfType<GoIdent>().Select(name => name.Name));
            break;
          case GoValueSpec { Values.Count: > 0 } spec:
            made.ExceptWith(spec.Names);
            break;
        }

      return made;
    }

    private void All(IEnumerable<GoExpr> expressions) {
      foreach (var expression in expressions)
        this.Expression(expression);
    }

    /// <summary>Reads an expression whose value goes somewhere this pass does not follow.</summary>
    private void Expression(GoExpr? expression) {
      switch (expression) {
        case GoIdent { Name: var name }:
          if (function.Places.GetValueOrDefault(name) is { } place)
            if (this._isLater)
              place.IsFixed = true;
            else
              place.IsShared = true;
          else if (!this._declared.Contains(name) && package.Of(name) is { } named)
            named.IsFixed = true;

          break;
        // Whoever has the address of the variable may give it another list.
        case GoUnary { Op: "&", Operand: GoIdent { Name: var name } }:
          this.Fix(name);
          break;
        case GoStar { Operand: GoIdent { Name: var name } } when function.Places.GetValueOrDefault(name) is { } read:
          read.IsFixed |= this._isLater;
          break;
        case GoStar { Operand: GoCall call } when this.Called(call) is { } made:
          made.Takers.Add(new(IsRead: true));
          this.Call(call, made);
          break;
        // A slice, or anything else that is no list: its address is that of the variable.
        case GoIndex { Target: GoIdent, Index: var index }:
          this.Expression(index);
          break;
        case GoSliceExpr { Target: GoIdent } part:
          this.All(new[] { part.Low, part.High, part.Max }.OfType<GoExpr>());
          break;
        case GoBinary { Op: "==" or "!=" } comparison when new[] { comparison.Left, comparison.Right }.Any(side => side is GoIdent { Name: "nil" }):
          foreach (var side in new[] { comparison.Left, comparison.Right })
            if (side is GoIdent { Name: var compared })
              this.Fix(compared);
            else
              this.Expression(side);

          break;
        case GoCall call when this.Called(call) is { } called:
          called.Takers.Add(new());
          this.Call(call, called);
          break;
        case GoCall call:
          this.Call(call);
          break;
        case GoSelector { Name: var name } selector:
          if (package.Of(name) is { } member)
            member.IsFixed = true;

          this.Expression(selector.Target);
          break;
        case GoKeyValue { Key: GoIdent } pair:
          this.Expression(pair.Value);
          break;
        case GoFuncLit literal:
          this.Later(() => this.Statements(literal.Body.Statements));
          break;
        case not null:
          foreach (var child in GoSyntaxRewriter.Children(expression).OfType<GoExpr>())
            this.Expression(child);

          break;
      }
    }

    /// <summary>The function of the package an expression calls.</summary>
    public Function? Called(GoExpr? expression) => expression switch {
      GoCall { Callee: GoIdent { Name: var name } } when !this._declared.Contains(name) => package.Of(name) is { Declaration.Receiver: null } own ? own : null,
      GoCall { Callee: GoSelector { Target: var target, Name: var name } } when !this.IsImport(target) => package.Of(name) is { Declaration.Receiver: not null } method ? method : null,
      _ => null
    };

    /// <summary>Whether a name is that of a package of Go.</summary>
    private bool IsImport(GoExpr target) => target is GoIdent { Name: var name } && !package.Names.Contains(name) && !this._declared.Contains(name);

    /// <summary>Reads a call of a function of the package.</summary>
    private void Call(GoCall call, Function called) {
      function.Calls.Add((call, called));
      called.Sites.Add(new(this, call));
      if (call.Callee is GoSelector { Target: var target })
        this.Expression(target);

      for (var index = 0; index < call.Arguments.Count; ++index) {
        var argument = call.Arguments[index];
        if (index >= called.Parameters.Count || called.Parameters[index] is null || call.Spread) {
          this.Expression(argument);
          continue;
        }

        if (argument is GoIdent { Name: var name } && function.Places.GetValueOrDefault(name) is { } place && !this._isLater)
          place.Passed.Add((called, index));
        else if (this.Called(argument) is { } made) {
          made.Takers.Add(new(Passed: called, Parameter: index));
          this.Call((GoCall)argument, made);
        } else if (argument is not GoUnary { Op: "&", Operand: GoIdent })
          this.Expression(argument);
      }
    }

    /// <summary>Reads a call of anything else: Go's own functions change the length of no list, and nobody knows of the others.</summary>
    private void Call(GoCall call) {
      if (!this.IsStill(call)) {
        (function.Resizes, function.IsSeen) = (true, true);
        this.Expression(call.Callee);
      }

      this.All(call.Arguments);
    }

    #endregion

    #region Asked while the places settle

    /// <summary>Whether nobody but the function has a list it uses as an argument, so that it alone sees another length.</summary>
    /// <param name="list">The argument.</param>
    /// <param name="isPassed">Whether a parameter of the function counts too: its place knows what is done with it.</param>
    /// <param name="depth">The functions around the question.</param>
    public bool IsOwned(GoExpr? list, bool isPassed, int depth) => list switch {
      GoUnary { Op: "&", Operand: GoComposite } => true,
      GoUnary { Op: "&", Operand: GoIdent { Name: var name } } => this._declared.Contains(name),
      GoIdent { Name: var name } => function.Places.GetValueOrDefault(name) is { } place && (place.IsParameter ? isPassed : this.IsOwned(place, depth)),
      GoCall call when depth < Deepest && this.Called(call) is { } called => called.Returned.TrueForAll(returned => returned switch {
        { Named: { IsParameter: true } given } => called.Parameters.IndexOf(given) is >= 0 and var index && this.IsOwned(call.Arguments.ElementAtOrDefault(index), isPassed, depth + 1),
        { } given => package.BodyOf(called).IsOwned(given, depth + 1),
        _ => false
      }),
      _ => false
    };

    /// <summary>Whether a variable holds nothing but lists made for it.</summary>
    /// <param name="place">The variable.</param>
    /// <param name="depth">The functions around the question.</param>
    public bool IsOwned(Place place, int depth) => !place.IsFixed && place.Given.TrueForAll(given => this.IsOwned(given, depth + 1));

    private bool IsOwned(Given given, int depth)
      => given.IsNew || depth < Deepest && (given.Named is { } named ? !named.IsParameter && this.IsOwned(named, depth) : given.Call is { } call && this.IsOwned(call, false, depth));

    /// <summary>Whether a call can pass a slice at a place.</summary>
    /// <param name="call">The call, one of this function.</param>
    /// <param name="called">The function it calls.</param>
    /// <param name="index">The place.</param>
    public bool MayPass(GoCall call, Function called, int index) {
      // Go leaves open whether a slice is read before or after a call beside it, which may then not change its length.
      if (call.Spread || index >= call.Arguments.Count || call.Arguments.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).OfType<GoCall>().Any(inner => this.Called(inner) is { } beside ? !beside.IsStill : !this.IsStill(inner)))
        return false;

      return call.Arguments[index] switch {
        GoIdent { Name: "nil" } => false,
        GoIdent { Name: var name } when function.Places.GetValueOrDefault(name) is { IsSlice: true } => true,
        GoUnary { Op: "&", Operand: GoIdent or GoComposite } => true,
        GoCall made when this.Called(made) is { IsSlice: true } => true,
        // The list may be absent: what traps on it has to be the first thing the function does.
        _ => this.ReadsFirst(called, index, 0)
      };
    }

    /// <summary>Whether a call of no function of the package leaves every list as long as it was: one of Go's own functions, or a conversion.</summary>
    private bool IsStill(GoCall call) => (call.Callee is GoInstance instance ? instance.Target : call.Callee) switch {
      GoIdent { Name: var name } => !this._declared.Contains(name) && !package.Names.Contains(name) || package.Of(name) is { IsStill: true, Declaration.TypeParameters.Count: > 0 },
      GoSelector { Target: var target } => this.IsImport(target) || target is GoSelector { Target: var parent } && this.IsImport(parent),
      GoArrayType => true,
      _ => false
    };

    /// <summary>Whether a function reads through a parameter before it does anything somebody could see.</summary>
    private bool ReadsFirst(Function called, int index, int depth) {
      if (depth >= Deepest || called.Parameters[index] is not { } place || called.Places.FirstOrDefault(pair => ReferenceEquals(pair.Value, place)).Key is not { } name)
        return false;

      var reader = package.BodyOf(called);
      foreach (var statement in called.Declaration.Body.Statements) {
        var (parts, goesOn) = statement switch {
          GoAssign { Left: [var target], Right: [var value] } => (new[] { value }, target is GoIdent { Name: var written } ? reader._declared.Contains(written) : reader.IsMade(target)),
          GoVarStmt { Spec.Values: var values } => ([.. values], true),
          GoRange range => ([range.Over], false),
          GoFor { Init: null or GoAssign { Right: [_] }, Condition: var condition } loop => ([.. new[] { (loop.Init as GoAssign)?.Right[0], condition }.OfType<GoExpr>()], false),
          GoIf { Init: null, Condition: var condition } => ([condition], false),
          GoReturn returned => ([.. returned.Results], false),
          GoExprStmt expression => ([expression.Expression], false),
          _ => (Array.Empty<GoExpr>(), false)
        };
        foreach (var part in parts)
          if (reader.Reads(part, name, depth) is { } answer)
            return answer;

        if (!goesOn)
          return false;
      }

      return false;
    }

    /// <summary>Whether an expression reads through a variable before anything else can be seen; <see langword="null"/> where it does neither.</summary>
    private bool? Reads(GoExpr expression, string name, int depth) {
      switch (expression) {
        case GoStar { Operand: GoIdent { Name: var read } } when read == name:
          return true;
        case GoBinary { Op: "&&" or "||" } choice:
          return this.Reads(choice.Left, name, depth) ?? false;
        case GoFuncLit:
          return null;
        case GoCall call:
          foreach (var argument in call.Arguments)
            if (this.Reads(argument, name, depth) is { } answer)
              return answer;

          return this.Called(call) is { } called
            ? !called.IsSeen && !call.Arguments.Any(argument => argument is GoIdent { Name: var given } && given == name) ? null : call.Arguments.ToList().FindIndex(argument => argument is GoIdent { Name: var passed } && passed == name) is >= 0 and var index && this.ReadsFirst(called, index, depth + 1)
            : this.IsStill(call) && call.Callee is not GoIdent { Name: "panic" } ? null : false;
      }

      foreach (var child in GoSyntaxRewriter.Children(expression).OfType<GoExpr>())
        if (this.Reads(child, name, depth) is { } answer)
          return answer;

      return null;
    }

    #endregion

  }

  /// <summary>Writes the body of a function with the slices it holds.</summary>
  private sealed class Rewriting(Package package, Function function) {

    /// <summary>Knows which function a call is one of.</summary>
    private readonly Body _reader = package.BodyOf(function);

    /// <summary>The body of the function.</summary>
    public GoBlock Block(GoBlock body) => this.Block(body, false);

    private GoBlock Block(GoBlock body, bool isClosure)
      => (GoBlock)GoSyntaxRewriter.Replace(body, this.Expression, statements => isClosure ? statements : [.. statements.Select(this.Statement)]);

    private bool IsSlice(string name) => function.Places.GetValueOrDefault(name) is { IsSlice: true };

    private GoExpr? Expression(GoExpr expression) => expression switch {
      GoFuncLit literal => literal with { Body = this.Block(literal.Body, true) },
      GoStar { Operand: GoIdent { Name: var name } variable } when this.IsSlice(name) => variable,
      GoStar { Operand: GoCall call } when this._reader.Called(call) is { IsSlice: true } called => this.Call(call, called),
      GoCall call when this._reader.Called(call) is { IsSlice: true } called => new GoCall(new GoIdent("new"), [this.Call(call, called)]),
      GoCall call when this._reader.Called(call) is { } called && called.Parameters.Exists(place => place is { IsSlice: true }) => this.Call(call, called),
      GoKeyValue { Key: GoIdent } pair => pair with { Value = this.Of(pair.Value) },
      GoIdent { Name: var name } variable when this.IsSlice(name) => new GoUnary("&", variable),
      _ => null
    };

    private GoCall Call(GoCall call, Function called)
      => call with { Callee = this.Of(call.Callee), Arguments = [.. call.Arguments.Select((argument, index) => index < called.Parameters.Count && called.Parameters[index] is { IsSlice: true } ? this.Slice(argument) : this.Of(argument))] };

    private GoExpr Of(GoExpr expression) => (GoExpr)GoSyntaxRewriter.Replace(expression, this.Expression);

    /// <summary>The slice of a list.</summary>
    private GoExpr Slice(GoExpr list) => list switch {
      GoIdent { Name: var name } when this.IsSlice(name) => list,
      GoUnary { Op: "&", Operand: GoIdent or GoComposite } address => this.Of(address.Operand),
      GoCall call when this._reader.Called(call) is { IsSlice: true } called => this.Call(call, called),
      _ => new GoStar(this.Of(list))
    };

    /// <summary>A statement whose expressions are written already: the target of an assignment is the variable, and what a slice is given is one.</summary>
    private GoStmt Statement(GoStmt statement) => statement switch {
      GoAssign { Left: [GoUnary { Op: "&", Operand: GoIdent { Name: var name } variable }], Right: [var value] } assignment when this.IsSlice(name) => assignment with { Left = [variable], Right = [Value(value)] },
      GoVarStmt { Spec: { Names: [var name], Values: [var value] } spec } declaration when this.IsSlice(name) => declaration with { Spec = spec with { SpecType = spec.SpecType is { } type ? GoListValues.Slice(type) : null, Values = [Value(value)] } },
      GoReturn { Results: [var result] } returned when function.IsSlice => returned with { Results = [Value(result)] },
      GoExprStmt { Expression: GoCall { Callee: GoIdent { Name: "new" } } call } dropped => dropped with { Expression = Value(call) },
      GoDefer { Call: GoCall { Callee: GoIdent { Name: "new" } } call } dropped => dropped with { Call = (GoCall)Value(call) },
      _ => statement
    };

    private static GoExpr Value(GoExpr list) => list switch {
      GoUnary { Op: "&", Operand: var slice } => slice,
      GoCall { Callee: GoIdent { Name: "new" }, Arguments: [GoCall slice] } => slice,
      _ => list
    };

  }

}
