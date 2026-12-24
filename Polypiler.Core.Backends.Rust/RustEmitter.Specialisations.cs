using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    private Dictionary<string, string>? _alternatives;

    /// <summary>
    /// The word a specialisation of one method of the source (#2744) is named after, by the name of its function: what the parameter
    /// the specialisations differ in takes, <c>str</c> or <c>bytes</c>, else its type spelled out, also where two words would be
    /// one. The first specialisation, of the alternative a trait or base class declares, has none and keeps the name.
    /// </summary>
    private Dictionary<string, string> Alternatives(IrModule module) {
      if (this._alternatives is not null)
        return this._alternatives;

      this._alternatives = new Dictionary<string, string>(StringComparer.Ordinal);
      var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      foreach (var group in module.Types.OfType<IrClassType>().SelectMany(type => type.Methods.Where(method => method.IsSpecialisation).GroupBy(method => method.Name))) {
        var specialised = group.Where(method => functions.ContainsKey(method.Function)).Select(method => functions[method.Function]).ToList();
        if (specialised.Count < 2 || specialised.Select(function => function.Parameters.Count).Distinct().Count() != 1)
          continue;

        var differing = Enumerable.Range(0, specialised[0].Parameters.Count).FirstOrDefault(index => specialised.Select(function => function.Parameters[index].Type).Distinct().Count() > 1, -1);
        if (differing < 0)
          continue;

        var types = specialised.Select(function => function.Parameters[differing].Type).ToList();
        var words = types.Select(Word).ToList();
        for (var index = 1; index < specialised.Count; ++index)
          this._alternatives[specialised[index].Name] = words.Count(word => word == words[index]) > 1 ? Mangled(types[index]) : words[index];
      }

      return this._alternatives;
    }

    /// <summary>The name a function of the module is named after: that of a specialisation the method's with its word (#2744), <c>C.Feed_str</c>.</summary>
    private string Specialised(IrFunction function)
      => this.Alternatives(this._module).TryGetValue(function.Name, out var word) && function.Name.IndexOf('$', StringComparison.Ordinal) is > 0 and var cut
        ? $"{function.Name[..cut]}_{word}" : function.Name;

    /// <summary>The name a method is named after: that of a specialisation with the word of its alternative (#2744), <c>Feed_str</c>.</summary>
    private string Specialised(IrMethod method)
      => this.Alternatives(this._module).TryGetValue(method.Function, out var word) ? $"{method.Name}_{word}" : method.Name;

    /// <summary>The word of what a parameter takes: <c>str</c>, <c>bytes</c> for bytes of any sequence, else its type spelled out.</summary>
    private static string Word(IrType type)
      => type.IsString ? "str"
      : (type.IsArray || type.IsList || type.IsView || type.IsMemory) && type.Element?.Kind == IrTypeKind.U8 ? "bytes"
      : Mangled(type);

    /// <summary>A type spelled out as a word: <c>u8[]</c> as <c>u8_array</c>, <c>i32?</c> as <c>i32_opt</c>.</summary>
    private static string Mangled(IrType type) {
      var spelled = type.ToString().Replace("[]", "_array", StringComparison.Ordinal).Replace("?", "_opt", StringComparison.Ordinal);
      var word = new string([.. spelled.Select(character => char.IsAsciiLetterOrDigit(character) ? char.ToLowerInvariant(character) : '_')]);
      while (word.Contains("__", StringComparison.Ordinal))
        word = word.Replace("__", "_", StringComparison.Ordinal);

      return word.Trim('_');
    }

  }

}
