using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The copies of a function by the constant key its calls pass (#2955; ADR 0300, specialisation per call shape): a function of the
/// module that reads <c>o[key]</c> of a parameter <c>key</c> it never assigns, as asymmetric/dilithium.js's
/// <c>parameterSetByLength(length, field)</c> reads <c>set[field]</c>, gets one copy per string literal the calls of the file pass
/// there, named after the key - <c>parameterSetByLength_privateKeySize</c> - in which <c>o[key]</c> is the plain read of the field.
/// The function itself stays where it is public or a call passes it a key that is no literal, and reads the field there by a
/// dispatch over the key.
/// </summary>
public static partial class JavaScriptFrontend {

  /// <summary>Adds the copies by key to the candidates and says which copy each call of a literal key calls.</summary>
  private static Dictionary<CallSite, Candidate> KeyCopies(List<Candidate> candidates, Program program, Dictionary<CallSite, Candidate> redirects) {
    var keyed = new Dictionary<CallSite, Candidate>();
    var redirected = redirects.Keys.Select(site => site.Callee).ToHashSet();
    var calls = Nodes(program).OfType<CallExpression>().Where(call => call.Callee is Identifier && !redirected.Contains(call.Callee)).ToList();
    foreach (var original in candidates.ToList()) {
      if (original is not { Class: null, IsNested: false, IsProperty: false, BoundKey: null } || KeyParameter(original.Function) is not var (name, index))
        continue;

      var own = calls.Where(call => call.Callee is Identifier { Name: var called } && called == original.Name).ToList();
      var literal = own.Where(call => call.Arguments.Count > index && call.Arguments[index] is StringLiteral && !call.Arguments.Take(index + 1).Any(argument => argument is SpreadElement)).ToList();
      if (literal.Count == 0)
        continue;

      var made = new Dictionary<string, Candidate>();
      foreach (var call in literal) {
        var key = ((StringLiteral)call.Arguments[index]).Value;
        if (!made.TryGetValue(key, out var copy)) {
          var copyName = $"{original.Name}_{Spelt(key)}";
          if (candidates.Exists(candidate => candidate.Name == copyName))
            continue;

          copy = made[key] = new Candidate(copyName, original.Anchor, original.Function) {
            Documentation = original.Documentation, Problem = original.Problem, BoundKey = (name, key)
          };
          candidates.Insert(candidates.IndexOf(original) + made.Count, copy);
        }

        keyed[new(call.Callee)] = copy;
      }

      // The function itself goes where nothing but its copies is called: no caller outside, every call of the file a literal key.
      if (!original.IsPublic && own.All(call => keyed.ContainsKey(new(call.Callee))))
        candidates.Remove(original);
    }

    return keyed;
  }

  /// <summary>The name and the place of the one parameter a function reads as the key of a computed member and never assigns, or <see langword="null"/>.</summary>
  private static (string Name, int Index)? KeyParameter(IFunction function) {
    var parameters = function.Params.Select((parameter, index) => (Parameter: parameter, Index: index)).Where(entry => entry.Parameter is Identifier).ToList();
    var nodes = Nodes(function.Body).ToList();
    var keys = parameters.Where(entry => {
      var name = ((Identifier)entry.Parameter).Name;
      return nodes.Exists(node => node is MemberExpression { Computed: true, Property: Identifier { Name: var read } } && read == name)
        && !nodes.Exists(node => node is AssignmentExpression { Left: Identifier { Name: var written } } && written == name || node is UpdateExpression { Argument: Identifier { Name: var stepped } } && stepped == name
          || node is IFunction inner && inner != function);
    }).ToList();
    return keys is [var only] ? (((Identifier)only.Parameter).Name, only.Index) : null;
  }

  /// <summary>A key as a part of a name: each character no identifier has is an underscore.</summary>
  private static string Spelt(string key) => new([.. key.Select(character => char.IsAsciiLetterOrDigit(character) ? character : '_')]);

  private static IEnumerable<Node> Nodes(Node root) {
    var pending = new Stack<Node>();
    pending.Push(root);
    while (pending.Count > 0) {
      var node = pending.Pop();
      yield return node;
      foreach (var child in node.ChildNodes)
        pending.Push(child);
    }
  }

}
