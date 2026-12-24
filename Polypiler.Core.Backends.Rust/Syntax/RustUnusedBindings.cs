using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Backends.Rust.Printing;

namespace Polypiler.Core.Backends.Rust.Syntax;

/// <summary>
/// The bindings of the emitted Rust that nothing reads (#2880), which rustc warns about as <c>unused_variables</c>:
/// decided on the finished tree, so that what the emitter itself left out - the message of a panic that no longer
/// carries one - counts as unread. A parameter whose name the body never writes takes a leading <c>_</c>, which keeps
/// its position, its type and every caller. A local whose name the function writes only in its <c>let</c> and in
/// plain assignments <c>x = v;</c> goes, and each value stored into it stays as <c>let _ = v;</c> where computing it
/// may do something, so that a call or a trap still happens. Anything else that names it, a string, a field or a
/// pattern too, counts as a read, so a binding may stay that rustc would warn about but none that is read goes. A
/// binding whose name starts with <c>_</c>, which rustc does not warn about, is left as the emitter wrote it.
/// </summary>
public static class RustUnusedBindings {

  private static readonly Regex _plain = new("^[a-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

  private static readonly Regex _word = new("(?<![A-Za-z0-9_])[A-Za-z_][A-Za-z0-9_]*", RegexOptions.CultureInvariant);

  /// <summary>Every function of a file, without the bindings it never reads.</summary>
  /// <param name="file">The file.</param>
  /// <returns>The file.</returns>
  public static RsFile Run(RsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return RustSyntaxRewriter.Rewrite(file, node => node is RsFunction { Body.IsDeclaration: false } function ? Function(function) : node);
  }

  /// <summary>A function without the locals it never reads, its parameters it never reads named with a leading <c>_</c>.</summary>
  /// <param name="function">The function, one with a body.</param>
  /// <returns>The function.</returns>
  public static RsFunction Function(RsFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    var body = function.Body;
    // Dropping a store of a plain variable may leave that variable unread in turn.
    for (var unread = Unread(body); unread.Count > 0; unread = Unread(body))
      body = Removed(body, unread);

    var words = Words(body);
    var parameters = function.Parameters.Select(parameter => IsUnread(parameter.Name, words) ? parameter with { Name = "_" + parameter.Name } : parameter).ToList();
    return body == function.Body && parameters.SequenceEqual(function.Parameters) ? function : function with { Parameters = parameters, Body = body };
  }

  private static bool IsUnread(string name, Dictionary<string, int> words) => name != "self" && !name.StartsWith('_') && _plain.IsMatch(name) && !words.ContainsKey(name);

  /// <summary>The locals of a body named only where they are declared or given a value, every such assignment a statement of its own.</summary>
  private static HashSet<string> Unread(RsBlock body) {
    var nodes = RustSyntaxRewriter.DescendantsAndSelf(body).ToList();
    var words = Words(body);
    var declared = nodes.OfType<RsLet>().Where(binding => !binding.Name.StartsWith('_') && _plain.IsMatch(binding.Name)).GroupBy(binding => binding.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
    var stores = nodes.OfType<RsAssign>().Where(assign => assign is { Operator: "=", Target: RsPath }).GroupBy(assign => ((RsPath)assign.Target).Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
    var statements = nodes.OfType<RsExpressionStatement>().Select(statement => statement.Expression).OfType<RsAssign>().Where(assign => assign is { Operator: "=", Target: RsPath }).GroupBy(assign => ((RsPath)assign.Target).Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
    return [.. declared.Where(pair => stores.GetValueOrDefault(pair.Key) == statements.GetValueOrDefault(pair.Key) && words.GetValueOrDefault(pair.Key) == pair.Value + stores.GetValueOrDefault(pair.Key)).Select(pair => pair.Key)];
  }

  /// <summary>A body without locals: their declarations and stores gone, a stored value that may do something kept as <c>let _ = v;</c>.</summary>
  private static RsBlock Removed(RsBlock body, HashSet<string> names)
    => RustSyntaxRewriter.Rewrite(body, node => node is RsBlock block ? block with { Statements = [.. block.Statements.SelectMany(statement => Without(statement, names))] } : node);

  private static IEnumerable<RsStatement> Without(RsStatement statement, HashSet<string> names) {
    var (removed, value) = statement switch {
      RsLet binding when names.Contains(binding.Name) => (true, binding.Initializer),
      RsExpressionStatement { Expression: RsAssign { Operator: "=", Target: RsPath target } assign } when names.Contains(target.Name) => (true, assign.Value),
      _ => (false, null)
    };
    if (!removed)
      yield return statement;
    else if (value is not null && !IsInert(value))
      yield return new RsLet("_", false, null, value);
  }

  /// <summary>
  /// Whether computing a value does nothing but give it: a literal, a variable, a field of one, a reference to, the value
  /// in the cell of or a clone of one - a field read as <c>a.name.borrow().clone()</c>.
  /// </summary>
  private static bool IsInert(RsExpression value) => value switch {
    RsLiteral or RsString or RsPath => true,
    RsParenthesized { Inner: var inner } => IsInert(inner),
    RsReference { Operand: var operand } => IsInert(operand),
    RsField { Target: var target } => IsInert(target),
    RsMethodCall { Name: "clone" or "borrow" or "get", Arguments.Count: 0, Receiver: var receiver } => IsInert(receiver),
    _ => false
  };

  /// <summary>How often each word stands in the printed body, every name it writes, in strings and patterns too.</summary>
  private static Dictionary<string, int> Words(RsBlock body) {
    var words = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (Match match in _word.Matches(RustPrinter.Print(new RsBlockExpression(body))))
      words[match.Value] = words.GetValueOrDefault(match.Value) + 1;
    return words;
  }

}
