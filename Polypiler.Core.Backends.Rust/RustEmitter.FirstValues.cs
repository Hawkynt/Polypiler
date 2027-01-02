using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A body whose bindings all have a value where rustc may take them for read (#4963): a variable a <c>try</c> gives a value on
    /// every path that goes on, which rustc does not see through the outcome of the <c>try</c> (E0381), starts as the empty value
    /// of its type, which nothing reads. A type without one is refused.
    /// </summary>
    private RsBlock FirstValues(RsBlock body) {
      var unset = RustLiveness.ReadUnset(body);
      return unset.Count == 0 ? body : RustSyntaxRewriter.Rewrite(body, node => node is RsLet binding && unset.Contains(binding)
        ? binding with { Mutable = true, Initializer = FirstValue(binding.TypeName) ?? this.Refuse($"a variable of the type {binding.TypeName} that a try gives its first value") }
        : node);
    }

    private static readonly HashSet<string> _integers = ["i8", "i16", "i32", "i64", "i128", "isize", "u8", "u16", "u32", "u64", "u128", "usize"];

    /// <summary>The empty value of a type a variable is declared with, or <see langword="null"/> where it has none that costs nothing.</summary>
    private RsExpression? FirstValue(string? type) => type switch {
      "f32" or "f64" => new RsLiteral("0.0"),
      "bool" => new RsLiteral("false"),
      not null when type.StartsWith("Option<", StringComparison.Ordinal) => new RsPath("None"),
      not null when type.StartsWith("Vec<", StringComparison.Ordinal) => new RsCall(new RsPath("Vec::new"), []),
      not null when type.StartsWith("&[", StringComparison.Ordinal) => new RsReference(false, new RsArray([])),
      not null when type.StartsWith("&mut [", StringComparison.Ordinal) => new RsReference(true, new RsArray([])),
      not null when _integers.Contains(type) => new RsLiteral("0"),
      _ when this._types.Any(pair => pair.Value == type && (pair.Key is IrEnumType || pair.Key is IrStructType { HasDefault: true } made && !OwnsBuffer(made))) => new RsCall(new RsPath($"{type}::default"), []),
      _ => null
    };

    /// <summary>Whether a variable without a value is given one by the body and the clauses of one <c>try</c> alone.</summary>
    private bool IsGivenByTry(IrDeclare declare) {
      if (declare.Initializer is not null)
        return false;

      bool Gives(IrStmt statement) => statement is IrAssign assign && assign.Local == declare.Local
        || IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node is IrStep { Target: IrLocalRef { Local: var stepped } } && stepped == declare.Local || node is IrBind bind && bind.Local == declare.Local);

      var statements = IrClosures.Within(this._function.Body).ToList();
      var given = statements.Where(Gives).ToHashSet<IrStmt>(ReferenceEqualityComparer.Instance);
      return statements.OfType<IrTry>().Any(attempt => IrClosures.Within(attempt.Body).Concat(attempt.Catches.SelectMany(clause => IrClosures.Within(clause.Body))).Count(given.Contains) == given.Count);
    }

  }

}
