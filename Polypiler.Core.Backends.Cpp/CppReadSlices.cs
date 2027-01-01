using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>What <see cref="CppReadSlices"/> made views of.</summary>
/// <param name="Variables">The variables: nothing writes the elements they show until their last use.</param>
/// <param name="Parameters">The parameters by their numbers: they show what they are given while the function runs.</param>
internal sealed record CppReadPlaces(IReadOnlySet<(string Function, IrLocal Local)> Variables, IReadOnlySet<(string Function, int Index)> Parameters) {

  /// <summary>None.</summary>
  public static CppReadPlaces None { get; } = new(new HashSet<(string, IrLocal)>(), new HashSet<(string, int)>());

}

/// <summary>
/// The slices that are only read (#4592), a part of O0010: <c>const block = data.slice(i, i + 16)</c> is a new array the
/// statements behind it look into. Where nothing writes what it was copied from before its last use, and nothing gives the
/// place that holds this another value until then, the variable is a view of those elements, a
/// <c>std::span&lt;const T&gt;</c>.
/// </summary>
internal sealed class CppReadSlices {

  private readonly IrModule _module;
  private readonly Dictionary<string, IrFunction> _functions;
  private readonly Dictionary<string, CppSlice> _slices;
  private readonly CppCalledWrites _writes;
  private readonly IrEffectTable _effects;
  private readonly CppTables _tables;
  private readonly CppForms _forms;

  /// <summary>Whether a word outside of a view is another exception to the module than one outside of an array (#4714).</summary>
  private readonly bool _keepsWords;

  /// <summary>What the statements of a function write, <see langword="null"/> where it may be anything.</summary>
  private readonly Dictionary<string, List<IrExpr>?> _written = new(StringComparer.Ordinal);

  /// <summary>The containers of what is written that may get another length.</summary>
  private readonly HashSet<IrExpr> _resized = new(ReferenceEqualityComparer.Instance);

  /// <summary>The arguments of the calls in a function.</summary>
  private readonly Dictionary<string, List<(IrExpr Value, List<(string Function, int Index)> To)>> _given = new(StringComparer.Ordinal);

  /// <summary>The variables that are views, with the functions they are in.</summary>
  private readonly HashSet<(string Function, IrLocal Local)> _views = [];

  /// <summary>What each view shows a part of: a variable, a field or a global that is no such view itself.</summary>
  private readonly Dictionary<(string Function, IrLocal Local), IrExpr> _sources = [];

  /// <summary>The slices that are arguments and only read by the function that is given them.</summary>
  private readonly HashSet<IrExpr> _passing = new(ReferenceEqualityComparer.Instance);

  /// <summary>The views of slices that a call is given, as a join and a conversion of elements are: the slice is made for that view alone.</summary>
  private readonly HashSet<IrExpr> _shown = new(ReferenceEqualityComparer.Instance);

  /// <summary>The variables of a function that only hold arrays and lists that are made for them.</summary>
  private readonly Dictionary<string, HashSet<IrLocal>> _made = new(StringComparer.Ordinal);

  /// <summary>The parameters that are views: those a view is passed to.</summary>
  private readonly HashSet<(string Function, int Index)> _taking = [];

  /// <summary>The parameters that may be views.</summary>
  private readonly CppReadParameters _parameters;

  /// <summary>The functions that slice, each with the one that makes a view in its place.</summary>
  private readonly Dictionary<string, IrFunction> _viewing = new(StringComparer.Ordinal);

  private CppReadSlices(IrModule module, Dictionary<string, CppSlice> slices) {
    (this._module, this._slices, this._writes, this._effects) = (module, slices, new(module), IrEffectQuery.Of(module));
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._tables = new(module);
    this._forms = CppForms.Of(module, this._tables);
    this._keepsWords = CppExceptions.TellsRangesApart(module);
    this._parameters = new(module, this._writes, slices, (function, parameter) => this.KeepsWords(function.Body, parameter) || this._forms.Of(function.Name, parameter) is not { MayBeNull: false } || this.IsRow(function.Name, new IrLocalRef(parameter)) || this.MayWrite(function, [.. function.Body.Statements], new IrLocalRef(parameter), true), this.IsResized);
  }

