using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The constant texts a module only carries (#4078): stored, passed on and written out, but never asked for their
/// length, a unit, their order or a part, nor returned by an exported function. Joined to others a text is still
/// carried, and whether it is empty is no question about its units. The icon and the flag of an algorithm are
/// such texts. Nobody can tell how many units one has, so it is UTF-8 in a <c>std::string</c>, and
/// a character above U+00FF in it leaves the other strings of the module what they are.
/// </summary>
/// <remarks>The text goes where <see cref="CppForms"/> sees a string flow. Whatever is not known to hand a text on looks into it.</remarks>
internal sealed class CppCarriedTexts {

  private readonly CppForms _forms;
  private readonly HashSet<CppForm> _read = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<IrExpr> _emptiness = new(ReferenceEqualityComparer.Instance);
  private readonly List<(CppForm Target, CppForm Source)> _joins = [];
  private readonly HashSet<object> _carried = new(ReferenceEqualityComparer.Instance);
  private readonly bool _readsMessages;
  private readonly bool _writesBytes;
  private readonly CppExceptions _exceptions;

  /// <summary>Follows the constants of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="forms">The forms of its places.</param>
  /// <param name="exceptions">Its exceptions.</param>
  public CppCarriedTexts(IrModule module, CppForms forms, CppExceptions exceptions) {
    (this._forms, this._exceptions) = (forms, exceptions);
    // A stream of a byte per character (#3977) refuses a unit above U+00FF, so it looks into the text.
    this._writesBytes = module.StandardStreams == IrTextEncoding.Latin1;
    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).Select(node => (Function: function.Name, Node: node)))
      .Concat(module.Globals.SelectMany(global => global.Initializer is { } value ? IrTree.Nodes(value).Select(node => (Function: "", Node: node)) : []))
      .ToList();
    var texts = nodes.Where(entry => entry.Node is IrStrConst text && IsForeign(text.Value)).ToList();
    var tables = module.Constants.Where(constant => HoldsText(constant.Type) && constant.Strings.Any(IsForeign)).ToList();
    if (texts.Count + tables.Count == 0)
      return;

    this._readsMessages = nodes.Any(entry => entry.Node is IrFieldLoad load && load.Field == IrExceptionClass.Message);
    foreach (var (_, node) in nodes)
      if (node is IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual or IrBinaryOp.Greater, Left: IrIntrinsic { Op: IrIntrinsicOp.StrLength } length, Right: IrConst { Value: 0 } })
        this._emptiness.Add(length);
    foreach (var (function, node) in nodes)
      this.Read(function, node);
    foreach (var function in module.Functions.Where(function => function.IsPublic))
      this.Read(forms.ResultOf(function));
    this.Spread();

    // One node may stand in several functions.
    foreach (var uses in texts.GroupBy(entry => entry.Node, ReferenceEqualityComparer.Instance))
      if (IsWhole(((IrStrConst)uses.Key!).Value) && uses.All(use => forms.Of(use.Function, use.Node) is { } form && !this._read.Contains(form.Whole)))
        this._carried.Add(uses.Key!);
    foreach (var table in tables)
      if (table.Strings.All(IsWhole) && forms.Of(table) is { } form && form.All.All(part => !this._read.Contains(part)))
        this._carried.Add(table);
  }

  /// <summary>Whether a constant is only carried.</summary>
  /// <param name="constant">An <see cref="IrStrConst"/> or an <see cref="IrModuleConst"/> of the module.</param>
  public bool Contains(object constant) => this._carried.Contains(constant);

  /// <summary>Whether a text has a unit no byte holds. Any other keeps a unit per byte, which is what a caller of the module reads.</summary>
  private static bool IsForeign(string text) => text.Any(unit => unit > CppTextUnits.Largest);

  /// <summary>Whether every half of a surrogate pair stands beside its other one: UTF-8 has no form for one alone.</summary>
  private static bool IsWhole(string text) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)) == text;

  /// <summary>Whether a constant has a unit beyond ASCII, but none above U+00FF.</summary>
  private static bool HoldsBytes(IrExpr operand) => operand is IrStrConst text && !IsForeign(text.Value) && !text.Value.All(char.IsAscii);

  private static bool HoldsText(IrType type) => CppForm.IsText(type) || type.Element is { } element && CppForm.IsText(element);

  /// <summary>Notes the texts an expression looks into.</summary>
  private void Read(string function, IrExpr node) {
    switch (node) {
      // The constructor of an exception class makes the UTF-8 of a message out of its text (#4095).
      case IrCall { Arguments: [_, var message, ..] } call when this._exceptions.MakesMessage(function, call):
        this.Read(this._forms.Of(function, message));
        break;
      // They hand on what they are given, along the flows of the forms.
      case IrCall or IrMethodCall or IrInvoke or IrConditional or IrBind or IrCoalesce or IrSome or IrUnwrap or IrIsNone or IrIsNull
        or IrStructNew or IrUnionOf or IrUnionValue or IrUnionTagOf or IrFieldLoad or IrArrayLoad or IrArrayLength or IrBlockValue
        or IrAwait or IrAsync or IrArraySequence or IrBoundMethod or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }
        or IrHost { Op: IrHostOp.WriteOutput or IrHostOp.WriteError } when !this._writesBytes || node is not IrHost:
      case IrCollection {
        Op: IrCollectionOp.ListOf or IrCollectionOp.ListNew or IrCollectionOp.ListCount or IrCollectionOp.ListGet or IrCollectionOp.ListSet
        or IrCollectionOp.ListAdd or IrCollectionOp.ListInsert or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListClear
        or IrCollectionOp.ListCopyToArray or IrCollectionOp.ListFromArray
      }:
      case IrNew creation when !IrExceptionClass.IsException(creation.Type.ClassType!) || !this._readsMessages:
        break;
      case IrIntrinsic { Op: IrIntrinsicOp.StrLength } when this._emptiness.Contains(node):
        break;
      // Bytes that are units beside UTF-8 would be no text in either form.
      case IrIntrinsic { Op: IrIntrinsicOp.StrConcat } join when !join.Arguments.Any(HoldsBytes) && this._forms.Of(function, join) is { } joined:
        foreach (var operand in join.Arguments)
          if (this._forms.Of(function, operand) is { } part)
            this._joins.Add((joined.Whole, part.Whole));
        break;
      // The pattern is compiled into the walk and stands in no string.
      case IrIntrinsic { Op: IrIntrinsicOp.RegexTest } test:
        this.Read(this._forms.Of(function, test.Arguments[0]));
        break;
      // An ASCII text is the same bytes in UTF-8.
      case IrIntrinsic { Op: IrIntrinsicOp.StrEquals } or IrReferenceEquals or IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual }
        when IrTree.Operands(node).Any(operand => operand is IrStrConst text && text.Value.All(char.IsAscii)):
        break;
      default:
        foreach (var operand in IrTree.Operands(node))
          this.Read(this._forms.Of(function, operand));
        break;
    }
  }

  private void Read(CppForm? form) {
    if (form is not null)
      this._read.UnionWith(form.All);
  }

  /// <summary>What flows into a text that is looked into is looked into as well.</summary>
  private void Spread() {
    var sources = this._forms.Every.SelectMany(form => form.All).Distinct().SelectMany(form => form.Targets.Select(target => (Target: target, Source: form)))
      .Concat(this._joins).ToLookup(flow => flow.Target, flow => flow.Source);
    var open = new Stack<CppForm>(this._read);
    while (open.TryPop(out var form))
      foreach (var source in sources[form])
        if (this._read.Add(source))
          open.Push(source);
  }

}
