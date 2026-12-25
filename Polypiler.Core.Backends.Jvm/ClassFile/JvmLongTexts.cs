using System;
using System.Collections.Generic;

namespace Polypiler.Core.Backends.Jvm.ClassFile;

/// <summary>
/// The texts of a module that are longer than a constant of a class file holds (JVMS §4.4.7, #3029). Each is a
/// <c>static final</c> field of one class, which every class of the module reads.
/// </summary>
/// <param name="nameOwner">Names the class, at the first long text.</param>
internal sealed class JvmLongTexts(Func<string> nameOwner) {

  /// <summary>The descriptor of a field.</summary>
  public const string Descriptor = "Ljava/lang/String;";

  private readonly Dictionary<string, string> _fields = new(StringComparer.Ordinal);

  /// <summary>The internal name of the class.</summary>
  public string Owner => field ??= nameOwner();

  /// <summary>Each text with the name of its field, in the order of first use.</summary>
  public IReadOnlyDictionary<string, string> Fields => this._fields;

  /// <summary>Whether a constant does not hold the text.</summary>
  public static bool IsLong(string text) => EndOfPart(text, 0) < text.Length;

  /// <summary>The name of the field that holds the text.</summary>
  public string FieldOf(string text) {
    if (!this._fields.TryGetValue(text, out var name))
      this._fields[text] = name = $"text{this._fields.Count + 1}";
    return name;
  }

  /// <summary>The text in parts, each as long as a constant holds.</summary>
  public static IEnumerable<string> Parts(string text) {
    for (var (start, end) = (0, 0); start < text.Length; start = end) {
      end = EndOfPart(text, start);
      yield return text[start..end];
    }
  }

  private static int EndOfPart(string text, int start) {
    var end = start;
    for (var bytes = 0; end < text.Length; ++end) {
      bytes += ConstantPool.ModifiedUtf8Bytes(text[end]);
      if (bytes > ConstantPool.MaximumTextBytes)
        break;
    }

    return end;
  }

}
