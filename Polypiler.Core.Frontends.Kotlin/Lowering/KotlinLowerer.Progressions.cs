using System.Collections.Generic;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Kotlin's integer progressions as values (#2552): <c>IntRange</c> and <c>IntProgression</c> are one
/// class of the module, <c>LongRange</c> and <c>LongProgression</c> another (#4328), with <c>first</c>, <c>last</c> and <c>step</c>, made as the standard library makes
/// them - <c>last</c> moved onto the last element the step reaches - and looped from <c>first</c> to
/// <c>last</c> without passing it, so that no counter overflows.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Progressions

  /// <summary>The classes of the progressions, of <c>Int</c> and of <c>Long</c> (#4328), each made at the first use.</summary>
  private readonly Dictionary<IrTypeKind, Container> _progressions = [];

  /// <summary>The element of the progression a type name names: <c>Int</c>, <c>Long</c>, or <see langword="null"/> for any other name.</summary>
  private static IrType? ProgressionElementNamed(string name) => name switch {
    "IntProgression" or "IntRange" or "kotlin.ranges.IntProgression" or "kotlin.ranges.IntRange" => IrType.I32,
    "LongProgression" or "LongRange" or "kotlin.ranges.LongProgression" or "kotlin.ranges.LongRange" => IrType.I64,
    _ => null
  };

  /// <summary>Whether a type is one of the classes of the progressions.</summary>
  private bool IsProgression(IrType type) => this.ProgressionElement(type) is not null;

  /// <summary>The element of a progression type, <see langword="null"/> where the type is none.</summary>
  private IrType? ProgressionElement(IrType type) {
    foreach (var (kind, made) in this._progressions)
      if (type == IrType.Object(made.Type!))
        return kind == IrTypeKind.I64 ? IrType.I64 : IrType.I32;

    return null;
  }

  /// <summary>The key of a helper of the progressions of an element: the Long ones apart from the Int ones.</summary>
  private static string ProgressionKey(IrType element, string key) => element == IrType.I64 ? "long " + key : key;

  private static IrConst Number(IrType element, long value) => new(element, value);

  /// <summary>The class of the progressions of an element: three properties and a constructor that stores them.</summary>
  private Container Progression(KNode at, IrType element) {
    if (this._progressions.TryGetValue(element.Kind, out var made))
      return made;

    var name = element == IrType.I64 ? "LongProgression" : "IntProgression";
    var spelled = element == IrType.I64 ? "Long" : "Int";
    var container = new Container(name, this._file);
    string[] names = ["first", "last", "step"];
    var parameters = new List<KClassParameter>();
    foreach (var field in names)
      parameters.Add(new KClassParameter(field, "val", new KTypeRef(spelled, [], false) { At = at.At }, null) { At = at.At });

    container.Class = new KClass(name, [], parameters, [], [], []) { At = at.At };
    container.Type = new IrClassType(this.TakeName(name)) { IsSealed = true };
    foreach (var field in names)
      this.AddMember(container, field, element, false, false, false, at);

    container.Type.Define(container.Fields);
    var creator = new IrConstructor(this.TakeName(container.Type.Name + ".ctor"));
    container.Type.DefineMembers([creator], [], container.IrProperties, []);
    var self = new IrLocal("this", IrType.Object(container.Type));
    var values = new List<IrLocal>();
    var stores = new List<IrStmt>();
    for (var index = 0; index < names.Length; ++index) {
      values.Add(new IrLocal(names[index], element));
      stores.Add(new IrFieldStore(new IrLocalRef(self), container.Fields[index], new IrLocalRef(values[index])));
    }

    this._tupleConstructors.Add(new IrFunction(creator.Function, true, IrType.Void, [self, .. values], [], new IrBlock(stores)));
    this.Register(container);
    return this._progressions[element.Kind] = container;
  }

  /// <summary>The class of the progressions of the element of a progression type.</summary>
  private Container ProgressionOf(IrType type, KNode at) => this.Progression(at, this.ProgressionElement(type)!);

  /// <summary>
  /// A range written as a value: <c>a..b</c>, <c>a until b</c>, <c>a ..&lt; b</c>, <c>a downTo b</c>, <c>p step s</c>; a
  /// <c>LongProgression</c> where either end is a <c>Long</c> (#4328), as Kotlin's <c>Long.rangeTo(Int)</c> and <c>Int.rangeTo(Long)</c> make one.
  /// </summary>
  private IrExpr ProgressionValue(KBinary binary) {
    if (binary.Operator == "step") {
      var progression = this.Expression(binary.Left, null);
      if (this.ProgressionElement(progression.Type) is not { } stepped)
        throw Refuse(KotlinFrontend.Type, binary.Left, $"a progression of a {Spelled(progression.Type)} is outside the imported subset: an IntProgression and a LongProgression are in it");

      var step = this.Coerce(this.Expression(binary.Right, stepped), stepped, binary.Right);
      return new IrCall(this.SteppedHelper(binary, stepped), progression.Type, [progression, step]);
    }

    var first = this.Value(this.Expression(binary.Left, null));
    var end = this.Value(this.Expression(binary.Right, first.Type == IrType.I64 ? IrType.I64 : IrType.I32));
    var element = first.Type == IrType.I64 || end.Type == IrType.I64 ? IrType.I64 : IrType.I32;
    bool Fits(IrExpr side) => (side.Type == IrType.I32 || side.Type == element) && !this.IsChar(side);
    if (!Fits(first) || !Fits(end))
      throw Refuse(KotlinFrontend.Type, binary, $"a range from a {Spelled(first.Type)} to a {Spelled(end.Type)} as a value is outside the imported subset: an IntRange and a LongRange are in it");

    first = Widen(first, element);
    end = Widen(end, element);
    var type = this.ProgressionType(binary, element);
    return binary.Operator switch {
      ".." => new IrCall(this.ProgressionHelper(binary, element), type, [first, end, Number(element, 1)]),
      "downTo" => new IrCall(this.ProgressionHelper(binary, element), type, [first, end, Number(element, -1)]),
      _ => new IrCall(this.UntilHelper(binary, element), type, [first, end])
    };
  }

  private IrType ProgressionType(KNode at, IrType element) => IrType.Object(this.Progression(at, element).Type!);

  private IrType ProgressionType(KNode at) => this.ProgressionType(at, IrType.I32);

  private IrExpr NewProgression(KNode at, IrType element, IrExpr first, IrExpr last, IrExpr step) {
    var type = this.Progression(at, element).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [first, last, step]);
  }

  /// <summary>
  /// <c>IntProgression.fromClosedRange(first, last, step)</c> and <c>LongProgression</c>'s: the progression whose last element is
  /// the last one the step reaches from <c>first</c> without passing <c>last</c>, as the standard
  /// library's <c>getProgressionLastElement</c> computes it with remainders that cannot overflow.
  /// </summary>
  private string ProgressionHelper(KNode at, IrType element) {
    var type = this.ProgressionType(at, element);
    return this.Helper(ProgressionKey(element, "progression"), type, [new IrLocal("first", element), new IrLocal("last", element), new IrLocal("step", element)], parameters => {
      IrExpr First() => new IrLocalRef(parameters[0]);
      IrExpr Last() => new IrLocalRef(parameters[1]);
      IrExpr Step() => new IrLocalRef(parameters[2]);
      IrExpr Mod(IrExpr value, IrExpr by) {
        var remainder = new IrBinary(IrBinaryOp.Remainder, value, by);
        return new IrConditional(new IrBinary(IrBinaryOp.Less, remainder, Number(element, 0)), new IrBinary(IrBinaryOp.Add, remainder, by), remainder);
      }

      IrExpr Difference(IrExpr a, IrExpr b, IrExpr by) => Mod(new IrBinary(IrBinaryOp.Subtract, Mod(a, by), Mod(b, by)), by);
      var end = new IrLocal("end", element);
      var negated = new IrUnary(IrUnaryOp.Negate, Step());
      var upward = new IrIf(new IrBinary(IrBinaryOp.Less, First(), Last()),
        new IrBlock([new IrAssign(end, new IrBinary(IrBinaryOp.Subtract, Last(), Difference(Last(), First(), Step())))]), null);
      var downward = new IrIf(new IrBinary(IrBinaryOp.Greater, First(), Last()),
        new IrBlock([new IrAssign(end, new IrBinary(IrBinaryOp.Add, Last(), Difference(First(), Last(), negated)))]), null);
      return [
        new IrDeclare(end, Last()),
        new IrIf(new IrBinary(IrBinaryOp.Greater, Step(), Number(element, 0)), new IrBlock([upward]), new IrBlock([downward])),
        new IrReturn(this.NewProgression(at, element, First(), new IrLocalRef(end), Step()))
      ];
    });
  }

  /// <summary><c>a until b</c>: <c>a..b - 1</c>, and empty where <c>b</c> is the least value of the element, below which nothing is.</summary>
  private string UntilHelper(KNode at, IrType element) {
    var progression = this.ProgressionHelper(at, element);
    var type = this.ProgressionType(at, element);
    var least = element == IrType.I64 ? long.MinValue : int.MinValue;
    return this.Helper(ProgressionKey(element, "until"), type, [new IrLocal("first", element), new IrLocal("end", element)], parameters => [
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(parameters[1]), Number(element, least)),
        new IrBlock([new IrReturn(this.NewProgression(at, element, Number(element, 1), Number(element, 0), Number(element, 1)))]), null),
      new IrReturn(new IrCall(progression, type, [new IrLocalRef(parameters[0]), new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(parameters[1]), Number(element, 1)), Number(element, 1)]))
    ]);
  }

  /// <summary><c>p step s</c>: the progression over the same elements by <c>s</c> in its direction; a step that is not positive throws <c>IllegalArgumentException</c>.</summary>
  private string SteppedHelper(KNode at, IrType element) {
    var progression = this.ProgressionHelper(at, element);
    var container = this.Progression(at, element);
    var type = this.ProgressionType(at, element);
    return this.Helper(ProgressionKey(element, "step"), type, [new IrLocal("progression", type), new IrLocal("step", element)], parameters => {
      IrExpr Field(int index) => new IrFieldLoad(new IrLocalRef(parameters[0]), container.Fields[index]);
      IrExpr step = new IrLocalRef(parameters[1]);
      var message = Concat(Concat(new IrStrConst("Step must be positive, was: "), new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [step])), new IrStrConst("."));
      return [
        new IrIf(new IrBinary(IrBinaryOp.LessOrEqual, step, Number(element, 0)), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArgumentException, message))]), null),
        new IrReturn(new IrCall(progression, type, [Field(0), Field(1),
          new IrConditional(new IrBinary(IrBinaryOp.Greater, Field(2), Number(element, 0)), step, new IrUnary(IrUnaryOp.Negate, step))]))
      ];
    });
  }

  /// <summary>
  /// <c>x in p</c> of a progression value (#2922): whether <c>x</c> is one of the elements the progression
  /// steps on - between <c>first</c> and <c>last</c> in the direction of the step, at a whole number of
  /// steps from <c>first</c>, measured in <c>Long</c> for an <c>IntProgression</c> and in <c>ULong</c> for a
  /// <c>LongProgression</c> (#4328), so that no difference overflows. An empty progression contains nothing.
  /// A <c>Long</c> in an <c>IntRange</c> is the standard library's <c>ClosedRange&lt;Int&gt;.contains(Long)</c>:
  /// between the ends; an <c>Int</c>, a <c>Short</c> or a <c>Byte</c> in a <c>LongProgression</c> is widened. A nullable
  /// element that holds <c>null</c> is in no progression, as <c>contains(element: Int?)</c> says.
  /// </summary>
  /// <param name="stepped">Whether the progression is written in place with a step: an <c>IntProgression</c>, no <c>ClosedRange&lt;Int&gt;</c>, so a <c>Long</c> in it is no Kotlin.</param>
  private IrExpr ProgressionContains(IrExpr progression, IrExpr value, KNode at, bool stepped = false) {
    var of = this.ProgressionElement(progression.Type)!;
    var container = this.ProgressionOf(progression.Type, at);
    if (value.Type is { IsOptional: true, Underlying: { IsInteger: true } underlying } && !this.IsChar(value)) {
      var optional = this.Helper(ProgressionKey(of, $"progression contains nullable {underlying}"), IrType.Bool, [new IrLocal("progression", progression.Type), new IrLocal("value", value.Type)], parameters => [
        new IrIf(new IrIsNone(new IrLocalRef(parameters[1])), new IrBlock([new IrReturn(new IrConst(IrType.Bool, 0))]), null),
        new IrReturn(this.ProgressionContains(new IrLocalRef(parameters[0]), new IrUnwrap(new IrLocalRef(parameters[1])) { IsTested = true }, at, stepped))
      ]);
      return new IrCall(optional, IrType.Bool, [progression, value]);
    }

    var element = this.Value(value);
    if (of == IrType.I32 && element.Type == IrType.I64 && !stepped) {
      var ends = this.Helper("progression contains long", IrType.Bool, [new IrLocal("progression", progression.Type), new IrLocal("value", IrType.I64)], parameters => {
        IrExpr End(int index) => new IrConvert(IrType.I64, new IrFieldLoad(new IrLocalRef(parameters[0]), container.Fields[index]));
        IrExpr x = new IrLocalRef(parameters[1]);
        return [new IrReturn(new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.LessOrEqual, End(0), x), new IrBinary(IrBinaryOp.LessOrEqual, x, End(1))))];
      });
      return new IrCall(ends, IrType.Bool, [progression, element]);
    }

    if (of == IrType.I64 && element.Type is { IsInteger: true, IsSigned: true } && !this.IsChar(element))
      element = Widen(element, IrType.I64);

    if (element.Type != of || this.IsChar(element))
      throw Refuse(KotlinFrontend.Type, at, $"an in test of a {Spelled(element.Type)} in an {(of == IrType.I64 ? "LongProgression" : "IntProgression")} is outside the imported subset");

    var wide = of == IrType.I64 ? IrType.U64 : IrType.I64;
    var helper = this.Helper(ProgressionKey(of, "progression contains"), IrType.Bool, [new IrLocal("progression", progression.Type), new IrLocal("value", of)], parameters => {
      IrExpr Field(int index) => new IrFieldLoad(new IrLocalRef(parameters[0]), container.Fields[index]);
      IrExpr Wide(IrExpr number) => new IrConvert(wide, number);
      IrExpr x = new IrLocalRef(parameters[1]);
      IrExpr Steps(IrExpr from, IrExpr to, IrExpr by) => new IrBinary(IrBinaryOp.Equal,
        new IrBinary(IrBinaryOp.Remainder, new IrBinary(IrBinaryOp.Subtract, Wide(to), Wide(from)), by), new IrConst(wide, 0));
      IrExpr upward = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.LogicalAnd,
        new IrBinary(IrBinaryOp.LessOrEqual, Field(0), x), new IrBinary(IrBinaryOp.LessOrEqual, x, Field(1))), Steps(Field(0), x, Wide(Field(2))));
      IrExpr downward = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.LogicalAnd,
        new IrBinary(IrBinaryOp.LessOrEqual, Field(1), x), new IrBinary(IrBinaryOp.LessOrEqual, x, Field(0))), Steps(x, Field(0), Wide(new IrUnary(IrUnaryOp.Negate, Field(2)))));
      return [new IrReturn(new IrConditional(new IrBinary(IrBinaryOp.Greater, Field(2), Number(of, 0)), upward, downward))];
    });
    return new IrCall(helper, IrType.Bool, [progression, element]);
  }

  /// <summary>
  /// <c>xs.indices</c> of a list, a set, a string or an array (#3394): the <c>IntRange</c> <c>0..size - 1</c>, made once
  /// where it is read, so that elements added later do not widen it.
  /// </summary>
  private IrExpr Indices(IrExpr size, KNode at) => new IrCall(this.UntilHelper(at, IrType.I32), this.ProgressionType(at), [new IrConst(IrType.I32, 0), size]);

  /// <summary>
  /// A function of a progression the standard library gives every <c>IntProgression</c> and <c>LongProgression</c> (#3394, #4328): <c>reversed()</c>,
  /// <c>toList()</c>, <c>count()</c> and <c>contains(x)</c>, the last as <c>x in p</c> (#2922); <see langword="null"/> for any other.
  /// </summary>
  private IrExpr? ProgressionCall(IrExpr progression, KMember member, KCall call) {
    if (call.Trailing is not null)
      return null;

    var element = this.ProgressionElement(progression.Type)!;
    switch (member.Name, call.Arguments) {
      case ("reversed", []): {
        var container = this.ProgressionOf(progression.Type, call);
        var value = this.Once(progression, "progression");
        IrExpr Field(int index) => new IrFieldLoad(value, container.Fields[index]);
        return new IrCall(this.ProgressionHelper(call, element), progression.Type, [Field(1), Field(0), new IrUnary(IrUnaryOp.Negate, Field(2))]);
      }
      case ("toList", []):
        return new IrCall(this.ProgressionList(call, element), IrType.List(element), [progression]);
      case ("count", []):
        return new IrCall(this.ProgressionCount(call, element), IrType.I32, [progression]);
      case ("contains", [var argument and not KNamedArgument]):
        return this.Expression(argument, element) is { Type: var type } held && (type.IsOptional ? type.Underlying! : type) is { IsInteger: true, IsSigned: true } && !this.IsChar(held)
          ? this.ProgressionContains(progression, held, call)
          : null;
      default:
        return null;
    }
  }

  /// <summary><c>p.toList()</c>: the elements from <c>first</c> to <c>last</c> by <c>step</c>, counted as <see cref="ProgressionFor"/> counts them.</summary>
  private string ProgressionList(KNode at, IrType element) {
    var container = this.Progression(at, element);
    var type = this.ProgressionType(at, element);
    return this.Helper(ProgressionKey(element, "progression list"), IrType.List(element), [new IrLocal("progression", type)], parameters => {
      IrExpr Field(int index) => new IrFieldLoad(new IrLocalRef(parameters[0]), container.Fields[index]);
      var list = new IrLocal("list", IrType.List(element));
      var (counter, last, step, go) = (new IrLocal("counter", element), new IrLocal("last", element), new IrLocal("step", element), new IrLocal("more", IrType.Bool));
      return [
        new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])),
        new IrDeclare(counter, Field(0)),
        new IrDeclare(last, Field(1)),
        new IrDeclare(step, Field(2)),
        new IrDeclare(go, new IrConditional(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(step), Number(element, 0)),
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
  /// <c>p.count()</c>: <c>(last - first) / step + 1</c> where the progression has elements - in Long for an <c>IntProgression</c>, in
  /// ULong for a <c>LongProgression</c>, whose ends may lie the whole range of Long apart - and the standard library's
  /// <c>ArithmeticException</c> "Count overflow has happened." where they are more than an Int counts.
  /// </summary>
  private string ProgressionCount(KNode at, IrType element) {
    var container = this.Progression(at, element);
    var type = this.ProgressionType(at, element);
    var wide = element == IrType.I64 ? IrType.U64 : IrType.I64;
    return this.Helper(ProgressionKey(element, "progression count"), IrType.I32, [new IrLocal("progression", type)], parameters => {
      IrExpr Field(int index) => new IrFieldLoad(new IrLocalRef(parameters[0]), container.Fields[index]);
      IrExpr Wide(IrExpr value) => new IrConvert(wide, value);
      var upward = new IrBinary(IrBinaryOp.Greater, Field(2), Number(element, 0));
      var span = new IrConditional(upward, new IrBinary(IrBinaryOp.Subtract, Wide(Field(1)), Wide(Field(0))), new IrBinary(IrBinaryOp.Subtract, Wide(Field(0)), Wide(Field(1))));
      var by = new IrConditional(new IrBinary(IrBinaryOp.Greater, Field(2), Number(element, 0)), Wide(Field(2)), Wide(new IrUnary(IrUnaryOp.Negate, Field(2))));
      var steps = new IrLocal("steps", wide);
      return [
        new IrIf(this.ProgressionEmpty(new IrLocalRef(parameters[0])), new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]), null),
        new IrDeclare(steps, new IrBinary(IrBinaryOp.Divide, span, by)),
        new IrIf(new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(steps), new IrConst(wide, int.MaxValue)),
          new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArithmeticException, "Count overflow has happened."))]), null),
        new IrReturn(new IrBinary(IrBinaryOp.Add, new IrConvert(IrType.I32, new IrLocalRef(steps)), new IrConst(IrType.I32, 1)))
      ];
    });
  }


  /// <summary><c>p.isEmpty()</c>: no element, as the direction of the step says.</summary>
  private IrExpr ProgressionEmpty(IrExpr progression) {
    var element = this.ProgressionElement(progression.Type)!;
    var container = this._progressions[element.Kind];
    var value = this.Once(progression, "progression");
    IrExpr Field(int index) => new IrFieldLoad(value, container.Fields[index]);
    return new IrConditional(new IrBinary(IrBinaryOp.Greater, Field(2), Number(element, 0)),
      new IrBinary(IrBinaryOp.Greater, Field(0), Field(1)), new IrBinary(IrBinaryOp.Less, Field(0), Field(1)));
  }

  /// <summary><c>p == q</c> of progressions: both empty, or the same first, last and step, as <c>IntProgression.equals</c> and <c>LongProgression.equals</c> compare.</summary>
  private string ProgressionEquals(KNode at, IrType type) {
    var element = this.ProgressionElement(type)!;
    var container = this.Progression(at, element);
    return this.Helper(ProgressionKey(element, "progression equals"), IrType.Bool, [new IrLocal("a", type), new IrLocal("b", type)], parameters => {
      IrExpr Field(int which, int index) => new IrFieldLoad(new IrLocalRef(parameters[which]), container.Fields[index]);
      IrExpr Empty(int which) => new IrConditional(new IrBinary(IrBinaryOp.Greater, Field(which, 2), Number(element, 0)),
        new IrBinary(IrBinaryOp.Greater, Field(which, 0), Field(which, 1)), new IrBinary(IrBinaryOp.Less, Field(which, 0), Field(which, 1)));
      IrExpr Same(int index) => new IrBinary(IrBinaryOp.Equal, Field(0, index), Field(1, index));
      return [new IrReturn(new IrBinary(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.LogicalAnd, Empty(0), Empty(1)),
        new IrBinary(IrBinaryOp.LogicalAnd, Same(0), new IrBinary(IrBinaryOp.LogicalAnd, Same(1), Same(2)))))];
    });
  }

  /// <summary>
  /// <c>for (x in p)</c> over a progression value: from <c>first</c>, while not past <c>last</c> in the
  /// direction of the step, the counter compared with <c>last</c> before it steps, so that it never
  /// steps past it.
  /// </summary>
  private void ProgressionFor(KFor loop, IrExpr progression, List<IrStmt> into) {
    var element = this.ProgressionElement(progression.Type)!;
    var container = this._progressions[element.Kind];
    var value = this.Once(progression, "progression");
    this.Flush(into);
    IrExpr Field(int index) => new IrFieldLoad(value, container.Fields[index]);
    var counter = this.NewLocal("counter", element);
    var last = this.NewLocal("last", element);
    var step = this.NewLocal("step", element);
    var go = this.NewLocal("more", IrType.Bool);
    into.Add(new IrDeclare(counter, Field(0)));
    into.Add(new IrDeclare(last, Field(1)));
    into.Add(new IrDeclare(step, Field(2)));
    into.Add(new IrDeclare(go, new IrConditional(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(step), Number(element, 0)),
      new IrBinary(IrBinaryOp.LessOrEqual, new IrLocalRef(counter), new IrLocalRef(last)), new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(counter), new IrLocalRef(last)))));
    IrStmt[] advance = [
      new IrAssign(go, new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(counter), new IrLocalRef(last))),
      new IrAssign(counter, new IrConditional(new IrLocalRef(go), new IrBinary(IrBinaryOp.Add, new IrLocalRef(counter), new IrLocalRef(step)), new IrLocalRef(counter)))
    ];
    this.Looped(loop.Label, into, () => this.Scoped(() => {
      var variable = this.NewLocal(loop.Variable, element);
      this.Scope.Add(loop.Variable, new Variable(variable, false));
      var body = new List<IrStmt> { new IrDeclare(variable, new IrLocalRef(counter)) };
      body.AddRange(this.Body(loop.Body).Statements);
      return (IrStmt)new IrFor(new IrLocalRef(go), new IrBlock(body), new IrBlock(advance));
    }));
  }

  #endregion

}
