using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Polypiler.Tooling.Grammar.Lr;

/// <summary>
/// Reads, builds and generates an LR grammar (<c>.y</c>): its parser goes beside it as
/// <c>&lt;class&gt;.g.cs</c>, where the grammar names its class with <c>%define api.parser.class</c>.
/// </summary>
public static partial class LrGenerator {

  /// <summary>The extension of an LR grammar.</summary>
  public const string Extension = ".y";

  [GeneratedRegex(@"^\s*%define\s+api\.parser\.class\b", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
  private static partial Regex GeneratedClass();

  /// <summary>Whether a path names an LR grammar.</summary>
  /// <param name="path">The path.</param>
  public static bool IsLrGrammar(string path) => string.Equals(Path.GetExtension(path), Extension, StringComparison.Ordinal);

  /// <summary>Whether a grammar's text names the class it generates: only such grammars have generated files.</summary>
  /// <param name="text">The grammar's text.</param>
  public static bool IsGenerated(string text) {
    ArgumentNullException.ThrowIfNull(text);
    return GeneratedClass().IsMatch(text);
  }

  /// <summary>Reads a grammar and builds its automaton.</summary>
  /// <param name="path">The grammar file.</param>
  /// <param name="read">Reads a file.</param>
  /// <exception cref="GrammarException">The grammar cannot be read or its tables cannot be built; the message names the file.</exception>
  public static (LrGrammar Grammar, LrAutomaton Automaton, string Sha256) Load(string path, Func<string, string>? read = null) {
    ArgumentNullException.ThrowIfNull(path);
    var text = (read ?? File.ReadAllText)(path).ReplaceLineEndings("\n");
    try {
      var grammar = LrGrammarReader.Read(text);
      return (grammar, LrTableBuilder.Build(grammar), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    } catch (GrammarException exception) {
      throw new GrammarException($"{Path.GetFileName(path)}: {exception.Message}");
    }
  }

  /// <summary>Generates the parser of a grammar.</summary>
  /// <param name="path">The grammar file.</param>
  /// <param name="output">The output file, where not the grammar's own.</param>
  /// <param name="ns">The namespace, where not the grammar's.</param>
  /// <param name="className">The class, where not the grammar's.</param>
  /// <param name="read">Reads a file.</param>
  /// <exception cref="GrammarException">The grammar cannot be read, built or generated, or names no class.</exception>
  public static GeneratedParser Generate(string path, string? output = null, string? ns = null, string? className = null, Func<string, string>? read = null) {
    var (grammar, automaton, sha256) = Load(path, read);
    var name = Path.GetFileName(path);
    var target = className ?? grammar.ClassName ?? throw new GrammarException($"{name}: the grammar names no class: %define api.parser.class or --class");
    string text;
    try {
      text = LrEmitter.Emit(automaton, name, sha256, target, ns ?? grammar.Namespace);
    } catch (GrammarException exception) {
      throw new GrammarException($"{name}: {exception.Message}");
    }

    var file = output ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, target + ".g.cs");
    return new(file, text, grammar.Productions.Count);
  }

  /// <summary>What <c>grammar read</c> prints of an LR grammar: its size, its tables and the conflicts GLR takes.</summary>
  /// <param name="name">The grammar's file name.</param>
  /// <param name="grammar">The grammar.</param>
  /// <param name="automaton">Its automaton.</param>
  /// <param name="sha256">The SHA-256 of its text.</param>
  public static string Report(string name, LrGrammar grammar, LrAutomaton automaton, string sha256) {
    ArgumentNullException.ThrowIfNull(grammar);
    ArgumentNullException.ThrowIfNull(automaton);
    var text = new StringBuilder();
    text.Append(CultureInfo.InvariantCulture, $"{name}: {grammar.TerminalCount} terminals, {grammar.Symbols.Count - grammar.TerminalCount} nonterminals, {grammar.Productions.Count} productions, sha256 {sha256}\n");
    text.Append(CultureInfo.InvariantCulture, $"{grammar.Type.ToString().ToLowerInvariant()}: {automaton.StateCount} states, {automaton.Resolved} conflicts resolved by precedence, {automaton.ShiftReduce} shift/reduce, {automaton.ReduceReduce} reduce/reduce\n");
    foreach (var conflict in automaton.Conflicts)
      text.Append(LrTableBuilder.Describe(grammar, conflict)).Append('\n');

    return text.ToString();
  }

}