  /// <summary>The module with its slices that are only read as views.</summary>
  /// <param name="module">The module as it is written, its views read-only where they are only read.</param>
  /// <param name="views">The variables that are views then: nothing writes the elements they show until their last use.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module, out CppReadPlaces views) {
    views = CppReadPlaces.None;
    var slices = module.Functions.Select(CppListCopies.SliceOf).OfType<CppSlice>().ToDictionary(slice => slice.Function.Name, StringComparer.Ordinal);
    // The forms of a module take their time: only one with such a declaration is asked for them.
    if (!module.Functions.Any(function => CppInPlace.Statements(function.Body).Any(statement => statement is IrDeclare { Initializer: { } first } && Source(first, slices) is not null) || IrTree.Nodes(function.Body).Any(node => node is IrCall or IrMethodCall && IrTree.Operands(node).Any(operand => Source(operand, slices) is not null || Shown(operand, slices) is not null))))
      return module;

    var found = new CppReadSlices(module, slices);
    foreach (var function in module.Functions.Where(function => !function.IsAsync && !IrSequences.IsIterator(function)))
      found.Find(function);
    found.Take();
    views = new(found._views.Select(view => (view.Function, View(view.Local))).ToHashSet(), found._taking);
    if (found._views.Count + found._passing.Count + found._shown.Count == 0)
      return module;

