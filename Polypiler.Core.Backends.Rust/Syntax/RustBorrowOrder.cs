using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Backends.Rust.Naming;
using Polypiler.Core.Backends.Rust.Passes;
using Polypiler.Core.Backends.Rust.Printing;

namespace Polypiler.Core.Backends.Rust.Syntax;

/// <summary>
/// The operands of a call that read what an operand before them borrows exclusively, bound to variables before the call:
/// <c>put(&amp;mut l, l.len() as i32)</c> is <c>let length = l.len() as i32; put(&amp;mut l, length)</c>. Rust holds the
/// borrow from its operand on, so rustc refuses the first form (E0502, E0499), and where the borrow is the guard of a cell,
/// <c>&amp;mut o.b.borrow_mut()</c>, the program would panic (#3599, #4272). Only such a call is rewritten, one that built
/// before never is. The order of evaluation stays: an operand before the last one bound that may trap or have an effect is bound
/// as well, and a view that may trap is taken once before them, its range checked where the program checks it. An operand that
/// is itself a borrow of what the call writes cannot be bound; the emitter refuses such a call by name.
/// </summary>
public static class RustBorrowOrder {

  private static readonly Regex _plain = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

  private static readonly Regex _word = new("[A-Za-z_][A-Za-z0-9_]*", RegexOptions.CultureInvariant);

  /// <summary>The methods of a slice that write it, which a vector borrows itself exclusively for before their arguments are evaluated.</summary>
  private static readonly HashSet<string> _sliceWriters = new(StringComparer.Ordinal) { "clone_from_slice", "copy_from_slice", "copy_within", "fill", "rotate_left", "rotate_right", "swap" };

  /// <summary>The methods that give what their receiver holds, a borrow of the same place.</summary>
  private static readonly HashSet<string> _lending = new(StringComparer.Ordinal) { "as_deref", "as_deref_mut", "as_mut", "as_mut_slice", "as_ref", "as_slice", "borrow", "borrow_mut" };

  /// <summary>The methods that neither trap nor change anything, whatever they are called on.</summary>
  private static readonly HashSet<string> _quiet = new(StringComparer.Ordinal) {
    "borrow", "clone", "count", "flatten", "is_empty", "is_none", "is_some", "iter", "len", "max", "min", "to_string", "to_vec",
    "wrapping_add", "wrapping_mul", "wrapping_neg", "wrapping_sub"
  };

  /// <summary>The methods that hand on the value of a checked borrow: <c>view.ok_or(..)?</c>.</summary>
  private static readonly HashSet<string> _checking = new(StringComparer.Ordinal) { "expect", "map_err", "ok_or", "ok_or_else", "unwrap" };

  /// <summary>What an operand borrows exclusively.</summary>
  /// <param name="Place">The variable or the field, <c>self.b</c>.</param>
  /// <param name="InCell">Whether it is the guard of a cell.</param>
  /// <param name="MayTrap">Whether taking the borrow may trap: a part of an array, an element.</param>
  private sealed record Borrowed(string Place, bool InCell, bool MayTrap);

  /// <summary>Every function of a file with the operands of its calls bound where an exclusive borrow before them needs it.</summary>
  /// <param name="file">The file.</param>
  /// <param name="edition">The edition; before 2024 the guard of a cell a block's value takes lives to the end of the statement around the block.</param>
  /// <returns>The file; the same one where no call needs it.</returns>
  public static RsFile Run(RsFile file, int edition = 2024) {
    ArgumentNullException.ThrowIfNull(file);
    var callees = RustSyntaxRewriter.DescendantsAndSelf(file).OfType<RsFunction>().ToLookup(function => function.Name, StringComparer.Ordinal);
    return RustSyntaxRewriter.Rewrite(file, node => node is RsFunction { Body.IsDeclaration: false } function ? new Function(function, callees, edition).Run() : node);
  }

