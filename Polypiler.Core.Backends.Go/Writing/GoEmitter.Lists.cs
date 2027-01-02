using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>Whether a function may change a list of a type, once it was asked: by the name, the type and whether a written element counts.</summary>
    private Dictionary<(string Function, IrType List, bool Elements, bool IsWalked), bool> _changing = [];

    /// <summary>The operations that change a collection nothing but its own variable can reach yet.</summary>
    private readonly HashSet<IrExpr> _ownChanges = new(ReferenceEqualityComparer.Instance);

    /// <summary>Which collections are none a loop goes over.</summary>
    private GoApartLists _apart = null!;

    private GoHandedLists _handed = null!;

    /// <summary>While a loop is asked about, the changes in its body of collections it does not go over.</summary>
    private HashSet<IrExpr> _ofOthers = [];

    /// <summary>While a loop is asked about, the changes functions it calls make of collections it does not go over (#4482).</summary>
    private HashSet<IrExpr> _ofCalled = [];

    /// <summary>Whether a call of a function value of a number of parameters may change a list of a type.</summary>
    private Dictionary<(int Parameters, IrType List, bool Elements, bool IsWalked), bool> _changingValues = [];

    /// <summary>
    /// The type of a list, <c>*[]T</c>: a list is a reference whose length changes for every holder, and
    /// a slice carries its length with it, so the holders share the slice through a pointer.
    /// </summary>
    private GoStar ListTypeOf(IrType element) => new(new GoArrayType(null, this.TypeOf(element)));

    /// <summary>The slice a list points to: <c>*l</c>, or what stands behind an address taken in place.</summary>
    private static GoExpr Items(GoExpr list) => list is GoUnary { Op: "&" } address ? address.Operand : new GoStar(list);

    /// <summary>The element of a list at an index: <c>(*l)[i]</c>.</summary>
    private GoIndex Item(GoExpr list, GoExpr index) => this.ElementAt(Items(list), index);

    /// <summary>The element an operation reads or writes: through <c>*plyAt(l, i)</c> where an index outside the list has to be told from one outside an array (#4753).</summary>
    private GoExpr Item(IrCollection operation, GoExpr list, GoExpr index)
      => this.IsTold(operation) ? new GoStar(this.At(list, index)) { Type = operation.Arguments[0].Type.Element } : this.Item(list, index);

    /// <summary>The index of an operation as Go takes it; the <c>int</c> of <c>plyAt</c> may have 32 bits, so there it stays the one the IR clamps.</summary>
    private IrExpr IndexOf(IrCollection operation) => this.IsTold(operation) ? operation.Arguments[1] : this.Unclamped(operation.Arguments[1]);

    /// <summary>The address of the element of a list, which panics outside it.</summary>
    private GoCall At(GoExpr list, GoExpr index) => new(this.Helper(GoHelpers.At), [list, Position(index)]);

    /// <summary>The statement <c>*l = value</c>.</summary>
    private static GoAssign Become(GoExpr list, GoExpr value) => new([Items(list)], "=", [value]);

    private static GoCall Append(GoExpr items, GoExpr more, bool spread = false) => new(Name("append"), [items, more]) { Spread = spread };

    /// <summary>A name for a value the writer keeps itself, the one wanted where it is free.</summary>
    private string Fresh(string wanted) {
      var name = GoNaming.Free(wanted, this.Taken);
      this._localNames.Add(name);
      return name;
    }

    /// <summary>The expressions on lists that are values; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Lists(IrExpr expression) => expression switch {
      IrNull { Type.IsList: true } => Name("nil"),
      IrIsNull { Value.Type.IsList: true } test => new GoBinary(this.Expression(test.Value), "==", Name("nil")) { Type = IrType.Bool },
      IrCollection operation => IrCollections.Kind(operation.Op) == IrTypeKind.List ? this.ListValue(operation) : this.MapValue(operation),
      _ => null
    };

    private GoExpr ListValue(IrCollection operation) {
      switch (operation.Op) {
        case IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.ListFromArray: {
          var items = this.MadeItems(operation);
          return new GoUnary("&", items is GoComposite ? items : this.Hoist(items, operation.Arguments[0].Type));
        }
        case IrCollectionOp.ListCopyToArray when this._handedOver.Contains(operation) && !this._comparedArrays.Contains(operation.Type):
          return Items(this.Expression(operation.Arguments[0]));
        case IrCollectionOp.ListCopyToArray:
          return this._comparedArrays.Contains(operation.Type)
            ? Append(this.EmptyArray(operation.Type), Items(this.Expression(operation.Arguments[0])), true)
            : this.Clone(Items(this.Expression(operation.Arguments[0])), operation.Type.Element!);
        case IrCollectionOp.ListCount:
          return this.Conversion(IrType.I32, Call(Name("len"), Items(this.Expression(operation.Arguments[0]))));
        case IrCollectionOp.ListGet: {
          var operands = this.ListOperands(operation.Arguments[0], this.IndexOf(operation));
          return this.Item(operation, operands[0], operands[1]);
        }
        case IrCollectionOp.ListRemoveLast:
          return this.RemovedLast(operation);
        case IrCollectionOp.ListContains or IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict or IrCollectionOp.ListIncludesSameValueZero:
          return this.Search(operation);
        default:
          return this.Inexpressible($"{operation.Op}{(operation.Arguments.Count > 0 ? " of " + operation.Arguments[0].Type : "")}");
      }
    }

    /// <summary>The slice of a list that is made: a literal, or the copy of an array, which is the array itself where that is made in place and has no other holder.</summary>
    private GoExpr MadeItems(IrCollection operation) {
      var element = operation.Type.Element!;
      if (operation.Op != IrCollectionOp.ListFromArray) {
        var elements = this.Operands([.. operation.Arguments.Select(argument => this.As(argument, element))]);
        return new GoComposite(new GoArrayType(null, this.TypeOf(element)), elements) { PerLine = elements.Length > 8 ? 8 : 0 };
      }

      var array = this.Measured(operation.Arguments[0], this.Expression(operation.Arguments[0]));
      return operation.Arguments[0] is IrNewArray or IrCollection { Op: IrCollectionOp.ListCopyToArray } ? array : this.Clone(array, element);
    }

    /// <summary>Whether an expression makes the slice it gives, which nothing else holds and which is never <c>nil</c>: <c>[]T{…}</c>, <c>make</c>, and an append to one.</summary>
    private static bool IsMade(GoExpr items) => items switch {
      GoComposite or GoCall { Callee: GoIdent { Name: "make" } } => true,
      GoCall { Callee: GoIdent { Name: "append" }, Arguments: [var first, ..] } => IsMade(first),
      _ => false
    };

    /// <summary>A copy of a slice, never <c>nil</c>, which is the absent array: <c>slices.Clone(a)</c>, or <c>append([]T{}, a...)</c> below Go 1.21; a slice just made is its own copy (#3114).</summary>
    private GoExpr Clone(GoExpr items, IrType element) => IsMade(items) ? items : this.Has(GoCapabilities.Slices)
      ? Call(Member("slices", "Clone"), items)
      : Append(new GoComposite(new GoArrayType(null, this.TypeOf(element)), []), items, true);

    /// <summary>
    /// The operands of an operation on a list, the list first. The specification of Go ("Order of
    /// evaluation") leaves open whether <c>*l</c> is read before or after a call of the same statement, so
    /// where an operand may change the length of a list of the type, it and those before it are taken first.
    /// An element of a derived class is converted to the class of the elements.
    /// </summary>
    private GoExpr[] ListOperands(params IReadOnlyList<IrExpr> operands) {
      operands = [operands[0], .. operands.Skip(1).Select(operand => this.As(operand, operands[0].Type.Element!))];
      var written = this.Operands(operands);
      var last = operands.Count - 1;
      while (last > 0 && !this.MayChange(IrTree.Nodes(operands[last]), operands[0].Type, false, false))
        --last;

      for (var index = 0; last > 0 && index <= last; ++index)
        if (written[index] is not (GoIdent or GoUnary { Op: "&", Operand: GoIdent }) && !IsConstant(written[index]))
          written[index] = this.Hoist(written[index], operands[index].Type);

      return written;
    }

    /// <summary>A list a statement names more than once: a variable or a field of one as it is, any other expression in a temporary.</summary>
    private GoExpr Named(GoExpr list, IrType type) {
      static bool IsPlace(GoExpr place) => place is GoIdent || (place is GoSelector field && IsPlace(field.Target));
      return IsPlace(list) || list is GoUnary { Op: "&", Operand: GoIdent } ? list : this.Hoist(list, type);
    }

    /// <summary>A value a statement names more than once: a variable or a literal as it is, any other expression in a temporary.</summary>
    private GoExpr Settled(GoExpr value, IrType type) => value is GoIdent || IsUntyped(value) ? value : this.Hoist(value, type);

    /// <summary>The statements of an operation that changes a list; <see langword="null"/> for one that is a value or no list's.</summary>
    private IEnumerable<GoStmt>? ListChange(IrCollection operation) {
      if (operation.Op == IrCollectionOp.ListSet)
        return [this.Set(operation), .. this.Told(operation)];

      if (operation.Op is not (IrCollectionOp.ListAdd or IrCollectionOp.ListInsert or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListRemoveLast or IrCollectionOp.ListClear))
        return null;

      var type = operation.Arguments[0].Type;
      var operands = this.ListOperands(operation.Arguments);
      var list = this.Named(operands[0], type);
      switch (operation.Op) {
        case IrCollectionOp.ListAdd:
          return [Become(list, Append(Items(list), operands[1])), .. this.Told(operation)];
        case IrCollectionOp.ListClear:
          return [Become(list, new GoSliceExpr(Items(list), null, new GoInt(0))), .. this.Told(operation)];
        case IrCollectionOp.ListRemoveLast: {
          var count = Name(this.Fresh("n"));
          return [Counted(list, count, [Shortened(list, count), .. this.Told(operation)])];
        }
        case IrCollectionOp.ListInsert when this.Has(GoCapabilities.Slices): {
          this.TestInsertion(operation, list, operands);
          var position = IsUntyped(operands[1]) ? operands[1] : Call(Name("int"), operands[1]);
          return [Become(list, Call(Member("slices", "Insert"), Items(list), position, this.AsElement(operands[2], operation.Arguments[2], type.Element!))), .. this.Told(operation)];
        }
        case IrCollectionOp.ListInsert: {
          this.TestInsertion(operation, list, operands);
          var position = this.Settled(operands[1], IrType.I32);
          var tail = Append(new GoComposite(new GoArrayType(null, this.TypeOf(type.Element!)), [operands[2]]), new GoSliceExpr(Items(list), position, null), true);
          return [Become(list, Append(new GoSliceExpr(Items(list), null, position), tail, true)), .. this.Told(operation)];
        }
        case var _ when operation.Arguments[1] is IrConst { Value: 0 }:
          return [.. this.TestRemoval(operation, list, operands[1]), Become(list, new GoSliceExpr(Items(list), new GoInt(1), null)), .. this.Told(operation)];
        default: {
          var position = this.Settled(operands[1], IrType.I32);
          var next = operation.Arguments[1] is IrConst { Value: >= 0 } constant ? new GoInt(constant.Value + 1) : (GoExpr)new GoBinary(position, "+", new GoInt(1));
          return [.. this.TestRemoval(operation, list, position), Become(list, Append(new GoSliceExpr(Items(list), null, position), new GoSliceExpr(Items(list), next, null), true)), .. this.Told(operation)];
        }
      }
    }

    /// <summary>The test of the index of a removal, <c>plyAt(l, i)</c>, where a module tells the lists.</summary>
    private IEnumerable<GoStmt> TestRemoval(IrCollection removal, GoExpr list, GoExpr index) => this.IsTold(removal) ? [new GoExprStmt(this.At(list, index))] : [];

    /// <summary>The test of the index of an insertion, which may be the length, where a module tells the lists: behind the value and in front of the insertion.</summary>
    private void TestInsertion(IrCollection insertion, GoExpr list, GoExpr[] operands) {
      if (!this._tellsLists)
        return;

      operands[2] = this.Settled(operands[2], insertion.Arguments[2].Type);
      operands[1] = this.Settled(operands[1], IrType.I32);
      var isOutside = new GoBinary(Position(operands[1]), ">", Call(Name("len"), Items(list)));
      this._prelude.Add(new GoIf(null, new GoBinary(new GoBinary(operands[1], "<", new GoInt(0)), "||", isOutside), new GoBlock([new GoExprStmt(Call(Name("panic"), new GoString(GoHelpers.ArgumentOutOfRange)))]), null));
    }

    /// <summary><c>if n := len(*l); n > 0 { … }</c>.</summary>
    private static GoIf Counted(GoExpr list, GoIdent count, IReadOnlyList<GoStmt> body)
      => new(new GoAssign([count], ":=", [Call(Name("len"), Items(list))]), new GoBinary(count, ">", new GoInt(0)), new GoBlock(body), null);

    private static GoAssign Shortened(GoExpr list, GoIdent count) => Become(list, new GoSliceExpr(Items(list), null, new GoBinary(count, "-", new GoInt(1))));

    /// <summary>The last element of a list, removed: a variable that stays <c>nil</c> - none, or the absent object - where the list is empty.</summary>
    private GoExpr RemovedLast(IrCollection operation) {
      var type = operation.Arguments[0].Type;
      var list = this.Named(this.Expression(operation.Arguments[0]), type);
      var result = Name(this.Temporary());
      var count = Name(this.Fresh("n"));
      GoExpr last = this.Item(list, new GoBinary(count, "-", new GoInt(1)));
      if (operation.Type.Underlying is { } held && IsHeldByPointer(held))
        last = new GoUnary("&", new GoIndex(new GoComposite(new GoArrayType(null, this.TypeOf(type.Element!)), [last]), new GoInt(0)));

      this._prelude.Add(new GoVarStmt(new GoValueSpec([result.Name], this.TypeOf(operation.Type), [])));
      this._prelude.Add(Counted(list, count, [new GoAssign([result], "=", [last]), Shortened(list, count), .. this.Told(operation)]));
      return result;
    }

    /// <summary>A write of an element: <c>(*l)[i] = v</c>, or <c>(*l)[i] op= y</c> and <c>(*l)[i]++</c> where the value is an operator on the same element.</summary>
    private GoStmt Set(IrCollection operation) {
      var (list, index, value) = (operation.Arguments[0], operation.Arguments[1], operation.Arguments[2]);
      if (value is IrBinary { Left: IrCollection { Op: IrCollectionOp.ListGet, Arguments: [IrLocalRef read, var at] } } binary && list is IrLocalRef written
        && read == written && at == index && index is IrLocalRef or IrConst && Compound(binary) is { } op && !Calls(binary.Right)
        && binary.Op is not (IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical)) {
        var place = this.Item(operation, this.Expression(list), this.Expression(index));
        return op is "+" or "-" && binary.Right is IrConst { Value: 1 } && !binary.Type.IsFloat
          ? new GoIncDec(place, op == "+")
          : new GoAssign([place], op + "=", [this.Expression(binary.Right)]);
      }

      var operands = this.ListOperands(list, this.IndexOf(operation), value);
      // The index is tested behind the value, as far as that can be told.
      if (this.IsTold(operation) && (this.Calls(value) || this.DoingOf(value).Ends))
        operands = [.. operands.Select((operand, at) => this.Settled(operand, operation.Arguments[at].Type))];

      return new GoAssign([this.Item(operation, operands[0], operands[1])], "=", [operands[2]]);
    }

    /// <summary>
    /// A search: <c>slices.Contains</c> and <c>slices.Index</c>, which compare with <c>==</c>; below Go
    /// 1.21, and where <c>==</c> does not compare the elements as the search does (#3646), a loop that stops at the element.
    /// </summary>
    private GoExpr Search(IrCollection operation) {
      var type = operation.Arguments[0].Type;
      var element = type.Element!;
      var sought = operation.Arguments[1];
      var isNull = sought is IrNull or IrNone;
      var byEquals = ComparesByEquals(operation);
      var isStrict = operation.Op == IrCollectionOp.ListIndexOfStrict;
      if (!this.IsSearched(element, byEquals))
        return this.Inexpressible($"{operation.Op} of {type}");

      // Whether `==` finds the element: `null`, what has an identity, a number that is no NaN or equals none.
      var isPlain = element.IsArray ? false
        : isNull || element.IsList ? true
        : element.IsObject ? !(byEquals && element.ClassType is { IsRecord: true })
        : element.IsFloat ? isStrict || (sought is IrConst { Value: var bits } && !double.IsNaN(IrOperators.Float(element, bits)))
        : this.IsComparable(element);
      var operands = this.ListOperands(operation.Arguments);
      var asks = operation.Type.Representation == IrType.Bool;
      if (this.Has(GoCapabilities.Slices) && isPlain) {
        var found = Call(Member("slices", asks ? "Contains" : "Index"), Items(operands[0]), this.AsElement(operands[1], sought, element));
        return asks ? found : this.Conversion(IrType.I32, found);
      }

      var list = this.Named(operands[0], type);
      var value = this.Settled(operands[1], element);
      var result = Name(this.Temporary());
      var (index, item) = (Name(asks ? "_" : this.Fresh("i")), Name(this.Fresh("x")));
      // JavaScript's `===` finds no NaN among optional numbers either, not even by the same pointer.
      var same = isPlain || isNull ? Same(item, value)
        : isStrict && element is { IsOptional: true, Underlying.IsFloat: true } ? SameOptional(new GoBinary(Same(item, Name("nil")), "&&", Same(value, Name("nil"))), item, value, Same(new GoStar(item), new GoStar(value)))
        : this.ValueEquals(element, item, value)!;

      GoExpr Position(GoExpr position) => this.Conversion(IrType.I32, position);
      this._prelude.Add(new GoAssign([result], ":=", [asks ? Name("false") : Position(new GoUnary("-", new GoInt(1)))]));
      this._prelude.Add(new GoRange(index, item, true, Items(list), new GoBlock([
        new GoIf(null, same, new GoBlock([new GoAssign([result], "=", [asks ? Name("true") : Position(index)]), new GoBranch("break")]), null)
      ])));
      return result;
    }

    /// <summary>Whether Go can compare the elements of a list as a search does.</summary>
    private bool IsSearched(IrType element, bool byEquals) => element.IsObject ? !byEquals || element.ClassType is { IsRecord: true } || !this.MayBeRecord(element)
      : element.IsArray ? !HasNoAddress(element.Element!)
      : element.IsOptional ? IsScalar(element.Underlying!)
      : element.IsStruct || element.IsString || element.IsList || IsScalar(element);

    /// <summary>Whether a search compares as .NET's <c>Equals</c> does, a record by its fields; JavaScript's compare objects by identity.</summary>
    private static bool ComparesByEquals(IrCollection search) => search.Op is IrCollectionOp.ListContains or IrCollectionOp.ListIndexOfEquals;

    /// <summary>
    /// A loop over a list. <c>range</c> reads the length once, so it is the loop where nothing the body
    /// does may change it; otherwise a live loop goes by index up to the length at every step. A checked
    /// loop that takes a step behind a change traps in the IR by a count of the changes, which a slice has not:
    /// the changes its own statements make tell it (#4956).
    /// </summary>
    private IReadOnlyList<GoStmt> ForEachList(IrForEachCollection loop) {
      var type = loop.Collection.Type;
      var isChecked = loop.Mode == EnumerationMode.Checked;
      var changes = isChecked ? this.MayChangeBeforeAStep(loop, true) : this.MayChange(loop, false);
      var watched = changes && isChecked ? this.WatchedChanges(loop) : null;
      if (changes && isChecked && watched is null)
        this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct 'a checked loop over a {type} whose body may change such a list' cannot be emitted as Go in profile '{profile.Name}'");

      var element = loop.Element!;
      var isRead = this._read.Contains(element);
      var list = this.Expression(loop.Collection);
      if (!changes && (!Captured(loop.Body.Statements, element) || this.Has(GoCapabilities.PerIterationLoopVariables))) {
        var ranged = this.Pass(loop);
        return [isRead ? new GoRange(Name("_"), Name(this.LocalName(element)), true, Items(list), new GoBlock(ranged)) : new GoRange(null, null, false, Items(list), new GoBlock(ranged))];
      }

      var named = (loop.Collection as IrLocalRef)?.Local;
      if (named is null || MayAssign(loop.Body, named)) {
        list = this.Hoist(list, type);
        named = null;
      }

      if (watched is not null)
        return [this.WatchedLoop(loop, watched, list, named)];

      var index = Name(this.Temporary());
      var body = this.Pass(loop);
      if (isRead)
        body.Insert(0, new GoAssign([Name(this.LocalName(element))], ":=", [this.Item(list, index)]));

      return [new GoFor(new GoAssign([index], ":=", [new GoInt(0)]), new GoBinary(index, "<", Call(Name("len"), Items(list))), new GoIncDec(index, true), new GoBlock(body))];
    }

    /// <summary>The statements of a pass, the element declared around them.</summary>
    private List<GoStmt> Pass(IrForEachCollection loop) {
      this._scopes.Add([loop.Element!]);
      var body = this.Statements(loop.Body.Statements);
      this._scopes.RemoveAt(this._scopes.Count - 1);
      return body;
    }

    /// <summary>Whether a block may give a local another value: an assignment of its own, or a function value it calls, which may have captured it.</summary>
    private static bool MayAssign(IrBlock body, IrLocal local)
      => IrTreeStatements(body).Any(statement => statement is IrAssign assignment && assignment.Local == local)
        || IrSequences.Suspends(body) || IrTree.Nodes(body).Any(node => node is IrInvoke || node.Type.IsLazySequence || (node is IrBind bind && bind.Local == local) || (node is IrRef { Place: IrLocalRef { Local: var bound } } && bound == local));

    /// <summary>
    /// Whether expressions may change a list of a type, themselves or through a function they call: its
    /// length, or an element as well where <paramref name="elements"/> counts one; of a map with it what it holds, without it the keys it gets. A list of another
    /// type is another list; of a function value from outside or a method of an interface no class implements nothing is known.
    /// Where <paramref name="isWalked"/> says that a loop goes over the list, which it holds itself, a change of a collection nothing but its own variable can reach yet is none of that list.
    /// </summary>
    private bool MayChange(IEnumerable<IrExpr> nodes, IrType list, bool elements, bool isWalked)
      => nodes.Any(node => this.ChangesItself(node, list, elements, isWalked, this._ofOthers) || this.Reached(node).Any(function => this.MayChange(function, list, elements, isWalked)) || (node is IrInvoke invoke && this.MayChange(invoke, list, elements, isWalked)));

    /// <summary>Whether the body of a loop may change the collection it goes over.</summary>
    private bool MayChange(IrForEachCollection loop, bool elements) => this.Beside(loop, () => this.MayChange(loop.Body, loop.Collection.Type, elements, true));

    /// <summary>Asks whether a loop is in the way of a change, those of collections it does not go over left out (#4465): of its own body, and only then of what this calls (#4482).</summary>
    private bool Beside(IrForEachCollection loop, Func<bool> asks) {
      var others = this._apart.Beside(loop);
      return this.Without(others, [], asks) && !(this._apart.Called(loop, this.Reached) is { Count: > 0 } called && !this.Without(others, called, asks));
    }

    /// <summary>Asks with changes left out: those of the expressions asked about, and those of the functions they run. What is known of a function then is known for this question alone.</summary>
    private bool Without(HashSet<IrExpr> ofOthers, HashSet<IrExpr> ofCalled, Func<bool> asks) {
      var before = (this._ofOthers, this._ofCalled, this._changing, this._changingValues);
      (this._ofOthers, this._ofCalled) = (ofOthers, ofCalled);
      if (ofCalled.Count + before._ofCalled.Count > 0)
        (this._changing, this._changingValues) = ([], []);

      var answer = asks();
      (this._ofOthers, this._ofCalled, this._changing, this._changingValues) = before;
      return answer;
    }

    /// <summary>Whether an expression may change a list of a type without a function of the module, or runs what nothing is known of; <paramref name="ofOthers"/> are changes of collections no loop asked about goes over.</summary>
    private bool ChangesItself(IrExpr node, IrType list, bool elements, bool isWalked, IReadOnlySet<IrExpr> ofOthers) => node is IrCollection operation
      ? (elements ? IrCollections.Mutates(operation.Op) : IrCollections.Invalidates(operation.Op) && operation.Op != IrCollectionOp.ListSet) && operation.Arguments[0].Type == list && !(isWalked && (this._ownChanges.Contains(operation) || ofOthers.Contains(operation)))
      : (node is IrInvoke invoke && this.RunBy(invoke) is null) || (node is IrMethodCall { Kind: IrMethodCallKind.Interface } && !this.Reached(node).Any()) || ((node.Type.IsLazySequence || node is IrCursor { Op: IrCursorOp.MoveNext }) && this.MayChangeBetween(list, elements));

    /// <summary>Whether a call of a function value may change a list of a type.</summary>
    private bool MayChange(IrInvoke invoke, IrType list, bool elements, bool isWalked) {
      var key = (invoke.Arguments.Count, list, elements, isWalked);
      return this._changingValues.TryGetValue(key, out var known) ? known : this._changingValues[key] = this.Follow([invoke], list, elements, isWalked);
    }

    /// <summary>The functions of the module an expression itself may run: the one it calls, the constructor, or every body a virtual call or one through an interface may select. The constructor of a library class is none of them.</summary>
    private IEnumerable<string> Reached(IrExpr node) => node switch {
      IrCall call => IrExceptionClass.ConstructorOf(call.Function) is null ? [call.Function] : [],
      IrNew created when !IrExceptionClass.IsLibrary(created.Constructor) => [created.Constructor.Function],
      IrMethodCall { Kind: IrMethodCallKind.Virtual } call => this._classes.SelectMany(type => type.Methods).Where(method => ReferenceEquals(method.Root, call.Method.Root)).Select(method => method.Function),
      IrMethodCall { Kind: IrMethodCallKind.Interface } call => this._classes.SelectMany(type => type.Methods).Select(method => method.Function).Where(function => this._slots[function] == this._slots[call.Method.Function]),
      IrMethodCall call => [call.Method.Function],
      _ => []
    };

    /// <summary>Whether a function may change a list of a type; one that calls itself changes what the rest of it changes.</summary>
    private bool MayChange(string function, IrType list, bool elements, bool isWalked) {
      var key = (function, list, elements, isWalked);
      if (this._changing.TryGetValue(key, out var known))
        return known;

      return this._changing[key] = this.Follow(IrTree.Nodes(this._byName[function].Body), list, elements, isWalked);
    }

    /// <summary>Whether expressions, or anything they run, may change a list of a type: every function and every function value is looked at once.</summary>
    private bool Follow(IEnumerable<IrExpr> nodes, IrType list, bool elements, bool isWalked) {
      var (functions, values) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<int>());
      var open = new Queue<IEnumerable<IrExpr>>([nodes]);
      while (open.TryDequeue(out var next))
        foreach (var node in next) {
          if (!this._ofCalled.Contains(node) && this.ChangesItself(node, list, elements, isWalked, this._apart.Made))
            return true;

          foreach (var name in this.Reached(node).Where(functions.Add))
            open.Enqueue(IrTree.Nodes(this._byName[name].Body));

          if (node is IrInvoke invoke && values.Add(invoke.Arguments.Count))
            foreach (var body in this.RunBy(invoke)!)
              open.Enqueue(IrTree.Nodes(body));
        }

      return false;
    }

  }

}
