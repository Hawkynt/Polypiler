using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  /// <summary>The run-time error a loop over a list raises when its body changed the list, as .NET's enumerator does.</summary>
  public const int CollectionModifiedError = 203;

  private sealed partial class Writer {

    /// <summary>
    /// The elements of every list of one PowerBASIC type (#2546): one shared array that grows by
    /// doubling, in which each list owns a block. A list is a handle into the table of sequences, which
    /// holds the start of its block, its count, its capacity and the version a loop over it checks.
    /// </summary>
    private sealed class ListStore(string storage, string stem) {

      public string Storage { get; } = storage;

      public string Stem { get; } = stem;

      /// <summary>The names in the templates, by the placeholder each replaces.</summary>
      public Dictionary<string, string> Names { get; } = new(StringComparer.Ordinal);

      /// <summary>The procedures of the store that the module calls, by their template.</summary>
      public HashSet<string> Used { get; } = new(StringComparer.Ordinal);

      /// <summary>Whether what lies above the top must read as the zero of the type: for strings, whose space it frees, and where an array is made by its length alone, which takes its elements as they are.</summary>
      public bool Blank { get; set; } = storage == "STRING";

    }

    /// <summary>The stores of the lists, by the PowerBASIC type of their elements, in the order the module first needs them.</summary>
    private readonly Dictionary<string, ListStore> _stores = new(StringComparer.Ordinal);

    /// <summary>The names of the table of sequences and its procedures, once a list needs them.</summary>
    private Dictionary<string, string>? _sequences;

    /// <summary>The procedures of the table of sequences that the module calls.</summary>
    private readonly HashSet<string> _sequenceUsed = new(StringComparer.Ordinal);

    /// <summary>Whether a type is a list whose elements a store of PowerBASIC can hold: a number, a truth value, a string, a reference or the handle of an array.</summary>
    private bool IsListType(IrType type) => type is { IsList: true, Element: { IsCollection: false } element } && this.ElementStorage(element) is not null;

    /// <summary>The PowerBASIC type an element of a list is kept in: a <c>LONG</c> for an array, whose handle it holds.</summary>
    private string? ElementStorage(IrType element) => element is { IsArray: true, Element: { } inner } ? this.StorageOf(inner) is null ? null : "LONG" : this.StorageOf(element);

    /// <summary>Whether a value of a type is a handle in a <c>LONG</c>: a reference to an object or a list.</summary>
    private bool IsHandleType(IrType type) => this.IsObjectType(type) || this.IsListType(type);

    /// <summary>The names of the table of sequences, taken the first time a list needs it.</summary>
    private Dictionary<string, string> Sequences() {
      if (this._sequences is { } known)
        return known;

      return this._sequences = new(StringComparer.Ordinal) {
        ["{Seq}"] = this.Take("PlySeq"),
        ["{Seqs}"] = this.Take("PlySeqs"),
        ["{SeqCap}"] = this.Take("PlySeqCap"),
        ["{SeqTop}"] = this.Take("PlySeqTop"),
        ["{SeqNew}"] = this.Take("PlySeqNew") + "&",
        ["{At}"] = this.Take("PlyAt") + "&",
        ["{Len}"] = this.Take("PlyLen") + "&",
        ["{Ver}"] = this.Take("PlyVer") + "&",
        ["{Each}"] = this.Take("PlyEach") + "%",
        ["{Pop}"] = this.Take("PlyPop"),
        ["{Clear}"] = this.Take("PlyClear")
      };
    }

    /// <summary>The name of a procedure of the table of sequences, which the module then declares.</summary>
    private string SequenceProcedure(string placeholder) {
      this._sequenceUsed.Add(placeholder);
      return this.Sequences()[placeholder];
    }

    /// <summary>The store of the elements of a list type, made the first time the module needs it.</summary>
    private ListStore StoreOf(IrType list) {
      var storage = this.ElementStorage(list.Element!)!;
      if (this._stores.TryGetValue(storage, out var known))
        return known;

      var stem = storage == "STRING" ? "Str" : storage[0] + storage[1..].ToLowerInvariant();
      var store = new ListStore(storage, stem);
      this.Sequences();
      store.Names["{T}"] = storage;
      store.Names["{A}"] = this.Take("PlyE" + stem);
      store.Names["{Cap}"] = this.Take("PlyE" + stem + "Cap");
      store.Names["{Top}"] = this.Take("PlyE" + stem + "Top");
      store.Names["{Limit}"] = (65535 / Math.Max(SizeOf(storage), 4) - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
      store.Names["{Zero}"] = storage == "STRING" ? "\"\"" : "0";
      foreach (var (placeholder, wanted) in StoreProcedures)
        store.Names[placeholder] = this.Take("PlyL" + wanted + stem) + (placeholder is "{Res}" or "{New}" or "{Find}" or "{Of}" ? "&" : "");
      this._growing.UnionWith([store.Names["{New}"], store.Names["{Of}"]]);
      this._stores[storage] = store;
      return store;
    }

    /// <summary>The procedures of a store, by their placeholder and the stem of their name.</summary>
    private static readonly (string Placeholder, string Wanted)[] StoreProcedures = [
      ("{Res}", "Res"), ("{New}", "New"), ("{Grow}", "Grow"), ("{Add}", "Add"), ("{Ins}", "Ins"), ("{Del}", "Del"),
      ("{Set}", "Set"), ("{Find}", "Find"), ("{To}", "To"), ("{Of}", "Of")
    ];

    /// <summary>The procedures of a store each one calls, so that a module carries only what it reaches.</summary>
    private static IEnumerable<string> StoreNeeds(string placeholder) => placeholder switch {
      "{New}" => ["{Res}"],
      "{Grow}" => ["{Res}"],
      "{Add}" or "{Ins}" => ["{Grow}"],
      "{Of}" => ["{New}"],
      _ => []
    };

    /// <summary>The procedures of the table each procedure of a store calls.</summary>
    private static IEnumerable<string> SequenceNeeds(string placeholder) => placeholder switch {
      "{New}" => ["{SeqNew}"],
      "{Add}" or "{Ins}" or "{Find}" or "{To}" => ["{Len}"],
      "{Del}" or "{Set}" => ["{At}"],
      _ => []
    };

    /// <summary>The name of a procedure of a store, which the module then declares.</summary>
    private string StoreProcedure(ListStore store, string placeholder) {
      var pending = new Stack<string>([placeholder]);
      while (pending.TryPop(out var used))
        if (store.Used.Add(used)) {
          foreach (var needed in StoreNeeds(used))
            pending.Push(needed);
          foreach (var needed in SequenceNeeds(used))
            this._sequenceUsed.Add(needed);
        }

      return store.Names[placeholder];
    }

    /// <summary>The place of an element of a list: the element of its store at the start of its block, after the index is checked.</summary>
    private PbExpression Element(ListStore store, PbExpression list, PbExpression index)
      => new PbCall(new PbName(store.Names["{A}"]), [new PbCall(new PbName(this.SequenceProcedure("{At}")), [list, index, new PbInteger(ErrorNumbers[IrTrap.ArgumentOutOfRange])])]);

    /// <summary>The value of an operation on a list; <see langword="null"/> for an expression that is none.</summary>
    private PbExpression? ListExpression(IrExpr expression) {
      switch (expression) {
        case IrNull empty when this.IsListType(empty.Type):
          return new PbInteger(0);
        case IrIsNull test when this.IsListType(test.Value.Type):
          return new PbBinary(this.Expression(test.Value), "=", new PbInteger(0));
        case IrReferenceEquals same when this.IsListType(same.Left.Type) || this.IsListType(same.Right.Type):
          var operands = this.Sequence([same.Left, same.Right]);
          return new PbBinary(operands[0], "=", operands[1]);
        case IrCollection { Op: IrCollectionOp.ListNew } created when this.IsListType(created.Type):
          return new PbCall(new PbName(this.StoreProcedure(this.StoreOf(created.Type), "{New}")), [new PbInteger(0)]);
        case IrCollection { Op: IrCollectionOp.ListOf } literal when this.IsListType(literal.Type):
          // A list literal is a new list that takes its elements in order, each evaluated before it is added.
          var store = this.StoreOf(literal.Type);
          var built = new PbName(this.Temporary(literal.Type, "list"));
          this._out.Add(new PbAssign(built, new PbCall(new PbName(this.StoreProcedure(store, "{New}")), [new PbInteger(0)])));
          foreach (var element in literal.Arguments) {
            var value = this.Expression(element);
            this._out.Add(new PbCallStatement(this.StoreProcedure(store, "{Add}"), [built, element.Type.IsArray ? this.Pooled(element, value) : value]));
          }

          return built;
        case IrCollection { Op: IrCollectionOp.ListFromArray } made when this.IsListType(made.Type) && made.Arguments[0].Type.IsArray:
          // Every array is a variable of the procedure, a new one a temporary; anything else is an array the
          // backend refused, whose refusal stands.
          return this.Expression(made.Arguments[0]) is PbName array
            ? new PbCall(new PbName(this.StoreProcedure(this.StoreOf(made.Type), "{Of}")), [new PbArrayArgument(array.Name)])
            : new PbInteger(0);
        case IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [var list] } copied when this.IsListType(list.Type):
          var fresh = new PbName(this.Temporary(copied.Type, "made"));
          this.ListIntoArray(fresh, copied);
          return fresh;
        case IrCollection { Arguments: [var target, ..] } operation when this.IsListType(target.Type):
          return this.ListOperation(operation, this.StoreOf(target.Type));
        default:
          return null;
      }
    }

    /// <summary>An operation on a list that is a value: its count, an element, or where a value is.</summary>
    private PbExpression ListOperation(IrCollection operation, ListStore store) {
      switch (operation.Op) {
        case IrCollectionOp.ListCount:
          return new PbCall(new PbName(this.SequenceProcedure("{Len}")), [this.Expression(operation.Arguments[0])]);
        case IrCollectionOp.ListGet:
          var operands = this.Settled(operation.Arguments);
          return this.Element(store, operands[0], operands[1]);
        case IrCollectionOp.ListContains or IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict or IrCollectionOp.ListIncludesSameValueZero
          when operation.Arguments[1].Type is not { Kind: IrTypeKind.F32 or IrTypeKind.F64 }:
          var found = new PbCall(new PbName(this.StoreProcedure(store, "{Find}")), this.Sequence(operation.Arguments));
          return operation.Op is IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict ? found : new PbBinary(found, ">=", new PbInteger(0));
        default:
          return this.Inexpressible($"the list operation '{operation.Op}' on a list<{operation.Arguments[0].Type.Element}>");
      }
    }

    /// <summary>The statements of lists: an operation whose result is dropped, an array filled from a list and a loop over one; <see langword="false"/> for any other.</summary>
    private bool ListStatement(IrStmt statement) {
      switch (statement) {
        case IrExprStmt { Expression: IrCollection { Arguments: [var target, ..] } operation } when this.IsListType(target.Type):
          this.ListChange(operation, this.StoreOf(target.Type));
          return true;
        case IrForEachCollection loop when this.IsListType(loop.Collection.Type) && loop.Value is null:
          this.ListLoop(loop);
          return true;
        default:
          return false;
      }
    }

    /// <summary>An operation on a list as a statement: a change of it, or a value dropped.</summary>
    private void ListChange(IrCollection operation, ListStore store) {
      string? procedure = operation.Op switch {
        IrCollectionOp.ListAdd => this.StoreProcedure(store, "{Add}"),
        IrCollectionOp.ListInsert => this.StoreProcedure(store, "{Ins}"),
        IrCollectionOp.ListSet => this.StoreProcedure(store, "{Set}"),
        IrCollectionOp.ListRemoveAt => this.StoreProcedure(store, "{Del}"),
        IrCollectionOp.ListRemoveLast => this.SequenceProcedure("{Pop}"),
        IrCollectionOp.ListClear => this.SequenceProcedure("{Clear}"),
        _ => null
      };
      if (procedure is not null) {
        var arguments = this.Sequence(operation.Arguments);
        // An array the list takes is its handle, a new one in a sequence of its own.
        if (operation.Arguments.Count > 1 && operation.Arguments[^1].Type.IsArray)
          arguments[^1] = this.Pooled(operation.Arguments[^1], arguments[^1]);
        this._out.Add(new PbCallStatement(procedure, arguments));
        return;
      }

      var value = this.ListOperation(operation, store);
      if (value is not PbInteger)
        this._out.Add(new PbAssign(new PbName(this.Temporary(operation.Type, "discard")), value));
    }

    /// <summary>An array variable given the elements of a list: a <c>SUB</c> of the store dimensions and fills it.</summary>
    private bool ListIntoArray(PbExpression target, IrExpr value) {
      if (value is not IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [var list] } || !this.IsListType(list.Type) || target is not PbName array)
        return false;

      // The array is dimensioned here and filled by the store: PB-Compiler routes no procedure that
      // hands a local dynamic array it never dimensioned to a SUB (PB-Compiler#957).
      var handle = this.Expression(list);
      if (handle is not PbName && !this.IsHeld(handle))
        handle = this.Kept(list.Type, handle);
      this._out.Add(new PbReDim(array, new(new PbInteger(0), new PbBinary(new PbCall(new PbName(this.SequenceProcedure("{Len}")), [handle]), "-", new PbInteger(1)))));
      this._out.Add(new PbCallStatement(this.StoreProcedure(this.StoreOf(list.Type), "{To}"), [handle, new PbArrayArgument(array.Name)]));
      return true;
    }

    /// <summary>
    /// A loop over a list, by index up to its count at each step: .NET's enumerator also checks the
    /// version the list had when the loop began and raises <see cref="CollectionModifiedError"/> once
    /// the body changed it; JavaScript's walks on.
    /// </summary>
    private void ListLoop(IrForEachCollection loop) {
      var store = this.StoreOf(loop.Collection.Type);
      var handle = this.Kept(loop.Collection.Type, this.Expression(loop.Collection));
      var index = new PbName(this.Hold(IrType.I32, "index"));
      this._out.Add(new PbAssign(index, new PbInteger(0)));
      var version = loop.Mode == EnumerationMode.Checked ? this.Kept(IrType.I32, new PbCall(new PbName(this.SequenceProcedure("{Ver}")), [handle])) : (PbExpression)new PbInteger(-1);
      // The verifier gives every loop over a list its element.
      List<PbStatement> head = [new PbAssign(new PbName(this.LocalName(loop.Element!)), this.Element(store, handle, index))];
      var test = new PbCall(new PbName(this.SequenceProcedure("{Each}")), [handle, index, version]);
      this.Loop(() => ([], test), true, head, loop.Body, () => [new PbAssign(index, new PbBinary(index, "+", new PbInteger(1)))]);
    }

    /// <summary>The declarations of the lists: the table of sequences and each store.</summary>
    private IEnumerable<PbDeclaration> ListDeclarations() {
      if (this._sequences is not { } names)
        yield break;

      yield return new PbRecord(names["{Seq}"], false, [new("Start", new("LONG")), new("Count", new("LONG")), new("Cap", new("LONG")), new("Ver", new("LONG"))]);
      yield return new PbShared(new(names["{Seqs}"], new(names["{Seq}"])) { IsArray = true });
      yield return new PbShared(new(names["{SeqCap}"], new("LONG")));
      yield return new PbShared(new(names["{SeqTop}"], new("LONG")));
      foreach (var store in this._stores.Values) {
        yield return new PbShared(new(store.Names["{A}"], new(store.Storage)) { IsArray = true });
        yield return new PbShared(new(store.Names["{Cap}"], new("LONG")));
        yield return new PbShared(new(store.Names["{Top}"], new("LONG")));
      }
    }

    /// <summary>The procedures of the lists the module calls, read from their templates with the names of the module.</summary>
    private IEnumerable<PbProcedure> ListProcedures() {
      if (this._sequences is not { } names)
        return [];

      var text = new List<string>();
      foreach (var (placeholder, template) in SequenceTemplates)
        if (this._sequenceUsed.Contains(placeholder))
          text.Add(Filled(template, names));
      foreach (var store in this._stores.Values) {
        var all = new Dictionary<string, string>(names, StringComparer.Ordinal);
        foreach (var (key, value) in store.Names)
          all[key] = value;
        foreach (var (placeholder, template) in StoreTemplates)
          if (store.Used.Contains(placeholder))
            text.Add(Filled(template, all));
      }

      return PbSyntaxReader.Procedures(string.Join("\n\n", text));
    }

    /// <summary>A template with every placeholder replaced by its name.</summary>
    private static string Filled(string template, Dictionary<string, string> names)
      => names.Aggregate(template, (text, pair) => text.Replace(pair.Key, pair.Value, StringComparison.Ordinal));

    private static readonly (string Placeholder, string Template)[] SequenceTemplates = [
      ("{SeqNew}", """
        FUNCTION {SeqNew}(BYVAL start AS LONG, BYVAL n AS LONG)
          {SeqTop} = {SeqTop} + 1
          IF {SeqTop} > {SeqCap} THEN
            IF {SeqCap} = 0 THEN
              {SeqCap} = 15
              REDIM {Seqs}(0 TO {SeqCap})
            ELSE
              {SeqCap} = {SeqCap} * 2 + 1
              IF {SeqCap} > 4094 THEN
                {SeqCap} = 4094
              END IF
              IF {SeqTop} > {SeqCap} THEN
                ERROR 7
              END IF
              REDIM PRESERVE {Seqs}(0 TO {SeqCap})
            END IF
          END IF
          {Seqs}({SeqTop}).Start = start
          {Seqs}({SeqTop}).Count = n
          {Seqs}({SeqTop}).Cap = n
          {SeqNew} = {SeqTop}
        END FUNCTION
        """),
      ("{At}", """
        FUNCTION {At}(BYVAL h AS LONG, BYVAL i AS LONG, BYVAL e AS INTEGER)
          IF h = 0 THEN
            ERROR 91
          END IF
          IF i < 0 OR i >= {Seqs}(h).Count THEN
            ERROR e
          END IF
          {At} = {Seqs}(h).Start + i
        END FUNCTION
        """),
      ("{Len}", """
        FUNCTION {Len}(BYVAL h AS LONG)
          IF h = 0 THEN
            ERROR 91
          END IF
          {Len} = {Seqs}(h).Count
        END FUNCTION
        """),
      ("{Ver}", """
        FUNCTION {Ver}(BYVAL h AS LONG)
          IF h = 0 THEN
            ERROR 91
          END IF
          {Ver} = {Seqs}(h).Ver
        END FUNCTION
        """),
      ("{Each}", $$"""
        FUNCTION {Each}(BYVAL h AS LONG, BYVAL i AS LONG, BYVAL v AS LONG)
          IF h = 0 THEN
            ERROR 91
          END IF
          IF v >= 0 THEN
            IF {Seqs}(h).Ver <> v THEN
              ERROR {{CollectionModifiedError}}
            END IF
          END IF
          {Each} = i < {Seqs}(h).Count
        END FUNCTION
        """),
      ("{Pop}", """
        SUB {Pop}(BYVAL h AS LONG)
          IF h = 0 THEN
            ERROR 91
          END IF
          IF {Seqs}(h).Count > 0 THEN
            {Seqs}(h).Count = {Seqs}(h).Count - 1
            {Seqs}(h).Ver = {Seqs}(h).Ver + 1
          END IF
        END SUB
        """),
      ("{Clear}", """
        SUB {Clear}(BYVAL h AS LONG)
          IF h = 0 THEN
            ERROR 91
          END IF
          {Seqs}(h).Count = 0
          {Seqs}(h).Ver = {Seqs}(h).Ver + 1
        END SUB
        """)
    ];

    private static readonly (string Placeholder, string Template)[] StoreTemplates = [
      ("{Res}", """
        FUNCTION {Res}(BYVAL n AS LONG)
          LOCAL s AS LONG, c AS LONG
          s = {Top}
          IF s + n > {Cap} THEN
            c = {Cap}
            IF c = 0 THEN
              c = 16
            END IF
            DO WHILE c < s + n
              c = c * 2
            LOOP
            IF c > {Limit} THEN
              c = {Limit}
            END IF
            IF s + n > c THEN
              ERROR 7
            END IF
            IF {Cap} = 0 THEN
              REDIM {A}(0 TO c - 1)
            ELSE
              REDIM PRESERVE {A}(0 TO c - 1)
            END IF
            {Cap} = c
          END IF
          {Top} = s + n
          {Res} = s
        END FUNCTION
        """),
      ("{New}", """
        FUNCTION {New}(BYVAL n AS LONG)
          {New} = {SeqNew}({Res}(n), n)
        END FUNCTION
        """),
      ("{Grow}", """
        SUB {Grow}(BYVAL h AS LONG, BYVAL need AS LONG)
          LOCAL c AS LONG, s AS LONG, i AS LONG, o AS LONG
          c = {Seqs}(h).Cap
          IF need > c THEN
            IF c < 4 THEN
              c = 4
            END IF
            DO WHILE c < need
              c = c * 2
            LOOP
            o = {Seqs}(h).Start
            IF o + {Seqs}(h).Cap = {Top} THEN
              s = {Res}(c - {Seqs}(h).Cap)
            ELSE
              s = {Res}(c)
              i = 0
              DO WHILE i < {Seqs}(h).Count
                {A}(s + i) = {A}(o + i)
                i = i + 1
              LOOP
              {Seqs}(h).Start = s
            END IF
            {Seqs}(h).Cap = c
          END IF
        END SUB
        """),
      ("{Add}", """
        SUB {Add}(BYVAL h AS LONG, BYVAL v AS {T})
          LOCAL n AS LONG
          n = {Len}(h)
          CALL {Grow}(h, n + 1)
          {A}({Seqs}(h).Start + n) = v
          {Seqs}(h).Count = n + 1
          {Seqs}(h).Ver = {Seqs}(h).Ver + 1
        END SUB
        """),
      ("{Ins}", """
        SUB {Ins}(BYVAL h AS LONG, BYVAL i AS LONG, BYVAL v AS {T})
          LOCAL n AS LONG, j AS LONG, s AS LONG
          n = {Len}(h)
          IF i < 0 OR i > n THEN
            ERROR 5
          END IF
          CALL {Grow}(h, n + 1)
          s = {Seqs}(h).Start
          j = n
          DO WHILE j > i
            {A}(s + j) = {A}(s + j - 1)
            j = j - 1
          LOOP
          {A}(s + i) = v
          {Seqs}(h).Count = n + 1
          {Seqs}(h).Ver = {Seqs}(h).Ver + 1
        END SUB
        """),
      ("{Del}", """
        SUB {Del}(BYVAL h AS LONG, BYVAL i AS LONG)
          LOCAL n AS LONG, j AS LONG, s AS LONG
          s = {At}(h, i, 5) - i
          n = {Seqs}(h).Count
          j = i
          DO WHILE j < n - 1
            {A}(s + j) = {A}(s + j + 1)
            j = j + 1
          LOOP
          {A}(s + n - 1) = {Zero}
          {Seqs}(h).Count = n - 1
          {Seqs}(h).Ver = {Seqs}(h).Ver + 1
        END SUB
        """),
      ("{Set}", """
        SUB {Set}(BYVAL h AS LONG, BYVAL i AS LONG, BYVAL v AS {T})
          {A}({At}(h, i, 5)) = v
          {Seqs}(h).Ver = {Seqs}(h).Ver + 1
        END SUB
        """),
      ("{Find}", """
        FUNCTION {Find}(BYVAL h AS LONG, BYVAL v AS {T})
          LOCAL i AS LONG, n AS LONG, s AS LONG
          n = {Len}(h)
          s = {Seqs}(h).Start
          {Find} = -1
          i = 0
          DO WHILE i < n
            IF {A}(s + i) = v THEN
              {Find} = i
              EXIT DO
            END IF
            i = i + 1
          LOOP
        END FUNCTION
        """),
      ("{To}", """
        SUB {To}(BYVAL h AS LONG, a() AS {T})
          LOCAL i AS LONG, n AS LONG, s AS LONG
          n = {Len}(h)
          s = {Seqs}(h).Start
          i = 0
          DO WHILE i < n
            a(i) = {A}(s + i)
            i = i + 1
          LOOP
        END SUB
        """),
      ("{Of}", """
        FUNCTION {Of}(a() AS {T})
          LOCAL i AS LONG, n AS LONG, h AS LONG, s AS LONG
          n = UBOUND(a) + 1
          h = {New}(n)
          s = {Seqs}(h).Start
          i = 0
          DO WHILE i < n
            {A}(s + i) = a(i)
            i = i + 1
          LOOP
          {Of} = h
        END FUNCTION
        """)
    ];
  }
}