  /// <summary>The rewrite of one function.</summary>
  private sealed class Function(RsFunction function, ILookup<string, RsFunction> callees, int edition) {

    private readonly HashSet<string> _exclusive = [.. function.Parameters.Where(parameter => parameter.TypeName.StartsWith("&mut ", StringComparison.Ordinal)).Select(parameter => parameter.Name),
      .. RustSyntaxRewriter.DescendantsAndSelf(function.Body).OfType<RsLet>().Where(binding => binding is { TypeName: null, Initializer: { } value } && Taken(value) is not null || binding.TypeName?.StartsWith("&mut ", StringComparison.Ordinal) == true).Select(binding => binding.Name)];

    private readonly HashSet<RsBlock> _made = new(ReferenceEqualityComparer.Instance);

    /// <summary>Those of the blocks whose value takes the guard of a cell.</summary>
    private readonly HashSet<RsBlock> _guarded = new(ReferenceEqualityComparer.Instance);

    private HashSet<string>? _names;

    public RsFunction Run() {
      var body = RustSyntaxRewriter.Rewrite(function.Body, node => node switch {
        RsCall call => this.Settled(call, call.Arguments, (operands, type) => call with { Arguments = operands, Type = type }),
        RsMethodCall call => this.Settled(call, [call.Receiver, .. call.Arguments], (operands, type) => call with { Receiver = operands[0], Arguments = [.. operands.Skip(1)], Type = type }),
        RsBlock block => this.Joined(block),
        _ => node
      });
      return this._made.Count == 0 ? function : function with { Body = RustTargetPasses.Unparenthesized(body) };
    }

    /// <summary>A block with the bindings made for what a statement, or its own value, evaluates first written among its statements.</summary>
    private RsBlock Joined(RsBlock block) {
      var statements = new List<RsStatement>();
      foreach (var statement in block.Statements)
        statements.Add(statement switch {
          RsLet { Initializer: { } value } binding when this.Lifted(value, statements) is { } first => binding with { Initializer = first },
          RsExpressionStatement { Expression: var value } when this.Lifted(value, statements) is { } first => new RsExpressionStatement(first),
          _ => statement
        });

      var tail = block.Tail is { } last ? this.Lifted(last, statements) : null;
      return tail is null && statements.Count == block.Statements.Count ? block : block with { Statements = statements, Tail = tail ?? block.Tail };
    }

    /// <summary>An expression without the bindings made for the call it evaluates before anything else, which go to the statements before it; <see langword="null"/> where there are none.</summary>
    private RsExpression? Lifted(RsExpression expression, List<RsStatement> before, bool whole = true) {
      switch (expression) {
        case RsParenthesized { Inner: RsBlockExpression { Block: var block } } when this._made.Contains(block):
          before.AddRange(block.Statements);
          var first = this.Lifted(block.Tail!, before) ?? block.Tail!;
          // What the statement evaluates after the call may read the cell whose guard the call would hold until its end.
          return whole || first is RsPath || !this._guarded.Contains(block) ? first : this.Held(first, before);
        case RsMethodCall call:
          return this.Lifted(call.Receiver, before, false) is { } receiver ? call with { Receiver = receiver } : null;
        case RsBinary binary:
          return this.Lifted(binary.Left, before, false) is { } left ? binary with { Left = left } : null;
        case RsCast cast:
          return this.Lifted(cast.Operand, before, false) is { } operand ? cast with { Operand = operand } : null;
        case RsTry attempt:
          return this.Lifted(attempt.Operand, before, false) is { } tried ? attempt with { Operand = tried } : null;
        case RsReturn { Value: { } given } result:
          return this.Lifted(given, before) is { } returned ? result with { Value = returned } : null;
        case RsIf choice:
          return this.Lifted(choice.Condition, before, false) is { } condition ? choice with { Condition = condition } : null;
        case RsAssign { Target: RsPath } assign:
          return this.Lifted(assign.Value, before) is { } value ? assign with { Value = value } : null;
        default:
          return null;
      }
    }

