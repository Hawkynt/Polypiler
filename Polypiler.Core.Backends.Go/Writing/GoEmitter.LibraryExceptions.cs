using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Clauses and type tests for a class of the library (#3212). An error made by errors.New and a panic of Go
  // tell no class, so a module that asks for one throws exceptions of the library as values of an error type
  // of their class, and runs the body of a try with plyCatch, which marks the text of a panic as a trap's.
  // The traps are told by that text, which is one for an index outside an array and one outside a list: what
  // the body may run decides which of them it can be.
  // A null array indexed panics with that text too: where the module tells the two apart, what indexes an array
  // that may be null asks for it first (#4527). Where the body leaves two answers, an index of a list is tested by a
  // helper that panics with a text of its own in the whole module (#4753).
  private sealed partial class Writer {

    /// <summary>The class of an index outside a list, which Go gives the text of one outside an array.</summary>
    private static readonly IrClassType _ofLists = IrExceptionClass.ArgumentOutOfRangeException;

    /// <summary>What the texts of an index outside an array, a string or a list begin with.</summary>
    private static readonly string[] _indexTexts = ["index out of range", "slice bounds out of range"];

    /// <summary>What the texts of the traps of a class begin with, without the <c>runtime error: </c> of Go's own (<c>runtime/error.go</c>, <c>runtime/panic.go</c>, <c>math/big</c>).</summary>
    private static readonly (IrClassType Class, string[] Texts)[] _trapTexts = [
      (IrExceptionClass.DivideByZeroException, ["integer divide by zero", "division by zero"]),
      (IrExceptionClass.OverflowException, [GoHelpers.Overflow, "makeslice"]),
      (IrExceptionClass.ArithmeticException, ["invalid operation"]),
      (IrExceptionClass.NullReferenceException, [NullReference, "invalid memory address or nil pointer dereference", "assignment to entry in nil map"]),
      (IrExceptionClass.InvalidCastException, [InvalidCast, "interface conversion"]),
      (IrExceptionClass.InvalidOperationException, [MissingValue, GoHelpers.CollectionModified, GoHelpers.FileClosed, GoHelpers.StreamEnded]),
      (IrExceptionClass.KeyNotFoundException, ["key not found"]),
      (IrExceptionClass.ArgumentException, ["duplicate key", GoHelpers.UnknownName]),
      (IrExceptionClass.FormatException, [GoHelpers.InvalidFormat]),
      (IrExceptionClass.ArgumentOutOfRangeException, [GoHelpers.ArgumentOutOfRange]),
      (IrExceptionClass.NotSupportedException, [GoHelpers.UnsupportedOperation])
    ];

    /// <summary>Whether the module asks whether an exception is of a class of the library.</summary>
    private bool _asksForClasses;

    /// <summary>Whether it asks for a class a null reference is of and an index outside an array is not, or the other way round: an array that may be <c>null</c> is asked for it before it is indexed.</summary>
    private bool _tellsNulls;

    /// <summary>Whether it asks for a class where an index may be outside an array or outside a list, and only one of the two is of the class: an index of a list is tested by <c>plyAt</c> (#4753).</summary>
    private bool _tellsLists;

    /// <summary>Whether the module can tell the traps of Go apart: it asks for a class of the library.</summary>
    public bool AsksForClasses => this._asksForClasses;

    /// <summary>The texts of the traps of reading a number and an enum from a text (#3734, #3735) and of a map in the order of the JVM (#4578) and of a file (#4583), where the module has none of them: no panic has them.</summary>
    private readonly HashSet<string> _unraised = [GoHelpers.InvalidFormat, GoHelpers.UnknownName, GoHelpers.CollectionModified, GoHelpers.UnsupportedOperation, GoHelpers.FileClosed, GoHelpers.StreamEnded];

    /// <summary>The classes of the library the module makes objects of.</summary>
    private readonly HashSet<IrClassType> _madeErrors = new(ReferenceEqualityComparer.Instance);

    /// <summary>The functions that test an error for a class, by the class and whether an index out of range is of it.</summary>
    private readonly Dictionary<(IrClassType Class, bool WithIndexes), string> _classTests = [];

    /// <summary>What an index out of range may be of anywhere in the module, once it was asked.</summary>
    private HashSet<IrClassType>? _indexesOfModule;

    /// <summary>The indexes a test keeps inside, by the function.</summary>
    private readonly Dictionary<string, GoTestedIndexes> _testedIndexes = new(System.StringComparer.Ordinal);

    /// <summary>What an index out of range may be of in the body of the <c>try</c> that caught the exception a variable holds.</summary>
    private readonly Dictionary<IrLocal, HashSet<IrClassType>> _indexesOfCaught = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a class is one of the library an error can be tested for: not <c>Exception</c>, which every one is.</summary>
    private static bool IsAskedFor(IrClassType? type)
      => type is not null && IsLibraryException(type) && !ReferenceEquals(type, IrExceptionClass.Exception);

    /// <summary>The class of the library a type test, <c>as</c> or cast of an exception of the library asks for; <see langword="null"/> for any other expression, and where every such exception is of the class.</summary>
    private static IrClassType? AskedFor(IrExpr expression) {
      var (value, type) = expression switch {
        IrTypeTest test => (test.Value, test.Target),
        IrAsCast converted => (converted.Value, converted.Type),
        IrCast cast => (cast.Value, cast.Type),
        _ => default
      };
      return value is not null && IsError(value.Type) && IsAskedFor(type?.ClassType) && !value.Type.ClassType!.DerivesFrom(type!.ClassType!) ? type.ClassType : null;
    }

    /// <summary>The statements of a block, those of the lambdas in it among them.</summary>
    private static IEnumerable<IrStmt> StatementsWithLambdas(IrBlock body)
      => IrTreeStatements(body).Concat(IrTree.Nodes(body).OfType<IrLambda>().SelectMany(lambda => IrTreeStatements(lambda.Body)));

    /// <summary>
    /// Finds out whether an index outside a list has to be told from one outside an array (#4753): somewhere the module
    /// asks for a class that only some of the classes are of which an index out of range may be there, the one of a list among them.
    /// </summary>
    private void FindListIndexes(IrModule module) {
      if (!this._asksForClasses)
        return;

      bool IsOpen(IrClassType? asked, HashSet<IrClassType> indexes)
        => IsAskedFor(asked) && indexes.Contains(_ofLists) && indexes.Select(raised => raised.DerivesFrom(asked!)).Distinct().Count() > 1;

      foreach (var function in module.Functions) {
        this._function = function.Name;
        foreach (var attempt in StatementsWithLambdas(function.Body).OfType<IrTry>()) {
          var indexes = this.IndexesOf(attempt.Body);
          this.HoldIndexes(attempt, indexes);
          this._tellsLists |= attempt.Catches.Any(clause => IsOpen(clause.Class, indexes));
        }

        this._tellsLists |= IrTree.Nodes(function.Body).Any(node => AskedFor(node) is { } asked && IsOpen(asked, this.IndexesAskedOf(IrTree.Operands(node)[0])));
      }

      // What they may be was asked before the lists were told.
      this._indexesOfModule = null;
      this._indexesOfCaught.Clear();
    }

    /// <summary>Keeps what an index out of range may be of for the variables of the clauses that nothing assigns.</summary>
    private void HoldIndexes(IrTry attempt, HashSet<IrClassType> indexes) {
      foreach (var clause in attempt.Catches)
        if (clause.Local is { } local && !Reassigns(clause.Body, local))
          this._indexesOfCaught[local] = indexes;
    }

    /// <summary>What an index out of range may be of in an exception that is asked for its class: of the whole module for one no clause of the function holds.</summary>
    private HashSet<IrClassType> IndexesAskedOf(IrExpr value)
      => value is IrLocalRef { Local: var held } && this._indexesOfCaught.TryGetValue(held, out var indexes)
        ? indexes
        : this._indexesOfModule ??= this.IndexesOf(this._module.Functions.Select(function => (function.Name, function.Body)));

    /// <summary>Whether an operation on an element of a list goes through <c>plyAt</c>: the module tells the lists, and no test in front keeps the index inside.</summary>
    private bool IsTold(IrCollection operation) => this._tellsLists && !this.TestedIn(this._function).IsInside(operation);

    /// <summary>The indexes of a function a test in front keeps inside.</summary>
    private GoTestedIndexes TestedIn(string function) {
      if (!this._testedIndexes.TryGetValue(function, out var tested))
        this._testedIndexes[function] = tested = new(this._byName.TryGetValue(function, out var whole) ? whole.Body : new IrBlock([]));

      return tested;
    }

    /// <summary>Finds out whether the module asks for a class of the library, which it makes objects of and whether it reads numbers or enums.</summary>
    private void FindLibraryClasses(IrModule module) {
      foreach (var function in module.Functions) {
        foreach (var asked in StatementsWithLambdas(function.Body).OfType<IrTry>().SelectMany(attempt => attempt.Catches).Select(clause => clause.Class).Concat(IrTree.Nodes(function.Body).Select(AskedFor)).OfType<IrClassType>().Where(IsAskedFor)) {
          this._asksForClasses = true;
          this._tellsNulls |= GoPointers.Tells(asked);
        }

        foreach (var node in IrTree.Nodes(function.Body)) {
          this.FindFiles(node);
          if (node is IrNew created && IsError(created.Type))
            this._madeErrors.Add(created.Type.ClassType!);

          if (node is IrIntrinsic { Op: IrIntrinsicOp.ParseDotNet or IrIntrinsicOp.EnumParse } parse)
            this._unraised.Remove(parse.Op == IrIntrinsicOp.EnumParse ? GoHelpers.UnknownName : GoHelpers.InvalidFormat);
        }
      }
    }

    /// <summary>
    /// An exception of the library the program makes, as <c>panic</c> takes it: its text, a value of the error type of
    /// its class where the module asks for classes, or an <c>IoError</c> with its kind where one has a kind (#4583).
    /// </summary>
    private GoExpr ErrorOfClass(IrNew created) {
      var type = created.Type.ClassType!;
      var (message, inner) = this.MessageAndInner(type, created.Arguments);
      if (this.IsFileError(type))
        return inner is null ? this.FileErrorOf(message, ReferenceEquals(created.Constructor, IrExceptionClass.IoErrorOfKind) ? created.Arguments[1] : null) : this.Inexpressible("the inner exception of an IoError");

      var error = this._asksForClasses ? new GoCall(this.Helper(GoHelpers.ErrorType(type)), [message]) : message;
      return inner is null ? error : this.Caused(this._asksForClasses ? error : Call(Member("errors", "New"), message), inner);
    }

    /// <summary>Whether an exception of a class is a <c>plyFileError</c>.</summary>
    private bool IsFileError(IrClassType type) => this._tellsIoErrors && ReferenceEquals(type, IrExceptionClass.IoError);

    /// <summary>The helper that runs the body of a <c>try</c>.</summary>
    private GoIdent TryHelper() {
      if (!this._asksForClasses)
        return this.Helper(GoHelpers.Try);

      this.Helper(GoHelpers.Trap);
      return this.Helper(GoHelpers.Catch);
    }

    /// <summary>
    /// The test of an error for a class of the library, <c>plyIsFormatException(err)</c>. An index out of range is of
    /// the class or is not: where it could be both, the lists are told from the arrays (<see cref="FindListIndexes"/>).
    /// </summary>
    /// <param name="type">The class.</param>
    /// <param name="error">The error.</param>
    /// <param name="indexes">What an index out of range may be of where the error comes from.</param>
    private GoCall IsOfClass(IrClassType type, GoExpr error, IReadOnlyCollection<IrClassType> indexes)
      => new(Name(this.ClassTest(type, indexes.Any(raised => raised.DerivesFrom(type)))), [error]) { Type = IrType.Bool };

    /// <summary>The function that tests an error for a class: a type switch over the error types of the class, of those derived from it and of the module's, then the texts of the traps.</summary>
    private string ClassTest(IrClassType type, bool withIndexes) {
      if (this._classTests.TryGetValue((type, withIndexes), out var name))
        return name;

      name = this.TakeHelper("plyIs" + type.Name);
      this._classTests[(type, withIndexes)] = name;
      List<GoExpr> types = [
        .. IrExceptionClass.All.Where(known => this._madeErrors.Contains(known) && known.DerivesFrom(type) && !this.IsFileError(known)).Select(known => this.Helper(GoHelpers.ErrorType(known))),
        .. this.IsFileError(type) ? [new GoStar(this.Helper(GoHelpers.FileError))] : (IEnumerable<GoExpr>)[],
        .. this._classes.Where(known => !known.IsAbstract && known.DerivesFrom(type)).Select(known => new GoStar(Name(this._types[known])))
      ];
      string[] texts = [.. _trapTexts.Where(trap => trap.Class.DerivesFrom(type)).SelectMany(trap => trap.Texts).Where(text => !this._unraised.Contains(text)), .. withIndexes ? _indexTexts : []];
      var error = Name("err");
      var body = new List<GoStmt>();
      // An exception with an inner one is of the class of the error in it.
      if (this._causes) {
        var (caused, ok) = (Name("e"), Name("ok"));
        body.Add(new GoIf(new GoAssign([caused, ok], ":=", [new GoTypeAssert(error, new GoStar(this.Helper(GoHelpers.CausedError)))]), ok, new GoBlock([new GoAssign([error], "=", [new GoSelector(caused, "error")])]), null));
      }

      if (types.Count > 0)
        body.Add(new GoSwitch(null, new GoTypeAssert(error, Name("type")), [new GoCaseClause(types, [new GoReturn([Name("true")])])]));

      if (texts.Length > 0)
        this.Helper(GoHelpers.Trap);

      body.Add(new GoReturn([texts.Length == 0 ? Name("false") : Call(this.Helper(GoHelpers.IsTrap), error, new GoComposite(new GoArrayType(null, Name("string")), [.. texts.Select(text => new GoString(text))]))]));
      this._generated.Add(new GoFuncDecl(name, new GoFuncType([new GoField([error.Name], Name("error"))], [new GoField([], Name("bool"))]), new GoBlock(body)) { IsHelper = true });
      return name;
    }

    /// <summary>A type test, <c>as</c> or cast of an exception of the library to a class of it.</summary>
    private GoExpr AskForClass(IrExpr expression, IrClassType type) {
      var value = IrTree.Operands(expression)[0];
      var written = this.Expression(value);
      var test = this.IsOfClass(type, Name("o"), this.IndexesAskedOf(value));
      var tests = ((GoIdent)test.Callee).Name;

      // One function for each test: two bodies may give two for one class.
      GoExpr Converted(string prefix, params GoStmt[] otherwise) => this.ReferenceHelper(prefix + tests["plyIs".Length..], IrExceptionClass.Exception, type, o => [
        new GoIf(null, prefix == "plyTo" ? new GoBinary(new GoBinary(o, "==", Name("nil")), "||", test) : test, new GoBlock([new GoReturn([o])]), null),
        .. otherwise
      ], written);
      return expression switch {
        IrTypeTest => test with { Arguments = [written] },
        IrAsCast => Converted("plyAs", new GoReturn([Name("nil")])),
        _ => Converted("plyTo", new GoExprStmt(Call(Name("panic"), new GoString(InvalidCast))))
      };
    }

    /// <summary>The classes of which an index out of range may be in the body of a <c>try</c> and what it runs: of the whole module where that is not plain to see.</summary>
    private HashSet<IrClassType> IndexesOf(IrBlock body) {
      if (ThrowsAgain(body))
        return this.IndexesOf(this._module.Functions.Select(function => (function.Name, function.Body)));

      var ran = new List<(string Function, IrBlock Body)> { (this._function, body) };
      var seen = new HashSet<string>(System.StringComparer.Ordinal);
      for (var index = 0; index < ran.Count; ++index) {
        // A function value may be any, and an exception held as a value may have been thrown anywhere.
        if (IrTree.Nodes(ran[index].Body).Any(node => node is IrInvoke or IrMethodCall { Kind: IrMethodCallKind.Interface } || (node is IrThrowExpression thrown && IsHeld(thrown.Exception)))
            || StatementsWithLambdas(ran[index].Body).Any(statement => statement is IrThrow thrown && IsHeld(thrown.Exception)))
          return this.IndexesOf(this._module.Functions.Select(function => (function.Name, function.Body)));

        ran.AddRange(IrTree.Nodes(ran[index].Body).SelectMany(this.Reached).Where(seen.Add).Where(this._byName.ContainsKey).Select(name => (name, this._byName[name].Body)));
      }

      return this.IndexesOf(ran);
    }

    /// <summary>Whether a statement throws again what a clause around it caught.</summary>
    private static bool ThrowsAgain(IrStmt statement) => statement switch {
      IrRethrow => true,
      IrBlock block => block.Statements.Any(ThrowsAgain),
      IrTry attempt => ThrowsAgain(attempt.Body) || (attempt.Finally is { } final && ThrowsAgain(final)),
      _ => IrTree.Blocks(statement).Any(ThrowsAgain)
    };

    /// <summary>Whether an exception that is thrown is one of the library that was not made there.</summary>
    private static bool IsHeld(IrExpr thrown) => thrown is IrCast cast ? IsHeld(cast.Value) : thrown is not IrNew && IsError(thrown.Type);

    private HashSet<IrClassType> IndexesOf(IEnumerable<(string Function, IrBlock Body)> bodies) {
      var classes = new HashSet<IrClassType>(ReferenceEqualityComparer.Instance);
      foreach (var (function, body) in bodies) {
        var tested = this.TestedIn(function);

        // A null array is none: whatever takes one asks it for null where the module tells the two (IsMissing, Measured).
        if (StatementsWithLambdas(body).OfType<IrStore>().Any(store => !tested.IsInside(store)))
          classes.Add(IrExceptionClass.IndexOutOfRangeException);

        foreach (var node in IrTree.Nodes(body).Where(node => !tested.IsInside(node)))
          switch (node) {
            case IrArrayLoad or IrIntrinsic { Op: IrIntrinsicOp.XmlChild or IrIntrinsicOp.XmlAttributeName or IrIntrinsicOp.XmlAttributeValue }:
              classes.Add(IrExceptionClass.IndexOutOfRangeException);
              break;
            case IrIntrinsic { Op: not (IrIntrinsicOp.StrConcat or IrIntrinsicOp.StrLength or IrIntrinsicOp.StrEquals or IrIntrinsicOp.ViewOf or IrIntrinsicOp.ViewLength or IrIntrinsicOp.ParseDotNet or IrIntrinsicOp.EnumParse) } operation:
              if (operation.Arguments.Any(argument => argument.Type.IsArray || argument.Type.IsString || argument.Type.IsView))
                classes.Add(IrExceptionClass.IndexOutOfRangeException);

              // A word of a list (GoWordCalls).
              if (!this._tellsLists && operation.Arguments.Any(argument => argument.Type.IsList))
                classes.Add(_ofLists);

              break;
            case IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListSet or IrCollectionOp.ListInsert or IrCollectionOp.ListRemoveAt } when !this._tellsLists:
              classes.Add(_ofLists);
              break;
          }
      }

      return classes;
    }

  }

}