    module = found.Rewritten();
    found._taking.UnionWith(found._viewing.Values.Select(viewing => (viewing.Name, 0)));
    return module;
  }

  /// <summary>What a module is asked for the writes to its containers alone.</summary>
  /// <param name="module">The module.</param>
  public static CppReadSlices Writes(IrModule module) => new(module, []);

  /// <summary>Whether a variable holds the same container with the same elements in front of and behind some statements.</summary>
  /// <param name="function">The function the statements are of.</param>
  /// <param name="local">The variable, which no closure captures.</param>
  /// <param name="statements">The statements.</param>
  public bool IsKept(IrFunction function, IrLocal local, List<IrStmt> statements)
    => new IrLocalRef(local) is var source && this.Stays(source, statements, []) && !this.IsRow(function.Name, source) && !this.MayWrite(function, statements, source);

  /// <summary>Whether every use of a variable in a block reads an element or the length of what it holds, or makes something new of it.</summary>
  /// <param name="block">The block.</param>
  /// <param name="local">The variable: an array, a list or a view.</param>
  /// <param name="passed">What a node only passes to a function that reads it; <see langword="null"/> where nothing is passed on.</param>
  public static bool OnlyRead(IrBlock block, IrLocal local, Func<IrExpr, IEnumerable<IrExpr>>? passed = null) {
    var nodes = IrTree.Nodes(block).ToList();
    // A view that is kept shows the elements longer than anything names the variable.
    var ending = nodes.SelectMany(Ending).ToHashSet<IrExpr>(ReferenceEqualityComparer.Instance);
    var reads = nodes.Count(node => ReadBy(node) is { } read && Names(read, local) && (node is not IrIntrinsic { Op: IrIntrinsicOp.ViewOf } || ending.Contains(node)));
    if (passed is not null)
      reads += nodes.SelectMany(passed).Count(value => Names(value, local));
    // An element that is stepped or passed by reference is a node of its own as well, and is not only read.
    return nodes.Count(node => Names(node, local)) == reads - nodes.SelectMany(Written).Count(written => Names(written, local));
  }

  /// <summary>The views that end with the operation or the call that is given them: nothing it gives back shows their elements.</summary>
  private static IEnumerable<IrExpr> Ending(IrExpr node) => node switch {
    IrIntrinsic operation => CppReadViews.Read(operation),
    IrCall { Type: { IsView: false, IsMemory: false } } call => call.Arguments.SelectMany(CppReadViews.Views),
    _ => []
  };

  /// <summary>The container of an element a node steps or makes a reference of.</summary>
  private static IEnumerable<IrExpr> Written(IrExpr node) => node switch {
    IrRef { Place: var place } => Holder(place),
    IrStep { Target: var place } => Holder(place),
    _ => []
  };

  private static IEnumerable<IrExpr> Holder(IrExpr place) => CppReferences.Holder(place) is { Type.IsObject: false } holder ? [holder] : [];

  /// <summary>The variable as a view of the elements it held.</summary>
  private static IrLocal View(IrLocal local) => local with { Type = IrType.ReadOnlySpan(local.Type.Element!) };

  private static bool IsWord(IrExpr node) => node is IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig };

  private static bool Names(IrExpr node, IrLocal local) => node is IrLocalRef { Local: var named } && named == local;

  /// <summary>What a node reads an element or the length of, or copies; <see langword="null"/> for any other node.</summary>
  private static IrExpr? ReadBy(IrExpr node) => node switch {
    IrArrayLoad load => load.Array,
    IrArrayLength length => length.Array,
    IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount or IrCollectionOp.ListCopyToArray, Arguments: [var list, ..] } => list,
    IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [{ Type.IsArray: true } array] } => array,
    IrIntrinsic { Op: IrIntrinsicOp.ViewLength or IrIntrinsicOp.ViewToArray or IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig, Arguments: [var read, ..] } => read,
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type: { Kind: IrTypeKind.ReadOnlySpan, IsVolatile: false }, Arguments: [var viewed, ..] } => viewed,
    _ => null
  };

  /// <summary>The variable, field or global whose elements a value copies a part of; <see langword="null"/> for any other value.</summary>
  private static IrExpr? Source(IrExpr value, Dictionary<string, CppSlice> slices) => value is not { Type: { IsArray: true } or { IsList: true } } || !value.Type.Element!.IsNumeric ? null : value switch {
    IrCall { Function: var name, Arguments: [var list, ..] } when slices.ContainsKey(name) && CppAppends.IsPath(list) => list,
    IrCollection { Op: IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray, Arguments: [var array] } => Source(array, slices),
    IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type: { Kind: IrTypeKind.ReadOnlySpan, IsVolatile: false }, Arguments: [var container, _, ..] }] }
      when CppForm.IsContainer(container.Type) && CppAppends.IsPath(container) => container,
    _ => null
  };

  /// <summary>The slice a view shows all elements of; <see langword="null"/> for any other value.</summary>
  private static IrExpr? Shown(IrExpr value, Dictionary<string, CppSlice> slices)
    => value is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type: { Kind: IrTypeKind.ReadOnlySpan, IsVolatile: false }, Arguments: [var copied] } && Source(copied, slices) is not null ? copied : null;

  private void Find(IrFunction function) {
    var captured = CppInPlace.Captured(function.Body);
    var declared = CppLookingParameters.Given(function.Body).Concat(function.Parameters).CountBy(local => local).ToDictionary();
    foreach (var block in CppTakenRows.Blocks(function.Body))
      for (var index = 0; index < block.Statements.Count; ++index)
        if (block.Statements[index] is IrDeclare { Local: { IsReference: false } local, Initializer: { } first } && this.SourceOf(function.Name, first) is { } source && declared[local] == 1 && !captured.Contains(local)) {
          var behind = block.Statements.Skip(index + 1).ToList();
          var last = behind.FindLastIndex(statement => IrTree.Nodes(new IrBlock([statement])).Any(node => Names(node, local)));
          // Behind the last use nothing reads the view, whatever becomes of the elements.
          var until = behind.GetRange(0, last + 1);
          if (last >= 0 && OnlyRead(new(until), local, this.Reads) && !this.KeepsWords(new(until), local) && this.Stays(source, until, captured) && !this.IsRow(function.Name, source) && !this.MayWrite(function, until, source))
            this._sources[(function.Name, local)] = this._views.Add((function.Name, local)) ? source : throw new InvalidOperationException();
        }

    // What is sliced for a call alone, while nothing the call evaluates or runs writes it.
    foreach (var node in IrTree.Nodes(function.Body)) {
      foreach (var (value, to) in this._writes.Arguments(node))
        if (to.All(place => this._parameters.Contains(place.Function, place.Index)) && IsReadDuring(node, value))
          this._passing.Add(value);
      if (node is IrCall { Type: { IsView: false, IsMemory: false } } call)
        this._shown.UnionWith(call.Arguments.Where(argument => Shown(argument, this._slices) is { } copied && IsReadDuring(call, copied)));
    }

    // Whether nothing writes what a slice is taken from while a call is evaluated.
    bool IsReadDuring(IrExpr node, IrExpr value) {
      List<IrStmt> statements = [new IrExprStmt(node)];
      return this.SourceOf(function.Name, value) is { } source && !this.IsRow(function.Name, source) && this.Stays(source, statements, captured) && !this.MayWrite(function, statements, source);
    }
  }

  /// <summary>Whether a variable has to stay an array or a list for the words that are read from it: one outside of a view is another exception to the module.</summary>
  private bool KeepsWords(IrBlock block, IrLocal local) => this._keepsWords && IrTree.Nodes(block).Any(node => IsWord(node)
    && Names(((IrIntrinsic)node).Arguments[0] is IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [var list] } ? list : ((IrIntrinsic)node).Arguments[0], local));

  /// <summary>Whether statements give the place of a container no other one.</summary>
  private bool Stays(IrExpr source, List<IrStmt> statements, IEnumerable<IrLocal> captured)
    => CppRowReferences.Stays(source, new HashSet<IrLocal>([.. CppLookingParameters.Given(new(statements)), .. captured]), this._writes.Of(statements));

  /// <summary>Whether what an argument is may get another length, or another container, by the operands beside it: a view made in front of them would not show that.</summary>
  private bool IsResized(IrFunction function, IrExpr value, List<IrExpr> beside) {
    if (!beside.SelectMany(IrTree.Nodes).Any(node => node is IrCall or IrMethodCall or IrNew or IrInvoke or IrBind or IrBlockValue or IrAwait || (node is IrCollection operation && !CppCallEffects.IsRead(operation.Op))))
      return false;

    List<IrStmt> statements = [.. beside.Select(other => new IrExprStmt(other))];
    // What a call or a constructor gives may be a container something else holds.
    return Source(value, this._slices) is null && (!CppAppends.IsPath(value) || this.MayWrite(function, statements, value, true)
      || !this.Stays(value, statements, CppInPlace.Captured(function.Body)));
  }

  /// <summary>What a slice is taken of: where that is a view of a part itself, what that one shows.</summary>
  private IrExpr? SourceOf(string function, IrExpr value) => Source(value, this._slices) is not { } source ? null
    : source is IrLocalRef { Local: var whole } && this._sources.TryGetValue((function, whole), out var shown) ? shown : source;

  /// <summary>What a node passes to a function that only reads it.</summary>
  private IEnumerable<IrExpr> Reads(IrExpr node) => node is IrCall { Function: var name, Arguments: [var list, ..] } && this._slices.ContainsKey(name) ? [list]
    : this._writes.Arguments(node).Where(argument => argument.To.All(place => this._parameters.Contains(place.Function, place.Index))).Select(argument => argument.Value);

  /// <summary>Finds the parameters that are views: those a view is passed to, with all methods of the slot, and those they are passed on to.</summary>
  private void Take() {
    var open = new Queue<(string Function, int Index)>();
    void Add(IEnumerable<(string Function, int Index)> places) {
      // A slice of a view calls the function that makes one instead.
      foreach (var place in places.Where(place => !this._slices.ContainsKey(place.Function)).Where(this._taking.Add))
        open.Enqueue(place);
    }

    foreach (var function in this._module.Functions)
      foreach (var (value, to) in IrTree.Nodes(function.Body).SelectMany(this._writes.Arguments))
        if (this._passing.Contains(value) || (value is IrLocalRef { Local: var given } && this._views.Contains((function.Name, given))))
          Add(to);
    while (open.TryDequeue(out var place)) {
      Add(this._parameters.Slot(place.Function).Select(other => (other, place.Index)));
      var function = this._functions[place.Function];
      foreach (var (value, to) in IrTree.Nodes(function.Body).SelectMany(this._writes.Arguments))
        if (Names(value, function.Parameters[place.Index]))
          Add(to);
    }
  }

  private bool IsRow(string function, IrExpr place) => place is IrLocalRef { Local: var local } && this._tables.Rows.Of(function, local) is not null;

  // What is written while the view is read.

  /// <summary>Whether statements, or what they call, may write an element of a container or change its length.</summary>
  /// <param name="function">The function the statements are of.</param>
  /// <param name="statements">The statements.</param>
  /// <param name="source">The container.</param>
  /// <param name="isLength">Whether only its length is asked for.</param>
  private bool MayWrite(IrFunction function, List<IrStmt> statements, IrExpr source, bool isLength = false) {
    bool Counts(IrExpr written) => !isLength || this._resized.Contains(written);

    if (this._writes.Reached(statements) is not { } reached || this.Written(new(statements)) is not { } own || own.Any(written => Counts(written) && this.MayBe(function, written, false, function, source)))
      return true;

    foreach (var name in reached)
      if (this._functions.TryGetValue(name, out var called)) {
        if (!this._written.TryGetValue(name, out var written))
          this._written[name] = written = this.Written(called.Body);
        if (written is null || written.Any(container => Counts(container) && this.MayBeGiven(called, container, reached, function, statements, source, [])))
          return true;
      }

    return false;
  }

  /// <summary>The containers and the views a block writes into itself, what it calls aside; <see langword="null"/> where it may be any.</summary>
  private List<IrExpr>? Written(IrBlock block) {
    var statements = CppInPlace.Statements(block).Concat(CppInPlace.Closures(block).SelectMany(lambda => CppInPlace.Statements(lambda.Body))).ToList();
    // The text of an object is code of the program; a reference that is given to the function may be one to any element.
    if (statements.Any(statement => statement is IrWriteLine { Value.Type.IsObject: true }) || statements.Any(statement => statement is IrRefStore or IrAssign { Local.IsReference: true }) || IrTree.Nodes(block).Any(node => node is IrStep { Target: IrRefLoad or IrLocalRef { Local.IsReference: true } }))
      return null;

    var written = statements.OfType<IrStore>().Select(store => store.Array).ToList();
    foreach (var node in IrTree.Nodes(block))
      switch (node) {
        // What they run is looked through by itself.
        case IrCall or IrNew or IrMethodCall or IrInvoke:
          break;
        case IrRef or IrStep:
          written.AddRange(Written(node));
          break;
        case IrCollection operation:
          if (!CppCallEffects.IsRead(operation.Op))
            written.Add(operation.Arguments[0]);
          if (!CppCallEffects.IsRead(operation.Op) && operation.Op != IrCollectionOp.ListSet)
            this._resized.Add(operation.Arguments[0]);
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig or IrIntrinsicOp.ViewFill } work:
          written.Add(work.Arguments[0]);
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy } copy:
          written.Add(copy.Arguments[1]);
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy:
          written.Add(copy.Arguments[2]);
          break;
        // Who writes through a view is found where that is done.
        case IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret }:
          break;
        case IrIntrinsic operation when CppReadViews.OnlyReads(operation):
          break;
        default:
          if (this._effects.Node(node) is var summary && (summary.WritesEverything || summary.Writes.Any(place => place.Kind == IrPlaceKind.Elements)))
            return null;
          break;
      }

    return written;
  }

  /// <summary>
  /// Whether what a called function writes may be the container of a source. A parameter it gives no other value is what the
  /// calls among the statements and in the functions they reach give it, and nothing else.
  /// </summary>
  private bool MayBeGiven(IrFunction writer, IrExpr written, IReadOnlySet<string> reached, IrFunction reader, List<IrStmt> statements, IrExpr source, HashSet<(string Function, IrLocal Parameter)> asked) {
    while (written is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice } view)
      written = view.Arguments[0];
    if (!CppForm.IsContainer(written.Type) || written.Type.Element != source.Type.Element || written is not IrLocalRef { Local: { IsReference: false } parameter } || !writer.Parameters.Contains(parameter) || CppLookingParameters.Given(writer.Body).Contains(parameter))
      return this.MayBe(writer, written, true, reader, source);
    if (!asked.Add((writer.Name, parameter)))
      return false;

    var place = (writer.Name, writer.Parameters.TakeWhile(other => other != parameter).Count());
    // An argument may be a choice of containers, or what a call makes of one: each it names counts.
    var own = statements.SelectMany(IrTree.Nodes).SelectMany(this._writes.Arguments).Where(argument => argument.To.Contains(place)).Select(argument => argument.Value).ToList();
    var others = reached.Where(this._functions.ContainsKey).SelectMany(name => this.Given(this._functions[name]).Where(argument => argument.To.Contains(place)).Select(argument => (Caller: this._functions[name], argument.Value))).ToList();
    return own.Count + others.Count == 0
      || own.Any(value => this.MayBe(reader, value, false, reader, source) || (source is IrLocalRef { Local: var held } && IrTree.Nodes(value).Any(node => Names(node, held))))
      || others.Any(other => IrTree.Nodes(other.Value).Append(other.Value).Any(value => CppForm.IsContainer(value.Type) && this.MayBeGiven(other.Caller, value, reached, reader, statements, source, asked)));
  }

  /// <summary>The arguments of the calls in a function, each with the parameters it is given to.</summary>
  private List<(IrExpr Value, List<(string Function, int Index)> To)> Given(IrFunction function) {
    if (!this._given.TryGetValue(function.Name, out var given))
      this._given[function.Name] = given = [.. IrTree.Nodes(function.Body).SelectMany(this._writes.Arguments)];
    return given;
  }

  /// <summary>Whether what is written may be the container of a source: it has elements of its type, and none of the two is a value of its own in C++.</summary>
  /// <param name="writer">The function that writes.</param>
  /// <param name="written">What it writes into.</param>
  /// <param name="isCalled">Whether that is a call the function with the view makes: its variables are others then, also where it is the same function.</param>
  /// <param name="reader">The function with the view.</param>
  /// <param name="source">What the view is made of.</param>
  private bool MayBe(IrFunction writer, IrExpr written, bool isCalled, IrFunction reader, IrExpr source) {
    while (written is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice } view)
      written = view.Arguments[0];
    // Of another view nobody knows what it shows.
    if (!CppForm.IsContainer(written.Type))
      return true;
    if (written.Type.Element != source.Type.Element)
      return false;
    if (!isCalled && written is IrLocalRef { Local: var left } && source is IrLocalRef { Local: var right } && left == right)
      return true;
    // What a called function makes is newer than what the view shows, and what this one makes is none it was given.
    if (this.IsMade(writer, written) && (isCalled || this.IsMade(reader, source) || IsGiven(reader, source)))
      return false;
    // A parameter of what is called may be any container, one a variable holds by value too.
    if (this.IsOwn(writer, written) || (this.IsOwn(reader, source) && !(isCalled && written is IrLocalRef { Local: var parameter } && writer.Parameters.Contains(parameter))))
      return false;

    return !(written is IrFieldLoad { Field: var one } && source is IrFieldLoad { Field: var other } && one != other && (this._forms.Of(one) is { IsShared: false } || this._forms.Of(other) is { IsShared: false }));
  }

  /// <summary>Whether a place is a variable that only ever holds arrays and lists that were made for it.</summary>
  private bool IsMade(IrFunction function, IrExpr place) {
    if (place is not IrLocalRef { Local: var local })
      return false;
    if (!this._made.TryGetValue(function.Name, out var made)) {
      var statements = CppInPlace.Statements(function.Body).ToList();
      made = [.. statements.OfType<IrDeclare>().Where(declare => !declare.Local.IsReference && declare.Initializer is { } first && this.IsNew(first)).Select(declare => declare.Local)];
      made.ExceptWith(statements.OfType<IrAssign>().Where(assign => !this.IsNew(assign.Value)).Select(assign => assign.Local));
      // What a loop, a reference or an expression gives one may be any.
      var others = CppLookingParameters.Given(function.Body).ToList();
      foreach (var statement in statements)
        others.Remove(statement switch { IrDeclare { Local: var declared } => declared, IrAssign { Local: var assigned } => assigned, _ => null! });
      made.ExceptWith(others);
      made.ExceptWith(CppInPlace.Captured(function.Body));
      this._made[function.Name] = made;
    }

    return made.Contains(local);
  }

  /// <summary>Whether an expression makes an array or a list no other place holds.</summary>
  private bool IsNew(IrExpr value) => value switch {
    IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.ViewToArray } => true,
    IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray } => true,
    IrCall { Function: var name } => this._slices.ContainsKey(name),
    _ => false
  };

  /// <summary>Whether a place is a parameter that holds what the function was given.</summary>
  private static bool IsGiven(IrFunction function, IrExpr place) => place is IrLocalRef { Local: { IsReference: false } parameter } && function.Parameters.Contains(parameter) && !CppLookingParameters.Given(function.Body).Contains(parameter);

  /// <summary>Whether a place is a variable that holds its container by value: no other place is that one.</summary>
  private bool IsOwn(IrFunction function, IrExpr place) => place is IrLocalRef { Local: { IsReference: false } local } && !function.Parameters.Contains(local)
    && this._forms.Of(function.Name, local) is { IsShared: false } && this._tables.Rows.Of(function.Name, local) is null;

  // The module with its views.

  private IrModule Rewritten() {
    var functions = this._module.Functions.Select(function => new Rewriter(this, function).Run()).ToList();
    return CppOperatorCalls.WithoutEmptied(this._module, this._module with { Functions = [.. functions, .. this._viewing.Values] });
  }

  /// <summary>The function that makes a view where another one makes a slice.</summary>
  private IrFunction Viewing(string slice) {
    if (this._viewing.TryGetValue(slice, out var viewing))
      return viewing;

    var name = slice + "View";
    while (this._functions.ContainsKey(name))
      name += "s";
    return this._viewing[slice] = this._slices[slice].Viewing(name);
  }

  /// <summary>Writes a function with its views.</summary>
  private sealed class Rewriter(CppReadSlices found, IrFunction function) : CppMapper {

    private readonly HashSet<IrLocal> _taken = [.. function.Parameters.Where((_, index) => found._taking.Contains((function.Name, index)))];

    public IrFunction Run() => function with { Parameters = [.. function.Parameters.Select(this.Local)], Locals = [.. function.Locals.Select(this.Local)], Body = this.Block(function.Body) };

    private bool IsView(IrLocal local) => found._views.Contains((function.Name, local)) || this._taken.Contains(local);

    private IrLocal Local(IrLocal local) => this.IsView(local) ? View(local) : local;

    protected override IrStmt Statement(IrStmt statement) => statement is IrDeclare { Local: var local, Initializer: { } first } declare && this.IsView(local)
      ? declare with { Local = this.Local(local), Initializer = this.Viewed(first) }
      : base.Statement(statement);

    protected override IrExpr Value(IrExpr expression) {
      // The list a word is read from is named in a copy (CppWordCalls), a view itself.
      if (IsWord(expression) && expression is IrIntrinsic { Arguments: [IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [IrLocalRef { Local: var held } list] }, var index] } load && this.IsView(held))
        return load with { Arguments = [new IrLocalRef(this.Local(held)) { Origins = list.Origins }, this.Value(index)] };
      if (ReadBy(expression) is IrLocalRef { Local: var local } name && this.IsView(local))
        return this.Read(expression, new IrLocalRef(this.Local(local)) { Origins = name.Origins }) with { Origins = expression.Origins };
      // A slice of a view that is more than read is a list of its elements.
      if (expression is IrCall { Arguments: [IrLocalRef { Local: var sliced }, ..] } slice && this.IsView(sliced) && found._slices.ContainsKey(slice.Function))
        return new IrCollection(IrCollectionOp.ListFromArray, slice.Type, [new IrIntrinsic(IrIntrinsicOp.ViewToArray, IrType.Array(slice.Type.Element!), [this.Viewed(slice)])]) { Origins = expression.Origins };

      if (found._shown.Contains(expression))
        return this.Viewed(((IrIntrinsic)expression).Arguments[0]) with { Origins = expression.Origins };

      return expression switch {
        IrCall call => call with { Arguments = this.Arguments(call, call.Arguments) },
        IrMethodCall call => call with { Target = call.Target is { } target ? this.Value(target) : null, Arguments = this.Arguments(call, call.Arguments) },
        _ => this.Inside(expression)
      };
    }

    private List<IrExpr> Arguments(IrExpr call, IReadOnlyList<IrExpr> arguments)
      => [.. found._writes.Arguments(call).Zip(arguments, (argument, value) => argument.To.Any(found._taking.Contains) ? this.Passed(value) : this.Value(value))];

    /// <summary>An argument as the view a parameter takes.</summary>
    private IrExpr Passed(IrExpr value) => value is IrLocalRef { Local: var local } && this.IsView(local) ? new IrLocalRef(this.Local(local)) { Origins = value.Origins }
      : found._passing.Contains(value) ? this.Viewed(value)
      : new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(value.Type.Element!), [this.Value(value)]) { Origins = value.Origins };

    /// <summary>A read of an array or a list as the one of a view.</summary>
    private IrExpr Read(IrExpr read, IrExpr view) => read switch {
      IrArrayLoad load => new IrArrayLoad(view, this.Value(load.Index)),
      IrCollection { Op: IrCollectionOp.ListGet, Arguments: [_, var index] } => new IrArrayLoad(view, this.Value(index)),
      IrCollection { Op: IrCollectionOp.ListCopyToArray } => new IrIntrinsic(IrIntrinsicOp.ViewToArray, read.Type, [view]),
      IrCollection { Op: IrCollectionOp.ListFromArray } => new IrCollection(IrCollectionOp.ListFromArray, read.Type, [new IrIntrinsic(IrIntrinsicOp.ViewToArray, IrType.Array(view.Type.Element!), [view])]),
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments.Count: 1 } => view,
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf } part => new IrIntrinsic(IrIntrinsicOp.Slice, view.Type, [view, .. part.Arguments.Skip(1).Select(this.Value)]),
      IrIntrinsic operation => operation with { Arguments = [view, .. operation.Arguments.Skip(1).Select(this.Value)] },
      _ => new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [view])
    };

    /// <summary>What a slice copies, where it is.</summary>
    private IrExpr Viewed(IrExpr copied) {
      if (copied is IrCollection { Arguments: [var array] })
        return this.Viewed(array);
      if (copied is not IrCall { Function: var name, Arguments: var arguments })
        return this.Value(((IrIntrinsic)copied).Arguments[0]);

      var viewing = found.Viewing(name);
      return new IrCall(viewing.Name, viewing.ReturnType, [this.Passed(arguments[0]), .. arguments.Skip(1).Select(this.Value)]) { Origins = copied.Origins };
    }

  }

}