    /// <summary>A value bound to a variable, so that what it borrows is given back before anything else is evaluated.</summary>
    private RsPath Held(RsExpression value, List<RsStatement> statements) {
      var name = this.Fresh("value");
      statements.Add(new RsLet(name, false, null, value));
      return new RsPath(name) { Type = value.Type };
    }

    /// <summary>A call as it is, or behind the bindings of the operands that read what one before them borrows.</summary>
    private RsNode Settled(RsExpression call, IReadOnlyList<RsExpression> operands, Func<IReadOnlyList<RsExpression>, Polypiler.Core.IR.IrType?, RsExpression> made) {
      for (var at = 0; at < operands.Count - 1; ++at) {
        if (this.Written(call, operands, at) is not { } borrowed)
          continue;

        var reading = Enumerable.Range(at + 1, operands.Count - at - 1).Where(index => Reads(operands[index], borrowed)).ToList();
        if (reading.Count == 0)
          continue;
        if (reading.Any(index => !IsBindable(operands[index], borrowed)))
          return call;

        return this.Bound(operands, at, borrowed, reading, settled => made(settled, call.Type), call.Type);
      }

      return call;
    }

    /// <summary>What an operand of a call borrows exclusively while the ones after it are evaluated; <see langword="null"/> for none.</summary>
    private Borrowed? Written(RsExpression call, IReadOnlyList<RsExpression> operands, int at) {
      if (Taken(operands[at]) is { } taken)
        return taken;
      if (call is RsMethodCall method && at == 0)
        return Place(operands[0]) is { } receiver && (_sliceWriters.Contains(method.Name) || receiver.InCell) ? new Borrowed(receiver.Name, receiver.InCell, false) : null;

      // A variable that is such a borrow is lent on where the function called takes one.
      if (operands[at] is not RsPath { Name: var name } || !this._exclusive.Contains(name))
        return null;

      var (callee, index) = call switch {
        RsCall { Callee: RsPath path } => (path.Name[(path.Name.LastIndexOf(':') + 1)..], at),
        RsMethodCall invoked => (invoked.Name, at),
        _ => ("", at)
      };
      return callee.EndsWith("_mut", StringComparison.Ordinal) && at == 0 || callees[callee].Any(candidate => index < candidate.Parameters.Count && candidate.Parameters[index].TypeName.StartsWith("&mut ", StringComparison.Ordinal))
        ? new Borrowed(name, false, false) : null;
    }

    private RsExpression Bound(IReadOnlyList<RsExpression> operands, int at, Borrowed borrowed, List<int> reading, Func<IReadOnlyList<RsExpression>, RsExpression> made, Polypiler.Core.IR.IrType? type) {
      var last = reading[^1];
      var bound = Enumerable.Range(0, last + 1).Where(index => index != at && (reading.Contains(index) || !IsQuiet(operands[index]))).ToHashSet();
      // A variable an operand bound after it gives another value is read before that.
      foreach (var index in Enumerable.Range(0, last).Where(index => index != at && !bound.Contains(index)).ToList())
        if (bound.Any(later => later > index && Stores(operands[later], operands[index])))
          bound.Add(index);

      var settled = operands.ToList();
      var statements = new List<RsStatement>();
      // The positions of a view in a block of their own stand before everything after them.
      if (settled[at] is RsBlockExpression { Block: { Tail: { } view } block }) {
        statements.AddRange(block.Statements);
        settled[at] = view;
      }

      var ahead = borrowed.MayTrap && bound.Any(index => index > at && !IsQuiet(operands[index]));
      for (var index = 0; index <= last; ++index) {
        if (index == at) {
          if (ahead) {
            settled[at] = this.Steadied(settled[at], statements);
            statements.Add(new RsLet("_", false, null, settled[at]));
          }

          continue;
        }

        if (bound.Contains(index))
          settled[index] = this.Bind(operands[index], borrowed, statements);
      }

      var call = made(settled);
      var result = new RsBlock(statements, borrowed.InCell && edition < 2024 && type is not null && type != Polypiler.Core.IR.IrType.Void ? this.Held(call, statements) : call);
      this._made.Add(result);
      if (borrowed.InCell)
        this._guarded.Add(result);
      return new RsParenthesized(new RsBlockExpression(result) { Type = type }) { Type = type };
    }

