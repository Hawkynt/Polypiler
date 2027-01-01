using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Loops over the indexes of an array or a list as Go's range (#3430).
  private sealed partial class Writer {

    /// <summary>
    /// A loop from 0 up to the length of an array or a list as Go's range: <c>for i, x := range a</c>, without the
    /// index where only elements are read, and without the element where the body may write one. The index is an
    /// <c>int</c> then, so the body may use it only where that is the same number: as an index, in a conversion and
    /// beside a literal.
    /// </summary>
    /// <param name="counter">The counter, which nothing reads after the loop.</param>
    /// <param name="first">The value the counter starts with.</param>
    /// <param name="condition">The condition of the loop.</param>
    /// <param name="body">The statements of a pass, without the step.</param>
    /// <param name="step">The step.</param>
    /// <param name="written">The statements of a pass in Go.</param>
    /// <returns>The loop, or <see langword="null"/> where it stays one of three clauses.</returns>
    private GoRange? Ranged(IrLocal counter, IrExpr first, IrExpr condition, IReadOnlyList<IrStmt> body, IrStmt step, List<GoStmt> written) {
      if (counter.Type != IrType.I32 || first is not IrConst { Value: 0 } || Limit(counter, condition, step) is not { } limit || Counted(limit) is not { } source
        || !(source is IrConstRef || IsPath(source)) || this.MayBeNull(source))
        return null;

      var block = new IrBlock(body);
      if (Writes(block, counter) || !this.IsKept(source, block)
        // The key of a map has its type.
        || IrTree.Nodes(block).Any(node => node is IrCollection { Arguments: [{ Type.IsList: false }, ..] keyed } && keyed.Skip(1).SelectMany(IrTree.Nodes).Any(read => read is IrLocalRef { Local: var key } && key == counter)))
        return null;

      var (items, index) = (this.ItemsOf(source), Name(this.LocalName(counter)));
      var place = GoSyntaxRewriter.Shape(new GoIndex(items, index));
      bool IsElement(GoNode node) => node is GoIndex && GoSyntaxRewriter.Shape(node) == place;

      // A closure sees one variable for all passes before Go 1.22.
      var isOwn = this.Has(GoCapabilities.PerIterationLoopVariables) || !IrTree.Nodes(block).Any(node => node is IrLambda);
      var rest = written;
      GoIdent? element = null;
      if (isOwn && written is [GoAssign { Op: ":=", Left: [GoIdent held], Right: [var value] }, ..] && IsElement(value)) {
        element = held;
        rest = [.. written.Skip(1)];
      }

      // The index is inside, so an element read for its panic alone does nothing.
      rest = [.. rest.Where(statement => statement is not GoAssign { Left: [GoIdent { Name: "_" }], Right: [var unused] } || !IsElement(unused))];
      var isRead = rest.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).Any(IsElement);
      GoIdent? unnamed = null;
      if (isRead && isOwn && !(element is { } taken && IsChanged(rest, taken.Name)) && this.IsUnwritten(source, block)) {
        element ??= unnamed = Name("");
        rest = [.. rest.Select(statement => (GoStmt)GoSyntaxRewriter.Replace(statement, node => IsElement(node) ? element : null))];
      }

      // The other side of a comparison is an int as well then.
      rest = [.. rest.Select(statement => (GoStmt)GoSyntaxRewriter.Replace(statement, node => node is GoBinary { Op: "==" or "!=" or "<" or "<=" or ">" or ">=" } test
        ? IsExact(test.Left, index.Name) && Length(test.Right) is var right && right != test.Right ? test with { Right = right }
          : IsExact(test.Right, index.Name) && Length(test.Left) is var left && left != test.Left ? test with { Left = left } : null
        : null))];
      if (!rest.All(statement => IsNumberOnly(statement, index.Name)))
        return null;

      // Only a loop that is a range takes a name.
      if (unnamed is not null) {
        element = Name(this.Fresh("x"));
        rest = [.. rest.Select(statement => (GoStmt)GoSyntaxRewriter.Replace(statement, node => ReferenceEquals(node, unnamed) ? element : null))];
      }

      var isCounted = rest.SelectMany(GoSyntaxRewriter.Names).Contains(index.Name);
      return isCounted || element is not null
        ? new GoRange(isCounted ? index : Name("_"), element, true, items, new GoBlock(rest))
        : new GoRange(null, null, false, items, new GoBlock(rest));
    }

    /// <summary>The array, view or list whose length an expression is.</summary>
    private static IrExpr? Counted(IrExpr length) => Whole(length) is IrIntrinsic { Op: IrIntrinsicOp.ViewLength, Arguments: [var view] } ? view : Measured(length);

    /// <summary>Whether a block leaves the array or list a place names there, and a list as long as it is.</summary>
    private bool IsKept(IrExpr source, IrBlock block)
      => !(source.Type.IsList && this.MayChange(block, source.Type, false, false)) && this.IsNamed(source, block);

    /// <summary>Whether a place names the same array or list while a block runs.</summary>
    private bool IsNamed(IrExpr place, IrBlock block) => place switch {
      IrLocalRef { Local: var local } => !Writes(block, local) && !this._shared.Contains(local),
      IrFieldLoad { Target.Type.IsObject: true } load => this.IsNamed(load.Target, block) && !this.MayAssign(block, load.Field, null),
      IrGlobalRef { Global: var global } => !this.MayAssign(block, null, global),
      _ => place is IrConstRef
    };

    /// <summary>
    /// Whether a block may give a field, of whichever object, or a global another value, itself or in a function it calls. Of a
    /// function value, a method of an interface and what is read or written through a reference nothing is known.
    /// </summary>
    private bool MayAssign(IrBlock block, IrField? field, IrGlobal? global) {
      bool IsPlace(IrExpr place) => place switch {
        IrFieldLoad load => load.Field == field || IsPlace(load.Target),
        IrGlobalRef reference => reference.Global == global,
        _ => false
      };
      var seen = new HashSet<string>(StringComparer.Ordinal);
      var open = new Queue<IrBlock>([block]);
      while (open.TryDequeue(out var body)) {
        if (IrTreeStatements(body).Any(statement => statement is IrFieldStore store && store.Field == field || statement is IrGlobalAssign assignment && assignment.Global == global
          || statement is IrRefStore or IrForEachSequence or IrYield or IrYieldFrom or IrUsing))
          return true;

        foreach (var node in IrTree.Nodes(body)) {
          if (node is IrLambda or IrInvoke or IrBoundMethod or IrFunctionRef or IrAwait or IrAsync or IrSequence or IrCursor or IrForeignCall or IrMethodCall { Kind: IrMethodCallKind.Interface }
            || (node is IrStep step && IsPlace(step.Target)) || (node is IrRef reference && IsPlace(reference.Place)))
            return true;

          foreach (var name in this.Reached(node).Where(seen.Add))
            open.Enqueue(this._byName[name].Body);
        }
      }

      return false;
    }

    /// <summary>Whether a block writes no element an array or a list may share with the one a place names; a struct is not worth the copy.</summary>
    private bool IsUnwritten(IrExpr source, IrBlock block) => !source.Type.Element!.IsStruct
      && (source.Type.IsList ? !this.MayChange(block, source.Type, true, false) : source is IrConstRef || (source is IrLocalRef { Local: var local } && this._units.Contains(local)) || !this.WritesElements(block, source.Type));

    /// <summary>The arrays of code units of the function being written (#4245) that only their variable names: nothing writes their elements.</summary>
    private HashSet<IrLocal> _units = [];

    /// <summary>The variables of a function that hold the code units of a string and are only read element by element.</summary>
    private static HashSet<IrLocal> UnitsOf(IrFunction function) {
      var units = IrTreeStatements(function.Body).OfType<IrDeclare>().Where(declaration => declaration.Initializer is IrIntrinsic { Op: IrIntrinsicOp.StrToCodeUnits }).Select(declaration => declaration.Local).ToHashSet();
      if (units.Count == 0)
        return units;

      var nodes = IrTree.Nodes(function.Body).ToList();
      var read = nodes.Select(node => node switch {
        IrArrayLoad { Array: IrLocalRef array } => array.Local,
        IrArrayLength { Array: IrLocalRef array } => array.Local,
        _ => null
      }).OfType<IrLocal>().CountBy(local => local).ToDictionary();
      units.RemoveWhere(local => nodes.Count(node => node is IrLocalRef reference && reference.Local == local) != read.GetValueOrDefault(local)
        || nodes.Any(node => node is IrBind bind && bind.Local == local) || IrTreeStatements(function.Body).Any(statement => statement is IrAssign assignment && assignment.Local == local));
      return units;
    }

    private bool WritesElements(IrBlock block, IrType array)
      => IrEffectQuery.Of(this._module).Statements(block.Statements) is var effects && (effects.WritesEverything || effects.Writes.Any(place => place.Kind == IrPlaceKind.Elements && place.Name == array.Element!.ToString()));

    /// <summary>Whether statements give a variable another value, or may through its address.</summary>
    private static bool IsChanged(IEnumerable<GoStmt> statements, string name) {
      bool Names(GoExpr target) => target is GoIdent known && known.Name == name;
      return statements.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).Any(node => node switch {
        GoAssign assignment => assignment.Left.Any(Names),
        GoIncDec step => Names(step.Target),
        GoUnary { Op: "&" } address => Names(address.Operand),
        _ => false
      });
    }

    /// <summary>Whether a tree uses an index only where an <c>int</c> does what the <c>int32</c> did: both hold the same number, from 0 up to the last index.</summary>
    private static bool IsNumberOnly(GoNode node, string index) {
      bool Within(GoExpr value) => IsWithin(value, index);
      bool Exact(GoExpr value) => IsExact(value, index);
      // One literal more may be over the end of int32: an index below 0 there and one behind the end here, which both panic.
      bool Position(GoExpr? value) => value is not null && (Exact(value) || value is GoBinary { Op: "+", Left: var left, Right: var right } && ((Within(left) && right is GoInt) || (left is GoInt && Within(right))));
      bool Fits(GoNode? part) => part is null || IsNumberOnly(part, index);
      return node switch {
        GoIdent name => name.Name != index,
        GoIndex element => Fits(element.Target) && (Position(element.Index) || Fits(element.Index)),
        GoSliceExpr slice => Fits(slice.Target) && new[] { slice.Low, slice.High, slice.Max }.All(bound => Position(bound) || Fits(bound)),
        GoCall { Callee: GoIdent { Name: var callee }, Arguments: [var operand] } when _numbers.Contains(callee) => Exact(operand) || Fits(operand),
        GoBinary { Op: "==" or "!=" or "<" or "<=" or ">" or ">=" } test when Exact(test.Left) && IsUntypedOrInt(test.Right) => Fits(test.Right),
        GoBinary { Op: "==" or "!=" or "<" or "<=" or ">" or ">=" } test when Exact(test.Right) && IsUntypedOrInt(test.Left) => Fits(test.Left),
        _ => GoSyntaxRewriter.Children(node).All(Fits)
      };
    }

    /// <summary>Whether an expression is a number that is not below 0 and no more than an index.</summary>
    private static bool IsWithin(GoExpr value, string index) => value switch {
      GoIdent name => name.Name == index,
      GoBinary { Op: "%" or "/", Right: GoInt { Value.IsZero: false } } part => IsWithin(part.Left, index),
      GoBinary { Op: "&" or ">>", Right: GoInt } part => IsWithin(part.Left, index),
      _ => false
    };

    /// <summary>Whether an expression of an index has the same value as an <c>int</c> and as an <c>int32</c>.</summary>
    private static bool IsExact(GoExpr value, string index) => IsWithin(value, index) || (value is GoBinary { Op: "-", Right: GoInt } less && IsWithin(less.Left, index));

    /// <summary>Whether an <c>int</c> may be compared with an expression: a literal, or a length.</summary>
    private static bool IsUntypedOrInt(GoExpr value) => Literal(value) is not null || value is GoCall { Callee: GoIdent { Name: "len" } };

    /// <summary>The conversions to a number.</summary>
    private static readonly HashSet<string> _numbers = ["int", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64"];

  }

}
