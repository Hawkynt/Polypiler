using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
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
  public static readonly IReadOnlySet<string> StrMethods = new HashSet<string> { "join", "split", "rsplit", "startswith", "endswith", "replace", "strip", "lstrip", "rstrip" };

  /// <summary>A call of one of <see cref="StrMethods"/> on a <c>str</c>; <see langword="null"/> for any other method.</summary>
  private (IrExpr, PyType)? StrMethod(PyNode call, string name, (IrExpr Value, PyType Type) text) {
    if (!StrMethods.Contains(name))
      return null;

    var arguments = call.Nodes("args");
    var keywords = call.Nodes("keywords");
    var keywordNames = name is "split" or "rsplit" ? new[] { "sep", "maxsplit" } : [];
    if (keywords.FirstOrDefault(keyword => !keywordNames.Contains(keyword.Text("arg"))) is { } other)
      throw this.Unsupported(other, $"{name}() with the keyword argument {other.Text("arg")}");

    var limits = (name, arguments.Count) switch {
      ("join", not 1) or ("replace", < 2 or > 3) or ("startswith" or "endswith", < 1 or > 3) or ("strip" or "lstrip" or "rstrip", > 1) or ("split" or "rsplit", > 2) => true,
      _ => false
    };
    if (limits)
      throw this.Unsupported(call, $"{name}() with {arguments.Count} arguments, which raises TypeError,");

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

  /// <summary><c>sep.join(xs)</c> of a <c>list[str]</c>, or of a tuple display of <c>str</c>, whose items are evaluated in order into a list.</summary>
  private IrExpr Join(PyNode call, (IrExpr Value, PyType Type) separator, PyNode argument) {
    if (this.Displayed(argument) is { } items)
      return this.Effect(this.Helpers.StrJoin(separator.Value, items));

    var value = this.Value(argument);
    return value.Type is { Kind: PyKind.List, Element.Kind: PyKind.Str } ? this.Effect(this.Helpers.StrJoin(separator.Value, value.Value))
      : throw this.Unsupported(call, $"join() of a value of the type {value.Type}, which is no list of str,");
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

}