    /// <summary>A view whose positions are variables or literals, so that it may be taken twice.</summary>
    private RsExpression Steadied(RsExpression view, List<RsStatement> statements) => view switch {
      RsCall call => call with { Arguments = [this.Steadied(call.Arguments[0], statements), .. call.Arguments.Skip(1).Select(position => IsQuiet(position) ? position : this.Bind(position, null, statements))] },
      RsTry attempt => attempt with { Operand = this.Steadied(attempt.Operand, statements) },
      RsMethodCall checking => checking with { Receiver = this.Steadied(checking.Receiver, statements) },
      RsReference { Operand: RsIndex index } reference when !IsQuiet(index.Index) => reference with { Operand = index with { Index = this.Bind(index.Index, null, statements) } },
      _ => view
    };

    /// <summary>An operand as the variable that holds its value: of a borrowed temporary the temporary, of a borrowed string of what is written a copy.</summary>
    private RsExpression Bind(RsExpression operand, Borrowed? borrowed, List<RsStatement> statements) {
      var (value, lent) = operand is RsReference { Mutable: false } reference ? (reference.Operand, true) : (operand, false);
      if (lent && Place(value) is not null) {
        if (borrowed is null || !Reads(value, borrowed))
          lent = false;
        else
          value = new RsMethodCall(value, "to_vec", []) { Type = operand.Type };
      }

      if (!lent && operand is RsReference)
        value = operand;
      else if (value is RsParenthesized { Inner: var inner })
        value = inner;

      var name = this.Fresh(value is RsCast { Operand: RsMethodCall { Name: "len" or "count" } } ? "length" : "value");
      statements.Add(new RsLet(name, false, null, value));
      var path = new RsPath(name) { Type = operand.Type };
      return lent ? new RsReference(false, path) { Type = operand.Type } : path;
    }

    private string Fresh(string stem) {
      this._names ??= [.. _word.Matches(RustPrinter.Print(function)).Select(match => match.Value)];
      var name = RustNames.Unique([stem], name => name, this._names)[0];
      this._names.Add(name);
      return name;
    }

  }

  /// <summary>What an expression borrows exclusively: <c>&amp;mut a</c>, a view of it, the one a block gives or a check hands on.</summary>
  private static Borrowed? Taken(RsExpression expression) => expression switch {
    RsReference { Mutable: true, Operand: var operand } => Place(operand) is { } place ? new Borrowed(place.Name, place.InCell, place.Indexed) : null,
    RsCall { Callee: RsPath { Name: var name }, Arguments: [var source, ..] } when name.EndsWith("_mut", StringComparison.Ordinal) => Taken(source) is { } taken ? taken with { MayTrap = true }
      : source is RsPath && Place(source) is { } lent ? new Borrowed(lent.Name, false, true) : null,
    RsTry { Operand: var operand } => Taken(operand),
    RsMethodCall { Name: var name, Receiver: var receiver } when _checking.Contains(name) => Taken(receiver),
    RsBlockExpression { Block.Tail: { } tail } => Taken(tail),
    RsParenthesized { Inner: var inner } => Taken(inner),
    _ => null
  };

