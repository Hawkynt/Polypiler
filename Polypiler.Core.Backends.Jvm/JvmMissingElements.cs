using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The part of O0030 for elements that may be missing (#3463): <c>ToInt32(a + (inside ? k[i] : NaN))</c>, what
/// JavaScript's <c>(a + k[i]) | 0</c> is. An operation with a NaN gives a NaN, and ECMA-262's <c>ToInt32</c> and
/// <c>ToUint32</c> give 0 for it, so the conversion is <c>ToInt32(a + (inside ? k[i] : (m := 0))) &amp; m</c> with an
/// <c>m</c> that is -1 in front of the statement, whose sum <see cref="FloatCounters"/> and <see cref="IrIntegralFloats"/>
/// compute with integers. Every operand stays where it was evaluated, so that no effect and no trap changes its place.
/// </summary>
internal static class JvmMissingElements {

  /// <summary>The module with those conversions rewritten; the module itself where it has none.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module.</returns>
  public static IrModule Run(IrModule module) {
    var constructors = module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
    var functions = module.Functions.Select(function => Rewritten(function, constructors.Contains(function.Name))).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  /// <summary>Whether an expression is a choice of which one side is no number.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns><see langword="true"/> for one whose value may be missing.</returns>
  public static bool IsMissing(IrExpr expression) => expression is IrConditional choice && (IsNaN(choice.WhenTrue) || IsNaN(choice.WhenFalse));

  /// <summary>Whether an expression is the constant that stands for a missing element.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns><see langword="true"/> for a NaN.</returns>
  public static bool IsNaN(IrExpr expression) => expression is IrConst { Type.Kind: IrTypeKind.F64 } constant && double.IsNaN(BitConverter.Int64BitsToDouble(constant.Value));

  /// <summary>Whether a choice in a tree of floats, below its operators and choices, is a missing one.</summary>
  /// <param name="expression">The tree.</param>
  /// <returns><see langword="true"/> where it has one.</returns>
  public static bool HasMissing(IrExpr expression) => IsMissing(expression) || expression switch {
    IrConditional choice => HasMissing(choice.WhenTrue) || HasMissing(choice.WhenFalse),
    IrUnary { Type.Kind: IrTypeKind.F64 } or IrBinary { Type.Kind: IrTypeKind.F64 } => IrTree.Operands(expression).Any(HasMissing),
    _ => false
  };

  private static IrFunction Rewritten(IrFunction function, bool isConstructor) {
    // The call of another constructor has to stay the first statement: nothing is declared in front of it.
    var chain = isConstructor && function.Body.Statements is [IrExprStmt { Expression: IrCall } first, ..] ? first : null;
    var rewriter = new Rewriter([.. function.Parameters.Concat(function.Locals).Select(local => local.Name)], chain);
    var body = rewriter.Block(function.Body);
    return ReferenceEquals(body, function.Body) ? function : function with { Body = body, Locals = [.. function.Locals, .. rewriter.Masks] };
  }

  /// <summary>The rewriting of one function.</summary>
  /// <param name="taken">The names of the variables of the function so far.</param>
  /// <param name="chain">The statement that can have no declaration in front of it, or <see langword="null"/>.</param>
  private sealed class Rewriter(HashSet<string> taken, IrStmt? chain) {

    /// <summary>The variables made, each 0 once an element was missing and -1 before.</summary>
    public List<IrLocal> Masks { get; } = [];

    /// <summary>The declarations of those of the statement at hand.</summary>
    private List<IrStmt> _declared = [];

    /// <summary>Whether the statement at hand evaluates its expressions again and again.</summary>
    private bool _repeats;

    /// <summary>Whether a variable can be declared in front of the statement at hand.</summary>
    private bool _declares;

    /// <summary>A block rewritten, or itself; each statement has the variables it needs declared in front of it.</summary>
    public IrBlock Block(IrBlock block) {
      var (declared, repeats, declares) = (this._declared, this._repeats, this._declares);
      var statements = new List<IrStmt>();
      var isSame = true;
      foreach (var statement in block.Statements) {
        this._declared = [];
        this._repeats = statement is IrWhile or IrDoWhile or IrFor;
        this._declares = !ReferenceEquals(statement, chain);
        var rewritten = this.Statement(statement);
        statements.AddRange(this._declared);
        statements.Add(rewritten);
        isSame &= ReferenceEquals(rewritten, statement);
      }

      (this._declared, this._repeats, this._declares) = (declared, repeats, declares);
      return isSame ? block : new(statements) { Origins = block.Origins };
    }

    private IrStmt Statement(IrStmt statement) {
      if (statement is IrBlock block)
        return this.Block(block);

      var (own, inner) = (IrTree.Expressions(statement), IrTree.Blocks(statement));
      var (expressions, blocks) = (Each(own, this.Expression), Each(inner, this.Block));
      return ReferenceEquals(expressions, own) && ReferenceEquals(blocks, inner) ? statement : IrTree.With(statement, expressions, blocks);
    }

    private IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrLambda:
          // O0030 computes nothing in a lambda, so a mask would only cost there.
          return expression;
        case IrBlockValue value: {
          var (body, result) = (this.Block(value.Body), this.Expression(value.Value));
          return ReferenceEquals(body, value.Body) && ReferenceEquals(result, value.Value) ? value : value with { Body = body, Value = result };
        }
      }

      var before = IrTree.Operands(expression);
      var operands = Each(before, this.Expression);
      var rebuilt = ReferenceEquals(operands, before) ? expression : IrTree.With(expression, operands);
      return rebuilt is IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } argument] } conversion && HasMissing(argument)
        ? this.Converted(conversion, argument)
        : rebuilt;
    }

    /// <summary>A number converted as an intrinsic converts it: the sides of a choice for themselves, a sum with a mask.</summary>
    private IrExpr Converted(IrIntrinsic conversion, IrExpr value) => value switch {
      _ when IsNaN(value) => new IrConst(conversion.Type, 0),
      IrConditional choice when HasMissing(choice) => new IrConditional(choice.Condition, this.Converted(conversion, choice.WhenTrue), this.Converted(conversion, choice.WhenFalse)) { Origins = conversion.Origins },
      IrConvert { Operand: { Type: { IsInteger: true, Bits: <= 32 } } integer } => integer.Type == conversion.Type ? integer : new IrConvert(conversion.Type, integer) { Origins = conversion.Origins },
      _ when this._declares && HasMissing(value) && JvmConversionCalls.Largest(value) is not null => this.Masked(conversion, value),
      _ => conversion with { Arguments = [value] }
    };

    private IrBinary Masked(IrIntrinsic conversion, IrExpr tree) {
      var name = "$whole";
      for (var index = 2; !taken.Add(name); ++index)
        name = $"$whole{index}";
      var mask = new IrLocal(name, conversion.Type);
      this.Masks.Add(mask);
      var every = new IrConst(mask.Type, mask.Type == IrType.U32 ? uint.MaxValue : -1);
      this._declared.Add(new IrDeclare(mask, every));
      IrExpr whole = conversion with { Arguments = [Present(tree, new IrConvert(IrType.F64, new IrBind(mask, new IrConst(mask.Type, 0))))] };
      // The condition of a loop starts anew each time.
      if (this._repeats)
        whole = new IrBinary(IrBinaryOp.And, new IrBind(mask, every), whole);
      return new(IrBinaryOp.And, whole, new IrLocalRef(mask)) { Origins = conversion.Origins };
    }

    /// <summary>A tree with another number in the place of those that are missing.</summary>
    private static IrExpr Present(IrExpr tree, IrExpr missing) => tree switch {
      _ when IsNaN(tree) => missing,
      IrConditional choice => new IrConditional(choice.Condition, Present(choice.WhenTrue, missing), Present(choice.WhenFalse, missing)) { Origins = choice.Origins },
      IrUnary or IrBinary => IrTree.With(tree, [.. IrTree.Operands(tree).Select(operand => Present(operand, missing))]),
      _ => tree
    };

    /// <summary>The items rewritten, or the list itself where none is another one.</summary>
    private static IReadOnlyList<T> Each<T>(IReadOnlyList<T> items, Func<T, T> rewrite) where T : class {
      var rewritten = items.Select(rewrite).ToList();
      return rewritten.Zip(items).All(pair => ReferenceEquals(pair.First, pair.Second)) ? items : rewritten;
    }

  }

}
