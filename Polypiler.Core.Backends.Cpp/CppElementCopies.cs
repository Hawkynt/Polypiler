using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Copies nobody but the next step reads (#4365), a part of O0010. The frontends write <c>Uint32Array.from(bytes)</c> as a copy of
/// the bytes, a loop that converts each and a copy of the result. A loop that only converts is one call of a function that takes a
/// read-only view here, for which the writer has the constructor of a range, <c>std::vector&lt;std::uint32_t&gt;(b.begin(), b.end())</c>;
/// a copy made for it alone is not written, nor is one of its result where nothing else names that. A loop over a variable, which
/// converts the elements or takes them as they are, is such a declaration as well (#4765), also where the statement in front of it
/// gives the length a name, which goes where nothing else reads it (#4774).
/// </summary>
internal sealed class CppElementCopies : CppMapper {

  /// <summary>The functions that copy an array or a list element by element.</summary>
  private readonly Dictionary<string, CppCopyLoop> _copying;

  private readonly HashSet<string> _names;

  /// <summary>The functions of the copies: one for each, as C++ writes none of them, so that each has a result of its own form.</summary>
  private readonly List<IrFunction> _made = [];

  /// <summary>How often the function at hand names each variable, a value it is given included.</summary>
  private Dictionary<IrLocal, int> _uses = [];

  /// <summary>The variables of the function at hand no statement is left of.</summary>
  private readonly HashSet<IrLocal> _gone = [];

  private CppElementCopies(IrModule module, Dictionary<string, CppCopyLoop> copying)
    => (this._copying, this._names) = (copying, module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal));

  /// <summary>The module with its element by element copies made from where the elements are.</summary>
  /// <param name="module">The legalized module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var copying = module.Functions.Where(function => !function.IsPublic).Select(function => (function.Name, Loop: CppCopyLoop.Whole(function)))
      .Where(copy => copy.Loop is { IsRange: true, Source.Type.IsView: false }).ToDictionary(copy => copy.Name, copy => copy.Loop!, StringComparer.Ordinal);
    var copies = new CppElementCopies(module, copying);
    var functions = module.Functions.Select(copies.Function).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module
      : CppOperatorCalls.WithoutEmptied(module, module with { Functions = [.. functions, .. copies._made] });
  }

  /// <summary>The functions that copy the elements of a view, which the writer has a constructor for: nothing but a call names them.</summary>
  /// <param name="module">The module as it is written.</param>
  public static HashSet<string> Written(IrModule module)
    => CppJoins.OnlyCalled(module, function => !function.IsPublic && CppCopyLoop.Whole(function) is { IsRange: true, Source.Type: { Kind: IrTypeKind.ReadOnlySpan, IsVolatile: false } });

  /// <summary>What a copy is made of: the container itself where the copy is one of all its elements, down to the first one.</summary>
  /// <param name="copied">The value copied.</param>
  public static IrExpr Origin(IrExpr copied) => copied switch {
    IrCollection { Op: IrCollectionOp.ListCopyToArray or IrCollectionOp.ListFromArray, Arguments: [var elements] } => Origin(elements),
    IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [{ Type.IsVolatile: false } view] } => view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.Kind: IrTypeKind.Array or IrTypeKind.List } container] } ? Origin(container) : view,
    _ => copied
  };

  private IrFunction Function(IrFunction function) {
    // The functions that stand for the constructor of a range are read by their bodies.
    if (!function.IsPublic && CppCopyLoop.Whole(function) is not null)
      return function;

    var before = this._made.Count;
    this._gone.Clear();
    this._uses = IrTree.Nodes(function.Body).OfType<IrLocalRef>().Select(reference => reference.Local).Concat(CppLookingParameters.Given(function.Body))
      .GroupBy(local => local).ToDictionary(uses => uses.Key, uses => uses.Count());
    var body = this.Block(function.Body);
    return this._made.Count == before && this._gone.Count == 0 ? function : function with { Body = body, Locals = [.. function.Locals.Where(local => !this._gone.Contains(local))] };
  }

  protected override IrExpr Value(IrExpr expression) {
    var inside = this.Inside(expression);
    return inside is IrCall { Function: var name, Arguments: [var copied] } call && this._copying.TryGetValue(name, out var loop) ? this.Copy(loop, copied) with { Origins = call.Origins } : inside;
  }

  /// <summary>A block with each loop that only converts or copies as the declaration of what it makes, and what is made for the next statement alone in it.</summary>
  protected override IrBlock Block(IrBlock block) {
    var (statements, written) = (block.Statements, new List<IrStmt>());
    for (var index = 0; index < statements.Count; ++index) {
      var made = this.Converted(statements, index);
      if (made is not null)
        ++index;
      else if ((made = this.Copied(statements, index)) is null) {
        written.Add(this.Statement(statements[index]));
        continue;
      }

      // The length the loop ran to stands right in front of it.
      if (index > 0 && CppCopyLoop.LengthIn(statements[index - 1]) is var (length, _) && this._gone.Contains(length))
        written.RemoveAt(written.Count - 1);

      index += CppCopyLoop.Length - 1;
      // The declaration, the store of the loop and what the next statement does with it.
      if (index + 1 < statements.Count && this._uses[made.Local] == 3 && Taking(statements[index + 1], made) is { } next) {
        this._gone.Add(made.Local);
        written.Add(next);
        ++index;
      } else
        written.Add(made);
    }

    return new(written) { Origins = block.Origins };
  }

  /// <summary>The declaration that stands for a copy, and a loop behind it that alone reads it.</summary>
  private IrDeclare? Converted(IReadOnlyList<IrStmt> statements, int index) {
    if (statements[index] is not IrDeclare { Local: var source, Initializer: { } copied } declare || ReferenceEquals(Origin(copied), copied)
        || this.LoopAt(statements, index + 1) is not { } loop || loop.Source != source
        // The declaration, the two lengths and the element.
        || this._uses[source] != 4)
      return null;

    this._gone.UnionWith([source, loop.At]);
    var value = this.Value(copied);
    return new(loop.Copy, loop.IsSame ? value : this.Copy(loop, value)) { Origins = declare.Origins };
  }

  /// <summary>The declaration that stands for a loop over a variable that is read elsewhere as well (#4765): a copy of it, or the constructor of a range.</summary>
  private IrDeclare? Copied(IReadOnlyList<IrStmt> statements, int index) {
    if (this.LoopAt(statements, index) is not { Source: { Type.IsVolatile: false } source } loop
        // A view is one of numbers.
        || !(source.Type.IsList || loop.From.IsNumeric))
      return null;

    this._gone.Add(loop.At);
    if (Named(statements, index) is var (length, _) && this._uses[length] == 1 + statements.Skip(index).Take(CppCopyLoop.Length).SelectMany(IrTree.Nodes).Count(node => node is IrLocalRef { Local: var read } && read == length))
      this._gone.Add(length);

    var elements = new IrLocalRef(source);
    return new(loop.Copy, loop.IsSame ? Whole(elements) : this.Copy(loop, elements)) { Origins = statements[index].Origins };
  }

  /// <summary>The loop that starts at a statement, where a copy or a range does the same and nothing else reads its counter.</summary>
  private CppCopyLoop? LoopAt(IReadOnlyList<IrStmt> statements, int first) => CppCopyLoop.Find(statements, first, Named(statements, first)) is { } loop && (loop.IsRange || loop.IsSame)
    // The declaration, the test, the step and the two indices.
    && this._uses[loop.At] == 6 ? loop : null;

  /// <summary>The length the statement in front of a loop names: nothing runs between the two that could change it.</summary>
  private static (IrLocal Length, IrLocal Source)? Named(IReadOnlyList<IrStmt> statements, int first) => first > 0 ? CppCopyLoop.LengthIn(statements[first - 1]) : null;

  /// <summary>An array with the elements of an array, a list or a view.</summary>
  private static IrExpr Whole(IrExpr elements) {
    var (element, array) = (elements.Type.Element!, IrType.Array(elements.Type.Element!));
    return elements.Type switch {
      { IsList: true } => new IrCollection(IrCollectionOp.ListCopyToArray, array, [elements]),
      { IsView: true } => new IrIntrinsic(IrIntrinsicOp.ViewToArray, array, [elements]),
      _ => new IrIntrinsic(IrIntrinsicOp.ViewToArray, array, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(element), [elements])])
    };
  }

  /// <summary>A statement that copies an array, makes a text of it, or gives it on, with the new array itself; <see langword="null"/> for one that does something else first.</summary>
  private static IrStmt? Taking(IrStmt statement, IrDeclare made) {
    var value = statement switch {
      IrDeclare declare => declare.Initializer,
      IrAssign assign => assign.Value,
      IrReturn result => result.Value,
      IrGlobalAssign assign => assign.Value,
      IrFieldStore { Target: IrLocalRef } store => store.Value,
      _ => null
    };
    IrExpr? taken = value switch {
      IrLocalRef => value,
      IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [IrLocalRef array] } => array,
      IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnits, Arguments: [IrLocalRef array] } => array,
      IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [IrLocalRef array] }] } => array,
      _ => null
    };
    if (taken is not IrLocalRef { Local: var local } || local != made.Local)
      return null;

    IrExpr given = value switch {
      IrCollection list => list with { Arguments = [made.Initializer!] },
      IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnits } text => text with { Arguments = [made.Initializer!] },
      _ => made.Initializer!
    };
    return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(part => ReferenceEquals(part, value) ? given : part)], IrTree.Blocks(statement));
  }

  /// <summary>The call that makes the converted copy of an array or a list.</summary>
  private IrCall Copy(CppCopyLoop loop, IrExpr source) {
    var (from, to) = (IrType.ReadOnlySpan(loop.From), loop.Copy.Type);
    var name = Enumerable.Range(this._made.Count, int.MaxValue - this._made.Count).Select(number => $"$copy{number}").First(this._names.Add);
    this._made.Add(Converting(name, from, to));
    var array = source.Type.IsList ? new IrCollection(IrCollectionOp.ListCopyToArray, IrType.Array(source.Type.Element!), [source]) : source;
    return new(name, to, [array.Type == from ? array : new IrIntrinsic(IrIntrinsicOp.ViewOf, from, [array])]);
  }

  /// <summary>A function that makes an array of the elements of a view, each converted, which the writer has a constructor for.</summary>
  /// <param name="name">Its name.</param>
  /// <param name="from">The type of the view.</param>
  /// <param name="to">The type of the array.</param>
  public static IrFunction Converting(string name, IrType from, IrType to) {
    var (view, copy, at) = (new IrLocal("a", from), new IrLocal("r", to), new IrLocal("i", IrType.I32));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    var length = new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [Ref(view)]);
    return new(name, false, to, [view], [copy, at], new([
      new IrDeclare(copy, new IrNewArray(to, length)),
      new IrDeclare(at, new IrConst(IrType.I32, 0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(at), length), new([
        new IrStore(Ref(copy), Ref(at), new IrConvert(to.Element!, new IrArrayLoad(Ref(view), Ref(at)))),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, Ref(at), new IrConst(IrType.I32, 1)))
      ])),
      new IrReturn(Ref(copy))
    ]));
  }

}
