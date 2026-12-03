using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// What the callers in a file pass to the array-reference parameters of its subs (#1595): the types a
/// second lowering gives those parameters. A sub only the file calls, whose callers all pass one list
/// type, takes that type. A sub whose callers disagree, or that others may call too, gets one copy per
/// list type its callers pass, and each call goes to the copy of its argument's type; a reference stays
/// a reference, so no call copies the list.
/// </summary>
internal sealed class PerlArgumentTypes {

  /// <summary>The type a parameter takes, by sub and parameter index.</summary>
  public Dictionary<(string Key, int Index), IrType> Direct { get; } = [];

  /// <summary>The copies of a sub, by sub: the parameter each is made for, its type and the suffix of its name.</summary>
  public Dictionary<string, List<(int Index, IrType Type, string Suffix)>> Copies { get; } = new(StringComparer.Ordinal);

  /// <summary>The types from what the first lowering saw passed, by sub and parameter index.</summary>
  public static PerlArgumentTypes Of(
    IReadOnlyDictionary<(string Key, int Index), List<IrType>> passed,
    IReadOnlyDictionary<string, (string Package, string Name, PerlSub Sub, bool IsPublic)> subs) {
    var result = new PerlArgumentTypes();
    foreach (var group in passed.GroupBy(entry => entry.Key.Key)) {
      var parameters = group.Select(entry => (entry.Key.Index, Types: entry.Value.Distinct().ToArray())).ToArray();
      if (!subs[group.Key].IsPublic && parameters.All(parameter => parameter.Types.Length == 1)) {
        foreach (var (index, types) in parameters)
          result.Direct[(group.Key, index)] = types[0];
        continue;
      }

      // One parameter whose callers pass several types: a copy for each.
      if (parameters is [var (only, kinds)])
        result.Copies[group.Key] = [.. kinds.Select(type => (only, type, Suffix(type)))];
    }

    return result;
  }

  /// <summary>The part of a copy's name its parameter type gives: <c>list&lt;i32&gt;</c> is <c>list_i32</c>.</summary>
  private static string Suffix(IrType type)
    => string.Join('_', type.ToString().Split(['<', '>', ',', ' ', '[', ']'], StringSplitOptions.RemoveEmptyEntries));

}
