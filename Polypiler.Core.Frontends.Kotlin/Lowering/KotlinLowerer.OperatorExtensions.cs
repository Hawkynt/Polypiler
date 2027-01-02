using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The operators and infix calls of functions the program declares for a receiver (#4853). An operator is a call of the
/// function of its name (Kotlin specification, "Overloadable operators"): a member of the operand's type comes first, then an
/// extension of the program marked <c>operator</c> or <c>infix</c>, then the library's, which the lowering writes as operators of the IR.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Operators the program declares

  private const string OperatorMark = "operator";

  private const string InfixMark = "infix";

  /// <summary>The infix functions of the library the lowering reads as operators; any other is a call like one with a dot.</summary>
  private static readonly HashSet<string> _infixOperators = new(StringComparer.Ordinal) { "until", "downTo", "step", "to", "shl", "shr", "ushr", "and", "or", "xor" };

  /// <summary>The binary operators that call no function, or <c>equals</c>, which no extension replaces.</summary>
  private static readonly HashSet<string> _calllessOperators = new(StringComparer.Ordinal) { "&&", "||", "?:", "==", "!=", "===", "!==" };

  /// <summary>The extensions an operator of the program calls, the nearest first, and whether they take a receiver that may be <c>null</c>.</summary>
  private sealed record DeclaredOperator(List<Signature> Extensions, bool Nullable);

  /// <summary>What each operator asked for in the function being lowered calls: answered once, the cost of a nested expression stays small.</summary>
  private readonly Dictionary<KNode, DeclaredOperator?> _declaredOperators = new(ReferenceEqualityComparer.Instance);

  /// <summary>The names of the operators the program declares for an array or a collection, whose bodies see all of it where the library's see one element.</summary>
  private HashSet<string> _collectionOperators = [];

  /// <summary>An array read by a <c>get</c> of the program is no table: the body sees all of it.</summary>
  private void FindWhollyRead(KFile kotlin) {
    if (!this._collectionOperators.Contains("get"))
      return;

    foreach (var index in KotlinAstWalker.Descendants(kotlin).Select(pair => pair.Node).OfType<KIndex>())
      if (index.Receiver switch { KName name => name.Name, KMember member => member.Name, _ => null } is { } read)
        this._written.Add(read);
  }

  private static bool IsCollectionOperator(KFunction function)
    => function.Modifiers.Contains(OperatorMark) && function.Receiver is { Name: var type } && (type.EndsWith("Array", StringComparison.Ordinal) || type.EndsWith("Map", StringComparison.Ordinal)
      || type.EndsWith("Set", StringComparison.Ordinal) || type.EndsWith("Collection", StringComparison.Ordinal) || type == "Iterable");

  /// <summary>The function a binary operator calls, <see langword="null"/> for one that calls none or a member of every object.</summary>
  internal static string? FunctionOf(string op) => op switch {
    "in" or "!in" => "contains",
    ".." => "rangeTo",
    "..<" => "rangeUntil",
    _ => _operatorFunctions.GetValueOrDefault(op) ?? (_calllessOperators.Contains(op) ? null : op)
  };

  /// <summary>The function a sign, a <c>!</c> or a step before or after its operand calls.</summary>
  private static string UnaryFunctionOf(string op) => op switch { "-" => "unaryMinus", "+" => "unaryPlus", "++" => "inc", "--" => "dec", _ => "not" };

  /// <summary>An operator or an infix call of a function the program declares; <see langword="null"/> where it is one of the library.</summary>
  private IrExpr? OperatorOfProgram(KExpression expression, IrType? expected) {
    switch (expression) {
      case KBinary { Operator: "in" or "!in" } test:
        return this.ExtensionOperator("contains", test.Right, [test.Left], test) is { } inside ? test.Operator == "in" ? inside : Not(inside) : null;
      case KBinary binary when FunctionOf(binary.Operator) is { } name:
        if (this.ExtensionOperator(name, binary.Left, [binary.Right], binary) is { } value)
          return name == "compareTo" ? this.ComparedToZero(binary.Operator, value, binary) : value;

        return name == binary.Operator && !_infixOperators.Contains(name) || this.HasMarkedMember(binary)
          ? this.InOrder(new KCall(new KMember(binary.Left, name, false) { At = binary.At }, [binary.Right], null) { At = binary.At }, expected)
          : null;
      case KIndex index:
        return this.ExtensionOperator("get", index.Receiver, [index.Index, .. index.Rest], index);
      case KPrefix { Operator: "-" or "+" or "!" } prefix:
        return this.ExtensionOperator(UnaryFunctionOf(prefix.Operator), prefix.Operand, [], prefix);
      default:
        return null;
    }
  }

  /// <summary>Whether a range or a pair written with an operator is a call of a function of the program, and none of the library.</summary>
  private bool IsOfProgram(KBinary binary) => this.DeclaredFor(FunctionOf(binary.Operator)!, binary.Left, [binary.Right], binary) is not null || this.HasMarkedMember(binary);

  /// <summary>
  /// Whether the left operand of an infix call or a range is of a class with a method marked for it, its own or inherited,
  /// that takes the right one. The other operators of a class are read where the operators of the IR are.
  /// </summary>
  private bool HasMarkedMember(KBinary binary) {
    var name = FunctionOf(binary.Operator)!;
    if (name != binary.Operator && name is not ("rangeTo" or "rangeUntil") || !this._declaredMembers.Contains(name))
      return false;

    return this.ProbedType(binary.Left) is { } type && this.ContainerOf(Plain(type)) is { } container
      && container.Supers.Any(super => super.Methods.GetValueOrDefault(name)?.Any(method => method.Declaration.Modifiers.Contains(MarkOf(binary, name))) == true)
      && this.HasMethod(container, name, OperatorCallOf(name, binary.Left, [binary.Right], binary));
  }

  /// <summary>The modifier the function of an operator at a node has to have.</summary>
  private static string MarkOf(KNode at, string name) => at is KBinary { Operator: var op } && op == name ? InfixMark : OperatorMark;

  /// <summary>
  /// The entries of <c>mapOf</c> where a <c>to</c> among them is the program's: the pair it gives, with everything around it, evaluated
  /// here in its order and read by its two properties; the arguments themselves where every <c>to</c> is the library's.
  /// </summary>
  private IReadOnlyList<KExpression> WithHeldPairs(IReadOnlyList<KExpression> arguments) {
    bool IsDeclared(KExpression argument) => argument is KBinary { Operator: "to" } pair && this.IsOfProgram(pair);
    KExpression Held(KExpression part) => this.IsSettled(part) ? part : this.HeldAs(this.Expression(part, null), "entry", part);
    return !arguments.Any(IsDeclared) ? arguments : [.. arguments.Select(argument => {
      if (IsDeclared(argument)) {
        var pair = this.HeldAs(this.Expression(argument, null), "entry", argument);
        return new KBinary(new KMember(pair, "first", false) { At = argument.At }, "to", new KMember(pair, "second", false) { At = argument.At }) { At = argument.At };
      }

      return argument switch {
        KBinary { Operator: "to" } pair => pair with { Left = Held(pair.Left), Right = Held(pair.Right) },
        KCall { Callee: KName { Name: "Pair" }, Arguments: [var key, var value] } made => made with { Arguments = [Held(key), Held(value)] },
        _ => argument
      };
    })];
  }

  private static KCall OperatorCallOf(string name, KExpression receiver, IReadOnlyList<KExpression> operands, KNode at)
    => new(new KMember(receiver, name, false) { At = at.At }, operands, null) { At = at.At };

  /// <summary>The call of an extension of the program an operator at a node means, its receiver evaluated before its operands; <see langword="null"/> where it means none.</summary>
  private IrExpr? ExtensionOperator(string name, KExpression receiver, IReadOnlyList<KExpression> operands, KNode at) {
    if (this.DeclaredFor(name, receiver, operands, at) is not { } declared)
      return null;

    var value = this.Expression(receiver, null);
    return this.UserCall(name, declared.Extensions, OperatorCallOf(name, receiver, operands, at), declared.Nullable ? value : this.Value(value));
  }

  /// <summary>The extensions of the program an operator at a node calls, found by lowering its operands for nothing else; <see langword="null"/> where it calls none.</summary>
  private DeclaredOperator? DeclaredFor(string name, KExpression receiver, IReadOnlyList<KExpression> operands, KNode at) {
    if (!this._extensions.ContainsKey(name))
      return null;

    if (this._declaredOperators.TryGetValue(at, out var known))
      return known;

    var holds = false;
    IrType? type = null;
    if (this.Lowers(() => {
      var value = this.Expression(receiver, null);
      holds = value.Type.IsOptional && this.SurelyHolds(receiver, value, cast: true);
      type = value.Type;
      return value;
    }))
      known = this.DeclaredFor(type!, holds, name, MarkOf(at, name), OperatorCallOf(name, receiver, operands, at));

    return this._declaredOperators[at] = known;
  }

  /// <summary>The extensions a call of an operator's function means of a value of a type, which may be <c>null</c> where nothing proves that it <paramref name="holds"/> one.</summary>
  private DeclaredOperator? DeclaredFor(IrType type, bool holds, string name, string mark, KCall call)
    => type.IsOptional && !holds && this.MarkedExtensions(type, name, mark, call) is { } nullable ? new(nullable, true)
      : this.MarkedExtensions(Plain(type), name, mark, call) is { } extensions ? new(extensions, false)
      : null;

  /// <summary>
  /// The extensions of a name that take the operands of an operator and are marked for one; <see langword="null"/> where there
  /// is none or a member of the type comes before them. kotlinc passes one without the mark over and takes the library's.
  /// </summary>
  private List<Signature>? MarkedExtensions(IrType type, string name, string mark, KCall call) {
    if (type.IsCollection && type.Order == MapOrder.JavaHash) {
      // Its type in the IR is another one than that of the receiver, which is in the order of insertion.
      var ordered = type.Kind == IrTypeKind.Map ? IrType.Map(type.Key!, type.Element!, MapOrder.Insertion) : IrType.Set(type.Element!, MapOrder.Insertion);
      return this.MarkedExtensions(ordered, name, mark, call) is null ? null
        : throw Refuse(KotlinFrontend.Function, call, $"the operator '{name}' the program declares for a {(type.Kind == IrTypeKind.Map ? "Map" : "Set")}, called on one in the JVM's order of hashes, is outside the imported subset");
    }

    if (this.ContainerOf(type) is { } container && this.HasMethod(container, name, call) || this.IsOperatorOfLibraryClass(type, name, call))
      return null;

    var marked = this.DeclaredExtension(type, name, call)?.Where(extension => extension.Declaration.Modifiers.Contains(mark) && this.Takes(extension, call)).ToList();
    if (marked is not { Count: > 0 })
      return null;

    return name is "plus" or "minus" && _mutableCollections.Contains(marked[0].Declaration.Receiver!.Name)
      ? throw Refuse(KotlinFrontend.Function, call, $"the operator '{name}' the program declares for a {marked[0].Declaration.Receiver!.Name} is outside the imported subset: of a read-only collection Kotlin calls the library's, and the type does not tell which the value is")
      : marked;
  }

  /// <summary>Whether an operator is a member of a class of the library, which an extension does not replace: the element of a <c>StringBuilder</c> or a buffer, the order of enum entries and files.</summary>
  private bool IsOperatorOfLibraryClass(IrType type, string name, KCall call) => name switch {
    "get" => this.IsJavaProperties(type) || (this.IsStringBuilder(type) || this.IsByteBuffer(type) || this.IsBufferView(type)) && call.Arguments is [var index] && this.Fits(index, IrType.I32),
    "compareTo" => type.IsEnum || this.IsJavaFile(type) || this.IsCharset(type) || this.IsByteBuffer(type) || this.IsBufferView(type),
    "contains" => this.ProgressionElement(type) is { } element && call.Arguments is [var value] && this.Fits(value, element),
    _ => false
  };

  /// <summary>A comparison as the sign of what its <c>compareTo</c> gives.</summary>
  private IrExpr ComparedToZero(string op, IrExpr compared, KNode at) => compared.Type == IrType.I32
    ? new IrBinary(Comparison(op), compared, new IrConst(IrType.I32, 0))
    : throw Refuse(KotlinFrontend.Function, at, $"a compareTo that gives {this.An(compared)}, where Kotlin's comparison needs an Int");

  /// <summary>A value already lowered, such as the subject of a <c>when</c>, as an operand of an operator.</summary>
  private KName OperandOf(IrExpr value, KNode at) {
    if (value is not IrLocalRef { Local: var held })
      return this.HeldAs(value, "operand", at);

    var key = $"operand@{++this._functionValues}";
    this.Scope.Add(key, new Variable(held, false));
    return new KName(key) { At = at.At };
  }

  /// <summary><c>in range</c> of a <c>when</c> whose range has a <c>contains</c> of its class or of the program; <see langword="null"/> where it has none.</summary>
  private IrExpr? SubjectIn(KWhenRange range, IrExpr subject)
    => (this._extensions.ContainsKey("contains") ? this.ExtensionOperator("contains", range.Range, [this.OperandOf(subject, range)], range) : null)
      ?? this.OperatorContains(range.Range, subject, range);

  /// <summary><c>a op= b</c> of a value already read, where the program declares the operator for it; <see langword="null"/> where it does not.</summary>
  private IrExpr? ExtensionCompound(string op, IrExpr current, KExpression value, IrType type, KNode at) {
    if (_operatorFunctions.GetValueOrDefault(op) is not { } name || !this._extensions.ContainsKey(name))
      return null;

    var holds = current.Type.IsOptional && at is KAssignment { Target: var target } && this.SurelyHolds(target, current, cast: true);
    var call = OperatorCallOf(name, new KName("") { At = at.At }, [value], at);
    return this.DeclaredFor(current.Type, holds, name, OperatorMark, call) is { } declared
      ? this.Coerce(this.UserCall(name, declared.Extensions, call, declared.Nullable ? current : this.Value(current)), type, at)
      : null;
  }

  /// <summary>
  /// An assignment that calls a function the program declares for a receiver: <c>a += b</c> its <c>plusAssign</c>, or for a
  /// <c>var</c> of a collection its <c>plus</c>, whose result is assigned; <c>a[i] = b</c> its <c>set</c>, and <c>a[i] += b</c> its
  /// <c>get</c>, the operator and its <c>set</c> on a receiver and indices evaluated once. Whether it does.
  /// </summary>
  private bool ExtensionAssignment(KAssignment assignment, string? op, List<IrStmt> into) {
    if (op is not null && _operatorFunctions.GetValueOrDefault(op) is { } name) {
      if (this.ExtensionOperator(name + "Assign", assignment.Target, [assignment.Value], assignment) is { } assigned) {
        this.Flush(into);
        into.Add(new IrExprStmt(assigned));
        return true;
      }

      if (this._extensions.ContainsKey(name) && assignment.Target is KName or KMember && this.ProbedType(assignment.Target) is { IsCollection: true }) {
        var combined = new KBinary(assignment.Target, op, assignment.Value) { At = assignment.At };
        // The library's plusAssign takes a mutable collection a val holds; only a var is given what plus makes.
        if (assignment.Target is KName { Name: var target } && this.Scope.Find(target) is { Mutable: false } || this.DeclaredFor(name, combined.Left, [combined.Right], combined) is null)
          return false;

        if (assignment.Target is not KName { Name: var local } || this.Scope.Find(local) is null)
          throw Refuse(KotlinFrontend.Memory, assignment, $"'{assignment.Operator}' of a property of a collection, for which the program declares the operator '{name}', is outside the imported subset: write the assignment out");

        this.Assignment(new KAssignment(assignment.Target, "=", combined) { At = assignment.At }, into);
        return true;
      }
    }

    if (assignment.Target is not KIndex index || !this.StoresByExtension(index, assignment.Value))
      return false;

    if (op is not null) {
      var element = this.HeldElement(index);
      this.Assignment(new KAssignment(element, "=", new KBinary(element, op, assignment.Value) { At = assignment.At }) { At = assignment.At }, into);
      return true;
    }

    // An element only read by the program's get is stored as the library or the class does.
    if (this.ExtensionOperator("set", index.Receiver, [index.Index, .. index.Rest, assignment.Value], assignment) is not { } stored)
      return false;

    this.Flush(into);
    into.Add(new IrExprStmt(stored));
    return true;
  }

  /// <summary>Whether the program declares the <c>get</c> or the <c>set</c> of an element that a value is stored in.</summary>
  private bool StoresByExtension(KIndex index, KExpression value)
    => this.DeclaredFor("get", index.Receiver, [index.Index, .. index.Rest], index) is not null
      || this._extensions.ContainsKey("set") && this.DeclaredFor("set", index.Receiver, [index.Index, .. index.Rest, value], value) is not null;

  /// <summary>An element whose receiver and indices are evaluated here, once.</summary>
  private KIndex HeldElement(KIndex index)
    => new(this.HeldAs(this.Value(this.Expression(index.Receiver, null)), "receiver", index), this.HeldAs(this.Expression(index.Index, null), "index", index)) {
      At = index.At, Rest = [.. index.Rest.Select(other => this.HeldAs(this.Expression(other, null), "index", index))]
    };

  /// <summary>The place a step before or after it changes, and whether it goes up.</summary>
  private static KExpression Stepped(KExpression step, out bool increment) {
    var (place, op) = step is KPostfix postfix ? (postfix.Operand, postfix.Operator) : (((KPrefix)step).Operand, ((KPrefix)step).Operator);
    increment = op == "++";
    return place;
  }

  /// <summary>Whether <c>a++</c> or <c>--a</c> calls a function: an <c>inc</c> or <c>dec</c> of the program or of the class of the place, or a <c>get</c> of the program that reads it.</summary>
  private bool StepsByCall(KExpression place, bool increment) {
    var name = UnaryFunctionOf(increment ? "++" : "--");
    return this.DeclaredFor(name, place, [], place) is not null
      || place is KIndex index && this.StoresByExtension(index, new KInteger(1, false, false) { At = index.At })
      || this._declaredMembers.Contains(name) && this.ProbedType(place) is { } type && this.OperatorOf(type, name, 0, place) is not null;
  }

  /// <summary>
  /// <c>a++</c>, <c>--a</c> of a place whose step is a call: its value read once, <c>inc</c> or <c>dec</c> of it, or 1 more or less
  /// of a number, and the store; the value it had for the postfix form, the one it has for the prefix form.
  /// </summary>
  private IrExpr StepByCall(KExpression target, bool increment, bool postfix) {
    KExpression place = target switch {
      KIndex index => this.HeldElement(index),
      KMember member when !this.IsSettled(member.Receiver) => member with { Receiver = this.HeldAs(this.Value(this.Expression(member.Receiver, null)), "receiver", member) },
      _ => target
    };
    var old = this.HeldAs(this.Expression(place, null), "old", target);
    var name = UnaryFunctionOf(increment ? "++" : "--");
    var value = this.Expression(old, null);
    var next = this.HeldAs(this.ExtensionOperator(name, old, [], old)
      ?? (this.OperatorOf(value.Type, name, 0, target) is { } method ? this.OperatorCall(method, value, [], target)
        : this.Expression(new KBinary(old, increment ? "+" : "-", new KInteger(1, false, false) { At = target.At }) { At = target.At }, null)), "next", target);
    var statements = new List<IrStmt>();
    this.Assignment(new KAssignment(place, "=", next) { At = target.At }, statements);
    this._pending.AddRange(statements);
    return this.Expression(postfix ? old : next, null);
  }

  /// <summary><c>componentN()</c> the program declares for a value taken apart; <see langword="null"/> where it declares none or the type has one.</summary>
  private IrExpr? ExtensionComponent(IrExpr whole, int index, KNode at) {
    var name = $"component{index + 1}";
    if (!this._extensions.ContainsKey(name) || this.ContainerOf(whole.Type) is { } container && this.IsTuple(container) && index < container.Fields.Count)
      return null;

    var call = OperatorCallOf(name, new KName("") { At = at.At }, [], at);
    return this.DeclaredFor(whole.Type, false, name, OperatorMark, call) is { } declared
      ? this.UserCall(name, declared.Extensions, call, declared.Nullable ? whole : this.Value(whole)) : null;
  }

  #endregion

}
