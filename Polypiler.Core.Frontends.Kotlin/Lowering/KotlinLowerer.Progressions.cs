using System.Collections.Generic;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Kotlin's integer progressions as values (#2552): <c>IntRange</c> and <c>IntProgression</c> are one
/// class of the module with <c>first</c>, <c>last</c> and <c>step</c>, made as the standard library makes
/// them - <c>last</c> moved onto the last element the step reaches - and looped from <c>first</c> to
/// <c>last</c> without passing it, so that no counter overflows.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Progressions

  /// <summary>The class of the progressions, made at the first use.</summary>
  private Container? _progression;

  /// <summary>Whether a name is that of the type of an integer progression.</summary>
  private static bool IsProgressionName(string name) => name is "IntProgression" or "IntRange" or "kotlin.ranges.IntProgression" or "kotlin.ranges.IntRange";

  /// <summary>Whether a type is the class of the progressions.</summary>
  private bool IsProgression(IrType type) => this._progression is { } made && type == IrType.Object(made.Type!);

  /// <summary>The class of the progressions: three properties and a constructor that stores them.</summary>
  private Container Progression(KNode at) {
    if (this._progression is { } made)
      return made;

    var container = new Container("IntProgression", this._file);
    string[] names = ["first", "last", "step"];
    var parameters = new List<KClassParameter>();
    foreach (var name in names)
      parameters.Add(new KClassParameter(name, "val", new KTypeRef("Int", [], false) { At = at.At }, null) { At = at.At });

    container.Class = new KClass("IntProgression", [], parameters, [], [], []) { At = at.At };
    container.Type = new IrClassType(this.TakeName("IntProgression")) { IsSealed = true };
    foreach (var name in names)
      this.AddMember(container, name, IrType.I32, false, false, false, at);

    container.Type.Define(container.Fields);
    var creator = new IrConstructor(this.TakeName(container.Type.Name + ".ctor"));
    container.Type.DefineMembers([creator], [], container.IrProperties, []);
    var self = new IrLocal("this", IrType.Object(container.Type));
    var values = new List<IrLocal>();
    var stores = new List<IrStmt>();
    for (var index = 0; index < names.Length; ++index) {
      values.Add(new IrLocal(names[index], IrType.I32));
      stores.Add(new IrFieldStore(new IrLocalRef(self), container.Fields[index], new IrLocalRef(values[index])));
    }

    this._tupleConstructors.Add(new IrFunction(creator.Function, true, IrType.Void, [self, .. values], [], new IrBlock(stores)));
    this.Register(container);
    return this._progression = container;
  }

  /// <summary>A range written as a value: <c>a..b</c>, <c>a until b</c>, <c>a ..&lt; b</c>, <c>a downTo b</c>, <c>p step s</c>.</summary>
  private IrExpr ProgressionValue(KBinary binary) {
    if (binary.Operator == "step") {
      var progression = this.Expression(binary.Left, null);
      if (!this.IsProgression(progression.Type))
        throw Refuse(KotlinFrontend.Type, binary.Left, $"a progression of a {Spelled(progression.Type)} is outside the imported subset: an IntProgression is in it");

      var step = this.Coerce(this.Expression(binary.Right, IrType.I32), IrType.I32, binary.Right);
      return new IrCall(this.SteppedHelper(binary), this.ProgressionType(binary), [progression, step]);
    }

    var first = this.Expression(binary.Left, IrType.I32);
    var end = this.Expression(binary.Right, IrType.I32);
    if (first.Type != IrType.I32 || end.Type != IrType.I32 || this.IsChar(first) || this.IsChar(end))
      throw Refuse(KotlinFrontend.Type, binary, $"a range from a {Spelled(first.Type)} to a {Spelled(end.Type)} as a value is outside the imported subset: an IntRange is in it");

    return binary.Operator switch {
      ".." => new IrCall(this.ProgressionHelper(binary), this.ProgressionType(binary), [first, end, new IrConst(IrType.I32, 1)]),
      "downTo" => new IrCall(this.ProgressionHelper(binary), this.ProgressionType(binary), [first, end, new IrConst(IrType.I32, -1)]),
      _ => new IrCall(this.UntilHelper(binary), this.ProgressionType(binary), [first, end])
    };
  }

  private IrType ProgressionType(KNode at) => IrType.Object(this.Progression(at).Type!);

  private IrExpr NewProgression(KNode at, IrExpr first, IrExpr last, IrExpr step) {
    var type = this.Progression(at).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [first, last, step]);
  }

  /// <summary>
  /// <c>IntProgression.fromClosedRange(first, last, step)</c>: the progression whose last element is
  /// the last one the step reaches from <c>first</c> without passing <c>last</c>, as the standard
  /// library's <c>getProgressionLastElement</c> computes it with remainders that cannot overflow.
  /// </summary>
  private string ProgressionHelper(KNode at) {
    var type = this.ProgressionType(at);
    return this.Helper("progression", type, [new IrLocal("first", IrType.I32), new IrLocal("last", IrType.I32), new IrLocal("step", IrType.I32)], parameters => {
      IrExpr First() => new IrLocalRef(parameters[0]);
      IrExpr Last() => new IrLocalRef(parameters[1]);
      IrExpr Step() => new IrLocalRef(parameters[2]);
      IrExpr Mod(IrExpr value, IrExpr by) {
        var remainder = new IrBinary(IrBinaryOp.Remainder, value, by);
        return new IrConditional(new IrBinary(IrBinaryOp.Less, remainder, new IrConst(IrType.I32, 0)), new IrBinary(IrBinaryOp.Add, remainder, by), remainder);
      }

      IrExpr Difference(IrExpr a, IrExpr b, IrExpr by) => Mod(new IrBinary(IrBinaryOp.Subtract, Mod(a, by), Mod(b, by)), by);
      var end = new IrLocal("end", IrType.I32);
      var negated = new IrUnary(IrUnaryOp.Negate, Step());
      var upward = new IrIf(new IrBinary(IrBinaryOp.Less, First(), Last()),
        new IrBlock([new IrAssign(end, new IrBinary(IrBinaryOp.Subtract, Last(), Difference(Last(), First(), Step())))]), null);
      var downward = new IrIf(new IrBinary(IrBinaryOp.Greater, First(), Last()),
        new IrBlock([new IrAssign(end, new IrBinary(IrBinaryOp.Add, Last(), Difference(First(), Last(), negated)))]), null);
      return [
        new IrDeclare(end, Last()),
        new IrIf(new IrBinary(IrBinaryOp.Greater, Step(), new IrConst(IrType.I32, 0)), new IrBlock([upward]), new IrBlock([downward])),
        new IrReturn(this.NewProgression(at, First(), new IrLocalRef(end), Step()))
      ];
    });
  }

  /// <summary><c>a until b</c>: <c>a..b - 1</c>, and empty where <c>b</c> is <c>Int.MIN_VALUE</c>, below which nothing is.</summary>
  private string UntilHelper(KNode at) {
    var progression = this.ProgressionHelper(at);
    var type = this.ProgressionType(at);
    return this.Helper("until", type, [new IrLocal("first", IrType.I32), new IrLocal("end", IrType.I32)], parameters => [
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(parameters[1]), new IrConst(IrType.I32, int.MinValue)),
        new IrBlock([new IrReturn(this.NewProgression(at, new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 0), new IrConst(IrType.I32, 1)))]), null),
      new IrReturn(new IrCall(progression, type, [new IrLocalRef(parameters[0]), new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(parameters[1]), new IrConst(IrType.I32, 1)), new IrConst(IrType.I32, 1)]))
    ]);
  }

  /// <summary><c>p step s</c>: the progression over the same elements by <c>s</c> in its direction; a step that is not positive throws <c>IllegalArgumentException</c>.</summary>
  private string SteppedHelper(KNode at) {
    var progression = this.ProgressionHelper(at);
    var container = this.Progression(at);
    var type = this.ProgressionType(at);
    return this.Helper("step", type, [new IrLocal("progression", type), new IrLocal("step", IrType.I32)], parameters => {
      IrExpr Field(int index) => new IrFieldLoad(new IrLocalRef(parameters[0]), container.Fields[index]);
      IrExpr step = new IrLocalRef(parameters[1]);
      var message = Concat(Concat(new IrStrConst("Step must be positive, was: "), new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [step])), new IrStrConst("."));
      return [
        new IrIf(new IrBinary(IrBinaryOp.LessOrEqual, step, new IrConst(IrType.I32, 0)), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArgumentException, message))]), null),
        new IrReturn(new IrCall(progression, type, [Field(0), Field(1),
          new IrConditional(new IrBinary(IrBinaryOp.Greater, Field(2), new IrConst(IrType.I32, 0)), step, new IrUnary(IrUnaryOp.Negate, step))]))
      ];
    });
  }

  /// <summary>
  /// <c>x in p</c> of a progression value (#2922): whether <c>x</c> is one of the elements the progression
  /// steps on - between <c>first</c> and <c>last</c> in the direction of the step, at a whole number of
  /// steps from <c>first</c>, measured in <c>Long</c> so that no difference overflows. An empty
  /// progression contains nothing.
  /// </summary>
  private IrExpr ProgressionContains(IrExpr progression, IrExpr value, KNode at) {
    var element = this.Value(value);
    if (element.Type != IrType.I32 || this.IsChar(element))
      throw Refuse(KotlinFrontend.Type, at, $"an in test of a {Spelled(element.Type)} in an IntProgression is outside the imported subset");

    var container = this.Progression(at);
    var type = this.ProgressionType(at);
    var helper = this.Helper("progression contains", IrType.Bool, [new IrLocal("progression", type), new IrLocal("value", IrType.I32)], parameters => {
      IrExpr Field(int index) => new IrFieldLoad(new IrLocalRef(parameters[0]), container.Fields[index]);
      IrExpr Wide(IrExpr number) => new IrConvert(IrType.I64, number);
      IrExpr x = new IrLocalRef(parameters[1]);
      IrExpr Steps(IrExpr from, IrExpr to, IrExpr by) => new IrBinary(IrBinaryOp.Equal,
        new IrBinary(IrBinaryOp.Remainder, new IrBinary(IrBinaryOp.Subtract, Wide(to), Wide(from)), by), new IrConst(IrType.I64, 0));
      IrExpr upward = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.LogicalAnd,
        new IrBinary(IrBinaryOp.LessOrEqual, Field(0), x), new IrBinary(IrBinaryOp.LessOrEqual, x, Field(1))), Steps(Field(0), x, Wide(Field(2))));
      IrExpr downward = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.LogicalAnd,
        new IrBinary(IrBinaryOp.LessOrEqual, Field(1), x), new IrBinary(IrBinaryOp.LessOrEqual, x, Field(0))), Steps(x, Field(0), new IrUnary(IrUnaryOp.Negate, Wide(Field(2)))));
      return [new IrReturn(new IrConditional(new IrBinary(IrBinaryOp.Greater, Field(2), new IrConst(IrType.I32, 0)), upward, downward))];
    });
    return new IrCall(helper, IrType.Bool, [progression, element]);
  }

  /// <summary>
  /// <c>xs.indices</c> of a list, a set, a string or an array (#3394): the <c>IntRange</c> <c>0..size - 1</c>, made once
  /// where it is read, so that elements added later do not widen it.
  /// </summary>
  private IrExpr Indices(IrExpr size, KNode at) => new IrCall(this.UntilHelper(at), this.ProgressionType(at), [new IrConst(IrType.I32, 0), size]);

  /// <summary>
  /// A function of a progression the standard library gives every <c>IntProgression</c> (#3394): <c>reversed()</c>,
  /// <c>toList()</c>, <c>count()</c> and <c>contains(x)</c>, the last as <c>x in p</c> (#2922); <see langword="null"/> for any other.
  /// </summary>
  private IrExpr? ProgressionCall(IrExpr progression, KMember member, KCall call) {
    if (call.Trailing is not null)
      return null;

    switch (member.Name, call.Arguments) {
      case ("reversed", []): {
        var container = this._progression!;
        var value = this.Once(progression, "progression");
        IrExpr Field(int index) => new IrFieldLoad(value, container.Fields[index]);
        return new IrCall(this.ProgressionHelper(call), progression.Type, [Field(1), Field(0), new IrUnary(IrUnaryOp.Negate, Field(2))]);
      }
      case ("toList", []):
        return new IrCall(this.ProgressionList(call), IrType.List(IrType.I32), [progression]);
      case ("count", []):
        return new IrCall(this.ProgressionCount(call), IrType.I32, [progression]);
      case ("contains", [var element and not KNamedArgument]):
        return this.Value(this.Expression(element, IrType.I32)) is { Type: var type } held && type == IrType.I32 && !this.IsChar(held)
          ? this.ProgressionContains(progression, held, call)
          : null;
      default:
        return null;
    }
  }

  /// <summary><c>p.toList()</c>: the elements from <c>first</c> to <c>last</c> by <c>step</c>, counted as <see cref="ProgressionFor"/> counts them.</summary>
  private string ProgressionList(KNode at) {
    var container = this.Progression(at);
    var type = this.ProgressionType(at);
    return this.Helper("progression list", IrType.List(IrType.I32), [new IrLocal("progression", type)], parameters => {
      IrExpr Field(int index) => new IrFieldLoad(new IrLocalRef(parameters[0]), container.Fields[index]);
      var list = new IrLocal("list", IrType.List(IrType.I32));
      var (counter, last, step, go) = (new IrLocal("counter", IrType.I32), new IrLocal("last", IrType.I32), new IrLocal("step", IrType.I32), new IrLocal("more", IrType.Bool));
      return [
        new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])),
        new IrDeclare(counter, Field(0)),
        new IrDeclare(last, Field(1)),
        new IrDeclare(step, Field(2)),
        new IrDeclare(go, new IrConditional(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(step), new IrConst(IrType.I32, 0)),
          new IrBinary(IrBinaryOp.LessOrEqual, new IrLocalRef(counter), new IrLocalRef(last)), new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(counter), new IrLocalRef(last)))),
        new IrFor(new IrLocalRef(go), new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), new IrLocalRef(counter)]))]), new IrBlock([
          new IrAssign(go, new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(counter), new IrLocalRef(last))),
          new IrAssign(counter, new IrConditional(new IrLocalRef(go), new IrBinary(IrBinaryOp.Add, new IrLocalRef(counter), new IrLocalRef(step)), new IrLocalRef(counter)))
        ])),
        new IrReturn(new IrLocalRef(list))
      ];
    });
  }

  /// <summary>
  /// <c>p.count()</c>: <c>(last - first) / step + 1</c> in Long where the progression has elements, and the
  /// standard library's <c>ArithmeticException</c> "Count overflow has happened." where they are more than an Int counts.
  /// </summary>
  private string ProgressionCount(KNode at) {
    var container = this.Progression(at);
    var type = this.ProgressionType(at);
    return this.Helper("progression count", IrType.I32, [new IrLocal("progression", type)], parameters => {
      IrExpr Field(int index) => new IrFieldLoad(new IrLocalRef(parameters[0]), container.Fields[index]);
      IrExpr Long(IrExpr value) => new IrConvert(IrType.I64, value);
      var count = new IrLocal("count", IrType.I64);
      return [
        new IrIf(this.ProgressionEmpty(new IrLocalRef(parameters[0])), new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]), null),
        new IrDeclare(count, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Divide, new IrBinary(IrBinaryOp.Subtract, Long(Field(1)), Long(Field(0))), Long(Field(2))), new IrConst(IrType.I64, 1))),
        new IrIf(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(count), new IrConst(IrType.I64, int.MaxValue)),
          new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArithmeticException, "Count overflow has happened."))]), null),
        new IrReturn(new IrConvert(IrType.I32, new IrLocalRef(count)))
      ];
    });
  }


  /// <summary><c>p.isEmpty()</c>: no element, as the direction of the step says.</summary>
  private IrExpr ProgressionEmpty(IrExpr progression) {
    var container = this._progression!;
    var value = this.Once(progression, "progression");
    IrExpr Field(int index) => new IrFieldLoad(value, container.Fields[index]);
    return new IrConditional(new IrBinary(IrBinaryOp.Greater, Field(2), new IrConst(IrType.I32, 0)),
      new IrBinary(IrBinaryOp.Greater, Field(0), Field(1)), new IrBinary(IrBinaryOp.Less, Field(0), Field(1)));
  }

  /// <summary><c>p == q</c> of progressions: both empty, or the same first, last and step, as <c>IntProgression.equals</c> compares.</summary>
  private string ProgressionEquals(KNode at) {
    var container = this.Progression(at);
    var type = this.ProgressionType(at);
    return this.Helper("progression equals", IrType.Bool, [new IrLocal("a", type), new IrLocal("b", type)], parameters => {
      IrExpr Field(int which, int index) => new IrFieldLoad(new IrLocalRef(parameters[which]), container.Fields[index]);
      IrExpr Empty(int which) => new IrConditional(new IrBinary(IrBinaryOp.Greater, Field(which, 2), new IrConst(IrType.I32, 0)),
        new IrBinary(IrBinaryOp.Greater, Field(which, 0), Field(which, 1)), new IrBinary(IrBinaryOp.Less, Field(which, 0), Field(which, 1)));
      IrExpr Same(int index) => new IrBinary(IrBinaryOp.Equal, Field(0, index), Field(1, index));
      return [new IrReturn(new IrBinary(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.LogicalAnd, Empty(0), Empty(1)),
        new IrBinary(IrBinaryOp.LogicalAnd, Same(0), new IrBinary(IrBinaryOp.LogicalAnd, Same(1), Same(2)))))];
    });
  }

  /// <summary>The elements of a progression as a new list, in its order (#3417).</summary>
  private IrExpr ProgressionList(IrExpr progression) {
    var container = this._progression!;
    var list = IrType.List(IrType.I32);
    var name = this.Helper("list of IntProgression", list, [new IrLocal("progression", progression.Type)], parameters => {
      IrExpr Field(int index) => new IrFieldLoad(Local(parameters[0]), container.Fields[index]);
      var (made, counter, last, step, go) = (new IrLocal("made", list), new IrLocal("counter", IrType.I32), new IrLocal("last", IrType.I32), new IrLocal("step", IrType.I32), new IrLocal("more", IrType.Bool));
      return [
        new IrDeclare(made, new IrCollection(IrCollectionOp.ListNew, list, [])),
        new IrDeclare(counter, Field(0)),
        new IrDeclare(last, Field(1)),
        new IrDeclare(step, Field(2)),
        new IrDeclare(go, new IrConditional(new IrBinary(IrBinaryOp.Greater, Local(step), new IrConst(IrType.I32, 0)),
          new IrBinary(IrBinaryOp.LessOrEqual, Local(counter), Local(last)), new IrBinary(IrBinaryOp.GreaterOrEqual, Local(counter), Local(last)))),
        new IrFor(Local(go), new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(made), Local(counter)]))]), new IrBlock([
          new IrAssign(go, new IrBinary(IrBinaryOp.NotEqual, Local(counter), Local(last))),
          new IrAssign(counter, new IrConditional(Local(go), new IrBinary(IrBinaryOp.Add, Local(counter), Local(step)), Local(counter)))
        ])),
        new IrReturn(Local(made))
      ];
    });
    return new IrCall(name, list, [progression]);
  }

  /// <summary>
  /// <c>for (x in p)</c> over a progression value: from <c>first</c>, while not past <c>last</c> in the
  /// direction of the step, the counter compared with <c>last</c> before it steps, so that it never
  /// steps past it.
  /// </summary>
  private void ProgressionFor(KFor loop, IrExpr progression, List<IrStmt> into) {
    var container = this._progression!;
    var value = this.Once(progression, "progression");
    this.Flush(into);
    IrExpr Field(int index) => new IrFieldLoad(value, container.Fields[index]);
    var counter = this.NewLocal("counter", IrType.I32);
    var last = this.NewLocal("last", IrType.I32);
    var step = this.NewLocal("step", IrType.I32);
    var go = this.NewLocal("more", IrType.Bool);
    into.Add(new IrDeclare(counter, Field(0)));
    into.Add(new IrDeclare(last, Field(1)));
    into.Add(new IrDeclare(step, Field(2)));
    into.Add(new IrDeclare(go, new IrConditional(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(step), new IrConst(IrType.I32, 0)),
      new IrBinary(IrBinaryOp.LessOrEqual, new IrLocalRef(counter), new IrLocalRef(last)), new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(counter), new IrLocalRef(last)))));
    IrStmt[] advance = [
      new IrAssign(go, new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(counter), new IrLocalRef(last))),
      new IrAssign(counter, new IrConditional(new IrLocalRef(go), new IrBinary(IrBinaryOp.Add, new IrLocalRef(counter), new IrLocalRef(step)), new IrLocalRef(counter)))
    ];
    this.Looped(loop.Label, into, () => this.Scoped(() => {
      var variable = this.NewLocal(loop.Variable, IrType.I32);
      this.Scope.Add(loop.Variable, new Variable(variable, false));
      var body = new List<IrStmt> { new IrDeclare(variable, new IrLocalRef(counter)) };
      body.AddRange(this.Body(loop.Body).Statements);
      return (IrStmt)new IrFor(new IrLocalRef(go), new IrBlock(body), new IrBlock(advance));
    }));
  }

  #endregion

}
