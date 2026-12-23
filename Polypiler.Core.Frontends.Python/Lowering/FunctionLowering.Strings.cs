using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Semantics;
using Polypiler.Core.Frontends.Python.Typing;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The methods of <c>str</c> the import takes (#1743): <c>join</c>, <c>split</c>, <c>rsplit</c>,
/// <c>startswith</c>, <c>endswith</c>, <c>replace</c>, <c>strip</c>, <c>lstrip</c> and <c>rstrip</c>,
/// each a helper that computes what CPython 3.14 computes.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary>The methods of <c>str</c> this file lowers.</summary>
  public static readonly IReadOnlySet<string> StrMethods = new HashSet<string> {
    "join", "split", "rsplit", "startswith", "endswith", "replace", "strip", "lstrip", "rstrip",
    "find", "rfind", "partition", "rpartition", "splitlines", "removeprefix", "removesuffix", "ljust", "rjust", "center", "zfill",
    "lower", "upper", "casefold"
  };

  /// <summary>A call of one of <see cref="StrMethods"/> on a <c>str</c>; <see langword="null"/> for any other method.</summary>
  private (IrExpr, PyType)? StrMethod(PyNode call, string name, (IrExpr Value, PyType Type) text) {
    if (!StrMethods.Contains(name))
      return null;

    var arguments = call.Nodes("args");
    var keywords = call.Nodes("keywords");
    var keywordNames = name switch {
      "split" or "rsplit" => new[] { "sep", "maxsplit" },
      "splitlines" => ["keepends"],
      _ => []
    };
    if (keywords.FirstOrDefault(keyword => !keywordNames.Contains(keyword.Text("arg"))) is { } other)
      throw this.Unsupported(other, $"{name}() with the keyword argument {other.Text("arg")}");

    // splitlines takes keepends either way, so a keyword counts as an argument.
    var given = name == "splitlines" ? arguments.Count + keywords.Count : arguments.Count;
    var limits = (name, given) switch {
      ("join", not 1) or ("replace", < 2 or > 3) or ("startswith" or "endswith" or "find" or "rfind", < 1 or > 3) or ("strip" or "lstrip" or "rstrip" or "splitlines", > 1)
        or ("split" or "rsplit", > 2) or ("partition" or "rpartition" or "removeprefix" or "removesuffix" or "zfill", not 1) or ("ljust" or "rjust" or "center", < 1 or > 2)
        or ("lower" or "upper" or "casefold", not 0) => true,
      _ => false
    };
    if (limits)
      throw this.Unsupported(call, $"{name}() with {given} arguments, which raises TypeError,");

    if (this.SearchOrPadding(call, name, text, arguments, keywords) is { } searched)
      return searched;

    // The case mappings of CPython's Unicode database, never the target's (#1835).
    if (name is "lower" or "upper" or "casefold")
      return (this.Helper(name switch { "lower" => PyHelpers.StrLower, "upper" => PyHelpers.StrUpper, _ => PyHelpers.StrCasefold }, IrType.String, text.Value), PyType.Str);

    switch (name) {
      case "join":
        return (this.Join(call, text, arguments[0]), PyType.Str);
      case "split" or "rsplit":
        return (this.Split(text, name == "rsplit", Argument(arguments, keywords, 0, "sep"), Argument(arguments, keywords, 1, "maxsplit")), PyType.List(PyType.Str));
      case "replace": {
        var old = this.Text(arguments[0]);
        var replacement = this.Text(arguments[1]);
        var count = arguments.Count > 2 ? this.Count(arguments[2]) : Int(-1);
        return (this.Effect(this.Helpers.StrReplace(text.Value, old, replacement, count)), PyType.Str);
      }
      case "startswith" or "endswith":
        return (this.Matches(text, arguments, name == "endswith"), PyType.Bool);
      default: {
        var chars = arguments.Count == 0 || IsNone(arguments[0]) ? null : this.Text(arguments[0]);
        return (this.Effect(this.Helpers.StrStrip(text.Value, chars, name != "rstrip", name != "lstrip")), PyType.Str);
      }
    }
  }

  private static PyNode? Argument(IReadOnlyList<PyNode> arguments, IReadOnlyList<PyNode> keywords, int index, string keyword)
    => index < arguments.Count ? arguments[index] : keywords.FirstOrDefault(candidate => candidate.Text("arg") == keyword)?.Node("value");

  private static bool IsNone(PyNode node) => node.Is("Constant") && node.ConstantKind == "none";

  /// <summary>An argument that must be a <c>str</c>.</summary>
  private IrExpr Text(PyNode argument) {
    var value = this.Value(argument);
    return value.Type.Kind == PyKind.Str ? value.Value : throw this.Unsupported(argument, $"a string method's argument of the type {value.Type}, which raises TypeError,");
  }

  /// <summary>An argument that must be an <c>int</c> (or a <c>bool</c>), taken as the <c>i64</c> of a count or a position.</summary>
  private IrExpr Count(PyNode argument) {
    var value = this.Value(argument);
    return value.Type.Kind is PyKind.Int or PyKind.Bool ? Fit(this.Integer(value).Item1, IrType.I64)
      : throw this.Unsupported(argument, $"a string method's argument of the type {value.Type}, which raises TypeError,");
  }

  /// <summary>
  /// <c>sep.join(xs)</c> of a <c>list[str]</c>, of a tuple display of <c>str</c>, whose items are evaluated in
  /// order into a list, or of any other iterable of <c>str</c> or of variants, collected into a list first as
  /// CPython's <c>PySequence_Fast</c> does (#2135).
  /// </summary>
  private IrExpr Join(PyNode call, (IrExpr Value, PyType Type) separator, PyNode argument) {
    if (this.Displayed(argument) is { } items)
      return this.Effect(this.Helpers.StrJoin(separator.Value, items));

    var type = this.TypeOf(argument);
    if (type is { Kind: PyKind.List, Element.Kind: PyKind.Str })
      return this.Effect(this.Helpers.StrJoin(separator.Value, this.Value(argument).Value));

    if (ExpressionTypes.Element(type) is not { Kind: PyKind.Str or PyKind.Variant } element)
      throw this.Unsupported(call, $"join() of a value of the type {type}, which is no iterable of str,");

    var collected = new IrSequence(IrSequenceOp.ToList, IrType.List(PyTypes.Ir(element)), [this.Elements(argument).Value]);
    return element.Kind == PyKind.Str ? this.Effect(this.Helpers.StrJoin(separator.Value, collected))
      : this.Effect(this.Helpers.StrJoinVariants(separator.Value, collected, this.DeclaredException("TypeError")));
  }

  /// <summary>The items of a tuple display as a new list of <c>str</c>, each an argument that must be one; <see langword="null"/> for anything but a tuple display.</summary>
  private IrExpr? Displayed(PyNode argument)
    => argument.Is("Tuple") ? this.Effect(this.Helpers.ListOf([.. argument.Nodes("elts").Select(this.Text)], IrType.List(IrType.String))) : null;

  /// <summary><c>s.split(sep, maxsplit)</c> and <c>s.rsplit(…)</c>: <c>sep</c> absent or <c>None</c> splits at white space.</summary>
  private IrExpr Split((IrExpr Value, PyType Type) text, bool fromRight, PyNode? separator, PyNode? limit) {
    var spaced = separator is null || IsNone(separator);
    IrExpr? sep = null;
    IrExpr max = Int(-1);
    // The arguments are evaluated as they are written: maxsplit= may come before sep=.
    if (limit is not null && separator is not null && (limit.Line, limit.Column).CompareTo((separator.Line, separator.Column)) < 0) {
      max = this.Count(limit);
      sep = spaced ? null : this.Text(separator);
    } else {
      sep = spaced ? null : this.Text(separator!);
      max = limit is null ? max : this.Count(limit);
    }

    return this.Effect(spaced
      ? fromRight ? this.Helpers.StrRSplitSpace(text.Value, max) : this.Helpers.StrSplitSpace(text.Value, max)
      : fromRight ? this.Helpers.StrRSplit(text.Value, sep!, max) : this.Helpers.StrSplit(text.Value, sep!, max));
  }

  /// <summary><c>s.startswith(p, start, end)</c> and <c>s.endswith(…)</c>, <c>p</c> a <c>str</c> or a tuple of them; <c>None</c> for a bound is no bound.</summary>
  private IrExpr Matches((IrExpr Value, PyType Type) text, IReadOnlyList<PyNode> arguments, bool atEnd) {
    var affixes = this.Displayed(arguments[0]);
    var affix = affixes is null ? this.Text(arguments[0]) : null;
    var start = arguments.Count > 1 && !IsNone(arguments[1]) ? this.Count(arguments[1]) : Int(0);
    var end = arguments.Count > 2 && !IsNone(arguments[2]) ? this.Count(arguments[2]) : Int(long.MaxValue);
    return this.Effect(affixes is null ? this.Helpers.StrMatches(text.Value, affix!, start, end, atEnd) : this.Helpers.StrMatchesAny(text.Value, affixes, start, end, atEnd));
  }

  /// <summary>
  /// The methods that search, split at a separator and pad (#1824), their arguments already counted;
  /// <see langword="null"/> for the others. A constant argument CPython refuses once it is evaluated -
  /// an empty separator, a fill character that is not one code point - is refused here.
  /// </summary>
  private (IrExpr, PyType)? SearchOrPadding(PyNode call, string name, (IrExpr Value, PyType Type) text, IReadOnlyList<PyNode> arguments, IReadOnlyList<PyNode> keywords) {
    switch (name) {
      case "find" or "rfind": {
        var sub = this.Text(arguments[0]);
        var start = arguments.Count > 1 && !IsNone(arguments[1]) ? this.Count(arguments[1]) : Int(0);
        var end = arguments.Count > 2 && !IsNone(arguments[2]) ? this.Count(arguments[2]) : Int(long.MaxValue);
        return (this.Effect(this.Helpers.StrFind(text.Value, sub, start, end, name == "rfind")), PyType.Int);
      }
      case "partition" or "rpartition":
        if (ConstantText(arguments[0]) is "")
          throw this.Unsupported(call, $"{name}() of an empty separator, which raises ValueError,");

        // A struct of the IR holds no str: the three parts are a list, taken apart where they are made.
        if (!ReferenceEquals(this._partitioned, call))
          throw this.Unsupported(call, $"a tuple of the types str, str, str; a tuple holds numbers, bytes, enum members, objects and tuples of them, and {name}() is taken apart where it is called");

        return (this.Effect(this.Helpers.StrPartition(text.Value, this.Text(arguments[0]), name == "rpartition")), ExpressionTypes.StrParts);
      case "splitlines": {
        var keep = Argument(arguments, keywords, 0, "keepends");
        IrExpr keeping = keep is null ? Bool(false) : Binary(IrBinaryOp.NotEqual, this.Count(keep), Int(0));
        return (this.Effect(this.Helpers.StrSplitLines(text.Value, keeping)), PyType.List(PyType.Str));
      }
      case "removeprefix" or "removesuffix":
        return (this.Effect(this.Helpers.StrRemoveAffix(text.Value, this.Text(arguments[0]), name == "removesuffix")), PyType.Str);
      case "zfill":
        return (this.Effect(this.Helpers.StrZFill(text.Value, this.Count(arguments[0]))), PyType.Str);
      case "ljust" or "rjust" or "center": {
        var width = this.Count(arguments[0]);
        if (arguments.Count > 1 && ConstantText(arguments[1]) is { } constant && constant.EnumerateRunes().Count() != 1)
          throw this.Unsupported(call, $"{name}() of a fill character that is not one character, which raises TypeError,");

        var fill = arguments.Count > 1 ? this.Text(arguments[1]) : new IrStrConst(" ");
        var padding = name switch { "ljust" => PythonHelpers.Padding.Left, "rjust" => PythonHelpers.Padding.Right, _ => PythonHelpers.Padding.Center };
        return (this.Effect(this.Helpers.StrPad(text.Value, width, fill, padding)), PyType.Str);
      }
      default:
        return null;
    }
  }

  /// <summary>
  /// The call of <c>str.partition</c> or <c>str.rpartition</c> whose tuple is taken apart where it is
  /// made - by <c>a, sep, b = …</c> or by a constant index - so that it is lowered as the list of its
  /// three parts; <see langword="null"/> while there is none.
  /// </summary>
  private PyNode? _partitioned;

  /// <summary>Lowers a value whose tuple, if it is a call of <c>partition</c> or <c>rpartition</c>, is taken apart at once: it is then the list of the three parts.</summary>
  private (IrExpr Value, PyType Type) TakenApart(PyNode value) {
    var outer = this._partitioned;
    this._partitioned = value;
    try {
      return this.Value(value);
    } finally {
      this._partitioned = outer;
    }
  }

  /// <summary>An item of a tuple taken apart: a field of its struct, or of the three parts of <c>partition</c> the list item.</summary>
  private static IrExpr Item((IrExpr Value, PyType Type) tuple, IrExpr held, int index)
    => tuple.Value.Type.IsList
      ? new IrCollection(IrCollectionOp.ListGet, IrType.String, [held, Int32(index)])
      : new IrFieldLoad(held, PyTypes.Ir(tuple.Type).Declaration!.Fields[index]);

  /// <summary>The text of a <c>str</c> constant, or <see langword="null"/> for any other argument.</summary>
  private static string? ConstantText(PyNode argument) => argument.Is("Constant") && argument.ConstantKind == "str" ? argument.Text("value") : null;

}
