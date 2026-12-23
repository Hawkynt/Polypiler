using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Semantics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The format-spec mini-language (#1750): <c>format(x, spec)</c>, an f-string field with a spec and
/// <c>str.format</c> on a constant template. The template is read here as CPython's
/// <c>Objects/stringlib/unicode_format.h</c> reads it, and a template it would refuse is refused; the
/// spec is read at run time by <see cref="PyHelpers.FormatInt"/> and the helpers beside it.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary><c>format(x)</c> or <c>format(x, spec)</c>.</summary>
  private (IrExpr, PyType) FormatCall(PyNode call) {
    var arguments = call.Nodes("args");
    var value = arguments[0];
    var lowered = IsNone(value) ? ((IrExpr, PyType)?)null : this.Value(value);
    var spec = arguments.Count > 1 ? this.Spec(arguments[1]) : new IrStrConst("");
    return (this.Formatted(call, lowered, spec), PyType.Str);
  }

  /// <summary>The spec argument of <c>format</c>, which must be a <c>str</c>.</summary>
  private IrExpr Spec(PyNode argument) {
    var value = this.Value(argument);
    return value.Type.Kind == PyKind.Str ? value.Value : throw this.Unsupported(argument, $"format() with a spec of the type {value.Type}, which raises TypeError,");
  }

  /// <summary>A field of an f-string with a format spec: its value, converted by <c>!s</c> or <c>!r</c>, then formatted by the spec, in that order.</summary>
  private IrExpr SpecifiedField(PyNode field, PyNode spec) {
    var value = field.Node("value")!;
    var conversion = field.Number("conversion");
    (IrExpr, PyType)? lowered = conversion is 's' or 'r' ? (this.Field(field), PyType.Str) : IsNone(value) ? null : this.Value(value);
    var (text, _) = this.JoinedText(spec);
    return this.Formatted(field, lowered, text);
  }

  /// <summary>
  /// <c>format(value, spec)</c>: the text of the value for an empty spec, otherwise the helper of its
  /// type; <see langword="null"/> stands for <c>None</c>, which takes the empty spec alone.
  /// </summary>
  private IrExpr Formatted(PyNode at, (IrExpr Value, PyType Type)? value, IrExpr spec) {
    var empty = spec is IrStrConst { Value: "" };
    if (value is not { } known)
      return empty ? new IrStrConst("None") : throw this.Unsupported(at, "format() of None with a spec, which raises TypeError,");

    if (empty)
      return this.Text(at, known, false);

    if (IsVariant(known))
      return this.Helper(PyHelpers.FormatValue, IrType.String, known.Value, spec);

    return known.Type.Kind switch {
      PyKind.Str => this.Helper(PyHelpers.FormatStr, IrType.String, known.Value, spec),
      PyKind.Bool => this.Helper(PyHelpers.FormatBool, IrType.String, known.Value, spec),
      PyKind.Int => this.Helper(PyHelpers.FormatInt, IrType.String, known.Value, spec, new IrStrConst("int")),
      PyKind.Float => this.Helper(PyHelpers.FormatFloat, IrType.String, known.Value, spec),
      _ => throw this.Refuse(at, PythonFrontend.UnsupportedStringDescriptor, $"string operation 'format() of a value of the type {known.Type}' is not supported by the Python frontend")
    };
  }

  #region str.format

  /// <summary>A part of a template: literal text, or a field and the parts of its spec.</summary>
  private sealed record TemplatePart(string Literal, int Index = -1, string? Name = null, char Conversion = '\0', IReadOnlyList<TemplatePart>? Spec = null) {
    public bool IsField => this.Spec is not null;
  }

  /// <summary>An error CPython raises for a template, by the name of its exception.</summary>
  private sealed class TemplateError(string exception, string message) : System.Exception(message) {
    public string Exception => exception;
  }

  /// <summary>
  /// <c>template.format(...)</c> of a constant template: the arguments evaluated in order, each once,
  /// then the fields of the template in theirs. <c>*args</c> and <c>**kwargs</c> are refused before.
  /// </summary>
  private (IrExpr, PyType) TemplateFormat(PyNode call, string template) {
    IReadOnlyList<TemplatePart> parts;
    try {
      var automatic = new int[] { 0, 0 };
      parts = ParseTemplate(template, 2, automatic);
    } catch (TemplateError error) {
      throw this.TemplateRefusal(call, error);
    }

    var arguments = call.Nodes("args");
    var keywords = call.Nodes("keywords");
    var positional = arguments.Select(argument => this.FormatArgument(argument)).ToList();
    var named = new Dictionary<string, (IrExpr, PyType)?>();
    foreach (var keyword in keywords)
      named[keyword.Text("arg")!] = this.FormatArgument(keyword.Node("value")!);

    // A missing argument is an error of the template, which only the arguments tell.
    try {
      var texts = parts.Select(part => this.TemplateText(call, part, positional, named)).Where(text => text is not IrStrConst { Value: "" }).ToArray();
      return (texts.Length switch {
        0 => new IrStrConst(""),
        1 => texts[0],
        _ => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, texts)
      }, PyType.Str);
    } catch (TemplateError error) {
      throw this.TemplateRefusal(call, error);
    }
  }

  /// <summary>The refusal of a template: the exception CPython raises for it, or the form the import does not take.</summary>
  private Refusal TemplateRefusal(PyNode call, TemplateError error)
    => error.Exception == "unsupported" ? this.Unsupported(call, $"str.format with {error.Message}")
      : this.Unsupported(call, $"{this.Quote(call)}, which raises {error.Exception}: {error.Message},");

  /// <summary>An argument of <c>str.format</c>, evaluated where it stands and held for the fields that use it; <see langword="null"/> for <c>None</c>.</summary>
  private (IrExpr, PyType)? FormatArgument(PyNode argument) {
    if (IsNone(argument))
      return null;

    var before = this._effects;
    return this.Kept(argument, this.Value(argument), before);
  }

  /// <summary>The text of a part of a template.</summary>
  private IrExpr TemplateText(PyNode at, TemplatePart part, IReadOnlyList<(IrExpr, PyType)?> positional, IReadOnlyDictionary<string, (IrExpr, PyType)?> named) {
    if (!part.IsField)
      return new IrStrConst(part.Literal);

    (IrExpr Value, PyType Type)? value;
    if (part.Name is { } name)
      value = named.TryGetValue(name, out var found) ? found : throw new TemplateError("KeyError", $"'{name}'");
    else
      value = part.Index < positional.Count ? positional[part.Index] : throw new TemplateError("IndexError", $"Replacement index {part.Index} out of range for positional args tuple");

    if (part.Conversion is 'r' or 's')
      value = (value is { } held ? this.Text(at, held, part.Conversion == 'r') : new IrStrConst("None"), PyType.Str);

    var spec = part.Spec!.Select(piece => this.TemplateText(at, piece, positional, named)).Where(text => text is not IrStrConst { Value: "" }).ToArray();
    var specText = spec.Length switch {
      0 => new IrStrConst(""),
      1 => spec[0],
      _ => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, spec)
    };
    return this.Formatted(at, value, specText);
  }

  /// <summary>
  /// The parts of a template as <c>MarkupIterator_next</c> and <c>parse_field</c> read it: literal
  /// text with <c>{{</c> and <c>}}</c> for braces, and fields whose spec is read again, one level deep,
  /// where it holds a brace. The automatic numbering is <c>[state, next]</c>: 0 not yet decided, 1
  /// automatic, 2 manual.
  /// </summary>
  private static List<TemplatePart> ParseTemplate(string text, int depth, int[] automatic) {
    if (depth <= 0)
      throw new TemplateError("ValueError", "Max string recursion exceeded");

    var parts = new List<TemplatePart>();
    var position = 0;
    while (position < text.Length) {
      var start = position;
      var brace = '\0';
      while (position < text.Length) {
        var c = text[position++];
        if (c is '{' or '}') {
          brace = c;
          break;
        }
      }

      var atEnd = position >= text.Length;
      var length = position - start;
      if (brace == '}' && (atEnd || text[position] != '}'))
        throw new TemplateError("ValueError", "Single '}' encountered in format string");
      if (brace == '{' && atEnd)
        throw new TemplateError("ValueError", "Single '{' encountered in format string");

      var field = brace != '\0';
      if (field && text[position] == brace) {
        ++position;
        field = false;
      } else if (field) {
        --length;
      }

      if (length > 0)
        parts.Add(new TemplatePart(text.Substring(start, length)));
      if (field)
        parts.Add(ParseField(text, ref position, depth, automatic));
    }

    return parts;
  }

  /// <summary><c>parse_field</c> and <c>field_name_split</c>: the name, the conversion and the spec of a field after its <c>{</c>.</summary>
  private static TemplatePart ParseField(string text, ref int position, int depth, int[] automatic) {
    var nameStart = position;
    var c = '\0';
    while (position < text.Length) {
      c = text[position++];
      if (c == '{')
        throw new TemplateError("ValueError", "unexpected '{' in field name");
      if (c == '[') {
        while (position < text.Length && text[position] != ']')
          ++position;

        continue;
      }

      if (c is '}' or ':' or '!')
        break;
    }

    var name = text[nameStart..System.Math.Max(nameStart, position - 1)];
    var conversion = '\0';
    var spec = "";
    var expanding = false;
    if (c is '!' or ':') {
      var done = false;
      if (c == '!') {
        if (position >= text.Length)
          throw new TemplateError("ValueError", "end of string while looking for conversion specifier");

        conversion = text[position++];
        if (position < text.Length) {
          var next = text[position++];
          if (next == '}')
            done = true;
          else if (next != ':')
            throw new TemplateError("ValueError", "expected ':' after conversion specifier");
        }
      }

      if (!done) {
        var specStart = position;
        var count = 1;
        while (true) {
          if (position >= text.Length)
            throw new TemplateError("ValueError", "unmatched '{' in format spec");

          var s = text[position++];
          if (s == '{') {
            expanding = true;
            ++count;
          } else if (s == '}' && --count == 0) {
            break;
          }
        }

        spec = text[specStart..(position - 1)];
      }
    } else if (c != '}') {
      throw new TemplateError("ValueError", "expected '}' before end of string");
    }

    // The name up to a '.' or a '[', an index where it is all digits; what follows is an attribute or an item.
    if (name.IndexOfAny(['.', '[']) >= 0)
      throw new TemplateError("unsupported", "an attribute or an item of a field");

    var index = Integer(name);
    var empty = name.Length == 0;
    if (empty || index >= 0) {
      if (automatic[0] == 0)
        automatic[0] = empty ? 1 : 2;
      if (automatic[0] == 2 && empty)
        throw new TemplateError("ValueError", "cannot switch from manual field specification to automatic field numbering");
      if (automatic[0] == 1 && !empty)
        throw new TemplateError("ValueError", "cannot switch from automatic field numbering to manual field specification");
      if (empty)
        index = automatic[1]++;
    }

    // The conversion is applied when the field is rendered, after its name is looked up.
    if (conversion is not ('\0' or 'r' or 's'))
      throw conversion == 'a'
        ? new TemplateError("unsupported", "the conversion !a")
        : new TemplateError("ValueError", conversion is > ' ' and < '\x7f' ? $"Unknown conversion specifier {conversion}" : $"Unknown conversion specifier \\x{(int)conversion:x}");

    IReadOnlyList<TemplatePart> parts = expanding ? ParseTemplate(spec, depth - 1, automatic) : spec.Length == 0 ? [] : [new TemplatePart(spec)];
    return new TemplatePart("", index >= 0 ? index : -1, index >= 0 ? null : name, conversion, parts);
  }

  /// <summary><c>get_integer</c>: the value of a name of decimal digits, -1 for any other.</summary>
  private static int Integer(string name) {
    if (name.Length == 0)
      return -1;

    var accumulator = 0L;
    foreach (var c in name) {
      var digit = CharUnicodeInfo.GetDecimalDigitValue(c);
      if (digit < 0)
        return -1;

      accumulator = accumulator * 10 + digit;
      if (accumulator > int.MaxValue)
        throw new TemplateError("unsupported", "a field index beyond 2147483647");
    }

    return (int)accumulator;
  }

  #endregion

}