  /// <summary>The variable or field an expression names, through its elements, the guard of its cell and what it refers to; <see langword="null"/> for any other.</summary>
  private static (string Name, bool InCell, bool Indexed)? Place(RsExpression expression) => expression switch {
    RsPath { Name: var name } when _plain.IsMatch(name) => (name, false, false),
    RsField field => Place(field.Target) is { } owner ? owner with { Name = owner.Name + "." + field.Name } : null,
    RsIndex index => Place(index.Target) is { } array ? array with { Indexed = true } : null,
    RsParenthesized { Inner: var inner } => Place(inner),
    RsUnary { Operator: "*", Operand: var operand } => Place(operand),
    RsReference { Operand: var operand } => Place(operand),
    RsMethodCall { Name: var name, Arguments.Count: 0, Receiver: var receiver } when _lending.Contains(name) => Place(receiver) is { } held ? held with { InCell = held.InCell || name == "borrow_mut" } : null,
    _ => null
  };

  /// <summary>
  /// Whether an expression reads what is borrowed: the same place, a part of it, or the whole it is a part of. Of a cell only
  /// the place itself and its parts count, as its owner may be lent without the cell being read.
  /// </summary>
  private static bool Reads(RsExpression expression, Borrowed borrowed) {
    var pending = new Stack<RsNode>([expression]);
    while (pending.TryPop(out var node)) {
      if (node is RsPath or RsField && Place((RsExpression)node) is { Name: var name }) {
        if (name == borrowed.Place || name.StartsWith(borrowed.Place + ".", StringComparison.Ordinal) || !borrowed.InCell && borrowed.Place.StartsWith(name + ".", StringComparison.Ordinal))
          return true;
        // The whole chain is this one place: what it starts with is not read for itself.
        if (IsChain((RsExpression)node))
          continue;
      }

      foreach (var child in RustSyntaxRewriter.Children(node))
        pending.Push(child);
    }

    return false;
  }

  private static bool IsChain(RsExpression expression) => expression is RsPath || expression is RsField { Target: var target } && IsChain(target);

  /// <summary>Whether an operand that reads what is borrowed is a value of its own once it is bound, or a string that can be copied.</summary>
  private static bool IsBindable(RsExpression operand, Borrowed borrowed) => operand switch {
    _ when Taken(operand) is { } other && Reads(new RsPath(other.Place), borrowed) => false,
    RsClosure or { Type.IsView: true } => false,
    RsReference { Mutable: false, Operand: var value } => Place(value) is null ? value.Type is not { IsView: true } : operand.Type is { IsString: true },
    RsReference => false,
    _ => operand is not (RsPath or RsField) || operand.Type is not { IsArray: true }
  };

  /// <summary>Whether evaluating an expression neither traps nor changes anything.</summary>
  private static bool IsQuiet(RsExpression expression) => expression switch {
    RsLiteral or RsPath or RsString or RsClosure => true,
    RsField field => IsQuiet(field.Target),
    RsReference reference => IsQuiet(reference.Operand),
    RsParenthesized parenthesized => IsQuiet(parenthesized.Inner),
    RsCast cast => IsQuiet(cast.Operand),
    RsUnary unary => unary.Operator != "-" && IsQuiet(unary.Operand),
    RsBinary binary => binary.Operator is "&" or "|" or "^" or "&&" or "||" or "==" or "!=" or "<" or "<=" or ">" or ">=" && IsQuiet(binary.Left) && IsQuiet(binary.Right),
    RsMethodCall call => _quiet.Contains(call.Name) && IsQuiet(call.Receiver) && call.Arguments.All(IsQuiet),
    RsCall { Callee: RsPath { Name: var name } } call => (name == "Some" || name.EndsWith("::from", StringComparison.Ordinal)) && call.Arguments.All(IsQuiet),
    _ => false
  };

  /// <summary>Whether evaluating one expression stores into a variable another one reads.</summary>
  private static bool Stores(RsExpression stored, RsExpression read)
    => RustSyntaxRewriter.DescendantsAndSelf(stored).Any(node => node switch {
      RsAssign { Target: var target } => Place(target) is { } place && Reads(read, new Borrowed(place.Name, false, false)),
      RsExpression borrow => Taken(borrow) is { } taken && Reads(read, taken),
      _ => false
    });

}
