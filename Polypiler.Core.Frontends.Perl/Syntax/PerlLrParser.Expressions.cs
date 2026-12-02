using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Core.Frontends.Perl.Syntax;

internal sealed partial class PerlLrParser {

  // The binary operators of perlop by precedence, lowest first, from the range operator up.
  private static readonly Dictionary<string, int> _binaryLevels = new(StringComparer.Ordinal) {
    ["||"] = 8, ["//"] = 8, ["^^"] = 8,
    ["&&"] = 9,
    ["|"] = 10, ["^"] = 10, ["|."] = 10, ["^."] = 10,
    ["&"] = 11, ["&."] = 11,
    ["=="] = 12, ["!="] = 12, ["<=>"] = 12, ["eq"] = 12, ["ne"] = 12, ["cmp"] = 12, ["~~"] = 12,
    ["<"] = 13, [">"] = 13, ["<="] = 13, [">="] = 13, ["lt"] = 13, ["gt"] = 13, ["le"] = 13, ["ge"] = 13,
    ["isa"] = 14,
    ["<<"] = 16, [">>"] = 16,
    ["+"] = 17, ["-"] = 17, ["."] = 17,
    ["*"] = 18, ["/"] = 18, ["%"] = 18, ["x"] = 18,
    ["=~"] = 19, ["!~"] = 19
  };

  private static readonly HashSet<string> _assignments = new(StringComparer.Ordinal) {
    "=", "**=", "+=", "-=", "*=", "/=", ".=", "%=", "x=", "&=", "|=", "^=", "<<=", ">>=", "&&=", "||=", "//=", "&.=", "|.=", "^.=", "^^="
  };

  private bool FollowedByCallParen(PerlToken word) => this._lexer.At(this._lexer.SkipSpace(word.End)) == '(';

  /// <summary>Whether a token read as a term can start one.</summary>
  private bool CanStartTerm(PerlToken token) {
    switch (token.Kind) {
      case PerlTokenKind.End:
        return false;
      case PerlTokenKind.Word:
        if (token.AutoQuoted)
          return true;
        return token.Text == "x" || !PerlWordSets.IsOperatorWord(token.Text, this.Feature("isa"));
      case PerlTokenKind.Operator:
        return PerlWordSets.TermOperators.Contains(token.Text);
      default:
        return true;
    }
  }


  private static string VersionString(string text) {
    var parts = text.TrimStart('v').Replace("_", "", StringComparison.Ordinal).Split('.');
    var chars = new System.Text.StringBuilder();
    foreach (var part in parts)
      chars.Append(char.ConvertFromUtf32(Math.Min(int.Parse(part, System.Globalization.CultureInfo.InvariantCulture), 0x10FFFF)));
    return chars.ToString();
  }

}
