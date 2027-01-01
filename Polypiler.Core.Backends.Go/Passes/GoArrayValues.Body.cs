using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoArrayValues {

  /// <summary>Reads what a function does with its variables and its parameters.</summary>
  private sealed class Body(Package package, Function function) {

    private readonly HashSet<string> _declared = new(GoSyntaxRewriter.Declared(function.Declaration));

    /// <summary>The name of the receiver, unless the body gives that name to something else as well.</summary>
    private readonly string? _receiver = function.Declaration.Receiver is { Names: [var receiver] } && GoSyntaxRewriter.Declared(function.Declaration).Count(name => name == receiver) == 1 ? receiver : null;

    private int _at;

    /// <summary>The loop the walk is in, by the number of its start; 0 outside of any.</summary>
    private int _loop;

    /// <summary>Whether what is read runs later: a closure or a deferred call.</summary>
    private bool _isLater;

    /// <summary>The conversions to unsigned numbers and the subtractions around an expression: a constant length may be negative there.</summary>
    private (int Unsigned, int Subtracted) _around;

    public void Read() {
      var declaration = function.Declaration;
      var once = GoSyntaxRewriter.Declared(declaration).GroupBy(name => name).Where(group => group.Key != "_" && group.Count() == 1).Select(group => group.Key).ToHashSet();
      foreach (var field in declaration.Signature.Parameters)
        foreach (var name in field.Names) {
          var place = field.FieldType is GoArrayType { Length: null } && once.Contains(name) ? new Place(true) : null;
          function.Parameters.Add(place);
          if (place is not null)
            function.Places.Add(name, place);
        }

      foreach (var name in GoSyntaxRewriter.Declared(declaration.Body).Where(once.Contains))
        function.Places.TryAdd(name, new(false));

      this.Statements(declaration.Body);
    }

    private void Statements(GoBlock block) => this.Statements(block.Statements);

    private void Statements(IEnumerable<GoStmt> statements) {
      foreach (var statement in statements)
        this.Statement(statement, true);
    }

    /// <summary>Reads a statement; one that stands in no list has no room for another form of it.</summary>
    private void Statement(GoStmt? statement, bool isListed) {
      ++this._at;
      switch (statement) {
        case GoAssign { Left: [GoIdent { Name: var name }], Op: ":=" or "=", Right: [var value] } assignment:
          this.Given(name, value, isListed, assignment.Op == ":=");
          break;
        case GoAssign assignment:
          foreach (var left in assignment.Left)
            this.Stored(left);

          this.All(assignment.Right);
          break;
        case GoIncDec step:
          this.Stored(step.Target);
          break;
        case GoVarStmt { Spec: { Names: [var name], SpecType: null or GoArrayType { Length: null }, Values: [var value] } }:
          this.Given(name, value, isListed, true);
          break;
        case GoVarStmt { Spec: var spec }:
          foreach (var name in spec.Names)
            this.Keep(name);

          this.All(spec.Values);
          break;
        case GoReturn { Results: [var result] } when !this._isLater:
          function.Returned.Add(this.ValueOf(result));
          if (this.Named(result) is { } returned) {
            returned.IsReturned = true;
            returned.IsKept |= function.Declaration.Signature.Results is not [{ FieldType: GoArrayType }];
          } else
            this.Handed(result);

          break;
        case GoReturn many:
          function.Returned.Add(null);
          this.All(many.Results);
          break;
        case GoRange range:
          this.Range(range);
          break;
        case GoFor loop:
          this.Statement(loop.Init, false);
          this.Looped(() => {
            this.Read(loop.Condition);
            this.Statements(loop.Body);
            this.Statement(loop.Post, false);
          });
          break;
        case GoIf choice:
          this.Statement(choice.Init, false);
          this.Read(choice.Condition);
          this.Statements(choice.Then);
          this.Statement(choice.Else, false);
          break;
        case GoBlockStmt block:
          this.Statements(block.Body);
          break;
        case GoSwitch choice:
          this.Statement(choice.Init, false);
          this.Read(choice.Tag);
          foreach (var clause in choice.Clauses) {
            this.All(clause.Values ?? []);
            this.Statements(clause.Body);
          }

          break;
        case GoLabeled labeled:
          this.Statement(labeled.Statement, false);
          break;
        case GoExprStmt { Expression: var expression }:
          this.Read(expression);
          break;
        case GoDefer { Call: var call }:
          this.Later(() => this.Read(call));
          break;
      }
    }

    private void Given(string name, GoExpr value, bool isListed, bool isDeclared) {
      if (function.Places.GetValueOrDefault(name) is not { } place) {
        this.Read(value);
        return;
      }

      place.Given.Add(this.ValueOf(value));
      place.IsKept |= !isListed || this._isLater;
      place.LastUse = this._at;
      if (isDeclared)
        place.Loop = this._loop;

      if (this.Named(value) is { } from)
        from.Copies.Add(new(place, this._at, this._loop));
      else
        this.Handed(value);
    }

    /// <summary>What a value is where it may be an array.</summary>
    private Value? ValueOf(GoExpr value)
      => value is GoIdent { Name: var name } ? function.Places.GetValueOrDefault(name) is { } place ? new(0, null, Named: place) : null
        : this.Called(value) is { } called ? new(0, null, called)
        : Made(value);

    /// <summary>The place an expression names, as one more use of it.</summary>
    private Place? Named(GoExpr expression) {
      if (expression is not GoIdent { Name: var name } || function.Places.GetValueOrDefault(name) is not { } place)
        return null;

      place.LastUse = this._at;
      place.IsKept |= this._isLater;
      return place;
    }

    /// <summary>The function of the package an expression calls.</summary>
    public Function? Called(GoExpr? expression) => expression switch {
      GoCall { Callee: GoIdent { Name: var name } } when !this._declared.Contains(name) => package.Of(name) is { Declaration.Receiver: null } own ? own : null,
      GoCall { Callee: GoSelector { Target: GoIdent { Name: var target }, Name: var name } } when this._receiver == target => package.Of(name) is { Declaration.Receiver: not null } method ? method : null,
      _ => null
    };

    /// <summary>Reads what is handed over as a value: a call there needs no slice.</summary>
    private void Handed(GoExpr value) {
      if (this.Called(value) is { } called)
        this.Call((GoCall)value, called, this._isLater);
      else
        this.Read(value);
    }

    /// <summary>Reads the target of an assignment or a step.</summary>
    private void Stored(GoExpr target) {
      if (target is GoIndex { Target: GoIdent { Name: var name }, Index: var index } && this.Named(((GoIndex)target).Target) is { } place) {
        place.IsWritten = true;
        this.Index(place, index);
      } else if (target is GoIdent { Name: var whole })
        this.Keep(whole);
      else {
        this.Assigned(target);
        this.Read(target);
      }
    }

    /// <summary>Notes the function whose result has an element that is assigned or named by its address.</summary>
    private void Assigned(GoExpr element) {
      if (element is GoIndex { Target: var target } && this.Called(target) is { } called)
        called.IsAssigned = true;
    }

    private void Keep(string name) {
      if (function.Places.GetValueOrDefault(name) is { } place)
        place.IsKept = true;
    }

    /// <summary>Reads an index: the compiler refuses a constant one behind the end of an array.</summary>
    private void Index(Place place, GoExpr index) {
      if (index is GoInt { Value: var constant })
        this.Need(place, constant + 1);
      else if (this.IsConstant(index))
        place.IsKept = true;

      this.Read(index);
    }

    private void Need(Place place, System.Numerics.BigInteger length) {
      if (length > MostBytes)
        place.IsKept = true;
      else
        place.Needed = System.Math.Max(place.Needed, (int)length);
    }

    /// <summary>Whether the compiler knows an index; the length of an array is a constant too.</summary>
    private bool IsConstant(GoExpr index) => index switch {
      GoInt => true,
      GoIdent { Name: var name } => package.Constants.Contains(name) && !this._declared.Contains(name),
      GoUnary unary => this.IsConstant(unary.Operand),
      GoBinary binary => this.IsConstant(binary.Left) && this.IsConstant(binary.Right),
      GoCall { Callee: GoIdent { Name: "len" }, Arguments: [GoIdent] } => true,
      GoCall { Callee: GoIdent { Name: var type }, Arguments: [var value] } => type is "int" or "uint" || _sizes.ContainsKey(type) ? this.IsConstant(value) : false,
      _ => false
    };

    private void Range(GoRange range) {
      if (!range.Define)
        foreach (var target in new[] { range.Key, range.Value }.OfType<GoExpr>())
          this.Stored(target);

      if (this.Named(range.Over) is { } place)
        place.IsWalked |= range.Value is not (null or GoIdent { Name: "_" });
      else
        this.Read(range.Over);

      if (range.Define)
        foreach (var name in new[] { range.Key, range.Value }.OfType<GoIdent>())
          this.Keep(name.Name);

      this.Looped(() => this.Statements(range.Body));
    }

    private void Looped(System.Action body) {
      var loop = this._loop;
      this._loop = ++this._at;
      body();
      this._loop = loop;
      ++this._at;
    }

    private void Later(System.Action body) {
      var isLater = this._isLater;
      this._isLater = true;
      body();
      this._isLater = isLater;
    }

    private void All(IEnumerable<GoExpr> expressions) {
      foreach (var expression in expressions)
        this.Read(expression);
    }

    /// <summary>Reads an expression whose value goes somewhere this pass does not follow: a variable read as it is may live on there.</summary>
    private void Read(GoExpr? expression) {
      switch (expression) {
        case GoIdent { Name: var name }:
          if (this.Named(expression) is { } kept)
            kept.IsKept = true;
          else if (!this._declared.Contains(name) && package.Of(name) is { } named)
            named.IsNeeded = true;

          break;
        case GoIndex { Target: var target, Index: var index } when this.Named(target) is { } place:
          this.Index(place, index);
          break;
        case GoIndex { Target: var target, Index: var index } when this.Called(target) is { } called:
          called.Needed = System.Math.Max(called.Needed, index switch {
            GoInt { Value: var constant } when constant < MostBytes => (int)constant + 1,
            _ => this.IsConstant(index) ? MostBytes + 1 : 1
          });
          this.Call((GoCall)target, called, false);
          this.Read(index);
          break;
        case GoUnary { Op: "&", Operand: GoIndex { Target: GoIdent { Name: var target } } }:
          this.Keep(target);
          break;
        case GoUnary { Op: "&", Operand: GoIndex element }:
          this.Assigned(element);
          this.Read(element);
          break;
        case GoBinary { Op: "<<" or ">>" } shift:
          this.Read(shift.Left);
          this.Around(1, 1, shift.Right);
          break;
        case GoBinary { Op: "-" } or GoUnary { Op: "-" }:
          this.Around(0, 1, [.. GoSyntaxRewriter.Children(expression).OfType<GoExpr>()]);
          break;
        case GoCall call when this.Called(call) is { } called:
          this.Call(call, called, true);
          break;
        case GoCall call:
          this.Call(call);
          break;
        case GoSelector { Name: var name } selector:
          if (package.Of(name) is { } member)
            member.IsNeeded = true;

          this.Read(selector.Target);
          break;
        case GoFuncLit literal:
          this.Later(() => this.Statements(literal.Body));
          break;
        case not null:
          foreach (var child in GoSyntaxRewriter.Children(expression))
            if (child is GoExpr inner)
              this.Read(inner);

          break;
      }
    }

    /// <summary>Reads a call of a function of the package.</summary>
    private void Call(GoCall call, Function called, bool isNeeded) {
      called.IsNeeded |= isNeeded;
      for (var index = 0; index < call.Arguments.Count; ++index)
        if (!call.Spread && this.Part(call.Arguments[index]) is { } place)
          place.Passed.Add((called, index));
        else
          this.Read(call.Arguments[index]);
    }

    /// <summary>Reads a call of anything else: a few functions of Go are known to keep nothing.</summary>
    private void Call(GoCall call) {
      var known = call switch {
        { Callee: GoIdent { Name: "len" }, Arguments: [var measured] } when this._around is not { Unsigned: > 0, Subtracted: > 0 } => this.Taken([measured], []),
        { Callee: GoIdent { Name: "copy" }, Arguments: [var target, var source] } => this.Taken([source], [target]),
        { Callee: GoIdent { Name: "append" }, Spread: true, Arguments: [var list, var elements] } => this.Taken([elements], []) is var taken && this.Also(list) && taken,
        { Callee: GoSelector { Target: GoSelector { Target: GoIdent { Name: "binary" } }, Name: var name }, Arguments: [var bytes, ..] } when !this._declared.Contains("binary") && !name.StartsWith("Append", System.StringComparison.Ordinal)
          => name.StartsWith("Put", System.StringComparison.Ordinal) ? this.Taken([], [bytes]) && this.Also([.. call.Arguments.Skip(1)]) : this.Taken([bytes], []),
        _ => false
      };
      if (known)
        return;

      if (call.Callee is GoIdent { Name: "len" or "copy" or "append" }) {
        this.All(call.Arguments);
        return;
      }

      this.Read(call.Callee);
      this.Around(call.Callee is GoIdent { Name: "uint8" or "uint16" or "uint32" or "uint64" or "uint" } ? 1 : 0, 0, [.. call.Arguments]);
    }

    /// <summary>Reads what a conversion to an unsigned number or a subtraction stands around.</summary>
    private void Around(int unsigned, int subtracted, params IReadOnlyList<GoExpr> expressions) {
      var around = this._around;
      this._around = (around.Unsigned + unsigned, around.Subtracted + subtracted);
      this.All(expressions);
      this._around = around;
    }

    private bool Also(params IReadOnlyList<GoExpr> expressions) {
      this.All(expressions);
      return true;
    }

    /// <summary>Reads arguments whose elements a function of Go reads or writes without keeping the slice.</summary>
    private bool Taken(IEnumerable<GoExpr> read, IEnumerable<GoExpr> written) {
      foreach (var expression in read)
        if (this.Part(expression) is null)
          this.Read(expression);

      foreach (var expression in written)
        if (this.Part(expression) is { } place)
          place.IsWritten = true;
        else
          this.Read(expression);

      return true;
    }

    /// <summary>The place an argument is or takes a part of; <see langword="null"/> for any other argument, which is still to be read.</summary>
    private Place? Part(GoExpr argument) {
      if (argument is not GoSliceExpr { Max: null, Target: var target } slice)
        return this.Named(argument);

      if (this.Named(target) is not { } place)
        return null;

      foreach (var bound in new[] { slice.Low, slice.High }.OfType<GoExpr>()) {
        if (bound is GoInt { Value: var constant })
          this.Need(place, constant);
        else if (this.IsConstant(bound))
          place.IsKept = true;

        this.Read(bound);
      }

      return place;
    }

  }

  /// <summary>Writes the body of a function with the arrays it holds.</summary>
  private sealed class Rewriting(Package package, Function function) {

    /// <summary>Knows which function a call is one of.</summary>
    private readonly Body _reader = new(package, function);

    /// <summary>The body of the function.</summary>
    public GoBlock Block(GoBlock body) => this.Block(body, false);

    private GoBlock Block(GoBlock body, bool isClosure)
      => (GoBlock)GoSyntaxRewriter.Replace(body, this.Expression, statements => [.. statements.Select(statement => this.Statement(statement, isClosure))]);

    private bool IsValue(GoExpr expression) => expression is GoIdent { Name: var name } && function.Places.GetValueOrDefault(name) is { IsValue: true };

    private GoExpr? Expression(GoExpr expression) => expression switch {
      GoFuncLit literal => literal with { Body = this.Block(literal.Body, true) },
      GoCall { Callee: GoIdent { Name: "len" } } => null,
      GoIndex { Target: GoCall { Callee: GoIdent or GoSelector { Target: GoIdent } } call } index when this._reader.Called(call) is { IsValue: true } => new GoIndex(this.Array(this.Of(call)), this.Of(index.Index)) { Type = index.Type },
      GoCall call when call.Arguments.Any(this.IsValue) => call with { Callee = this.Of(call.Callee), Arguments = [.. call.Arguments.Select(argument => this.IsValue(argument) ? Sliced(argument) : this.Of(argument))] },
      _ => null
    };

    private GoExpr Of(GoExpr expression) => (GoExpr)GoSyntaxRewriter.Replace(expression, this.Expression, statements => [.. statements.Select(statement => this.Statement(statement, true))]);

    private GoStmt Statement(GoStmt statement, bool isClosure) => statement switch {
      GoAssign { Left: [GoIdent { Name: var name } left], Right: [var value] } assignment when this.IsValue(left) => assignment.Op == ":=" && IsMake(value)
        ? new GoVarStmt(new([name], this.TypeOf(name), [])) { Leading = assignment.Leading }
        : assignment with { Right = [this.Array(value)] },
      GoVarStmt { Spec: { Names: [var name], Values: [var value] } spec } variable when this.IsValue(new GoIdent(name))
        => variable with { Spec = spec with { SpecType = this.TypeOf(name), Values = IsMake(value) ? [] : [this.Array(value)] } },
      GoReturn { Results: [var result] } returned when !isClosure && function.IsValue => returned with { Results = [this.Array(result)] },
      GoReturn { Results: [var result] } returned when !isClosure && this.IsValue(result) => returned with { Results = [Sliced(result)] },
      _ => statement
    };

    private GoArrayType TypeOf(string name) => ArrayOf(function.Places[name].Length, function.Places[name].Element!);

    private static bool IsMake(GoExpr value) => value is GoCall { Callee: GoIdent { Name: "make" } };

    private static GoSliceExpr Sliced(GoExpr array) => new(array, null, null);

    /// <summary>A value that is an array now: a literal of one, or a call of the function that gives it.</summary>
    private GoExpr Array(GoExpr value) => value switch {
      GoComposite literal => literal with { LiteralType = ArrayOf(literal.Elements.Count, ((GoIdent)((GoArrayType)literal.LiteralType!).Element).Name) },
      GoCall { Callee: GoIdent { Name: "make" }, Arguments: [GoArrayType { Element: GoIdent { Name: var element } }, GoInt { Value: var length }] } => new GoComposite(ArrayOf((int)length, element), []),
      GoCall { Callee: GoIdent { Name: var name } } call => call with { Callee = new GoIdent(package.Of(name)!.Name) },
      GoCall { Callee: GoSelector { Name: var name } method } call => call with { Callee = method with { Name = package.Of(name)!.Name } },
      _ => value
    };

  }

}
