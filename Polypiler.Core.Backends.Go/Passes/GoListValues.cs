using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The lists the functions of a package hand each other are slices (#4142): <c>func permute(l []uint8) []uint8</c> where
/// a list is <c>*[]uint8</c>, a pointer whose slice the heap has to hold. The pointer is there for the length: every holder
/// of a list sees it grow. Where nobody can grow it while somebody else has it, the slice tells the same.
/// </summary>
/// <remarks>
/// Three places change. A parameter that is only read through, or has elements written, of a function that makes no list
/// longer or shorter; a result that is always a list nobody else has; and a variable that holds nothing but such lists.
/// Exported functions, methods of interfaces and functions somebody names keep their signature.
/// </remarks>
public static partial class GoListValues {

  /// <summary>A package whose functions hand each other slices.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <param name="isOrdered">Whether the program can tell two traps apart; an absent list traps where it is passed then, and not where it is read, so nothing changes.</param>
  /// <param name="hasNew">Whether the profile has <c>new(x)</c>, a pointer to a value: what still needs the list makes it of the slice then.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree, bool isOrdered, bool hasNew) {
    ArgumentNullException.ThrowIfNull(tree);
    if (isOrdered || !tree.Declarations.OfType<GoFuncDecl>().Any(function => function.Signature.Parameters.Concat(function.Signature.Results).Any(field => IsList(field.FieldType))))
      return tree;

    var package = new Package(tree, hasNew);
    package.Settle();
    return package.Functions.Any(function => function.IsChanged)
      ? tree with { Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl own ? package.Written(own) : declaration)] }
      : tree;
  }

  private static bool IsList(GoExpr type) => type is GoStar { Operand: GoArrayType { Length: null } };

  /// <summary>What a variable is given: a new list, the result of a function, or what another variable holds.</summary>
  private sealed record Given(Function? From, Place? Named, bool IsNew) {

    /// <summary>The call whose result it is.</summary>
    public GoCall? Call { get; init; }

  }

  /// <summary>A variable or a parameter of a function, and what its body does with it.</summary>
  private sealed class Place(bool isParameter) {

    public bool IsParameter => isParameter;

    /// <summary>Whether something is done with it a slice has no form for.</summary>
    public bool IsFixed { get; set; }

    /// <summary>Whether something makes its list longer or shorter.</summary>
    public bool IsResized { get; set; }

    /// <summary>Whether somebody may have its list behind the statement: a field, an element, a function that keeps it.</summary>
    public bool IsShared { get; set; }

    public bool IsReturned { get; set; }

    public List<Given> Given { get; } = [];

    /// <summary>The variables given what it holds.</summary>
    public List<Place> Copies { get; } = [];

    /// <summary>The parameters it is passed to.</summary>
    public List<(Function To, int Parameter)> Passed { get; } = [];

    /// <summary>Whether it is a slice now.</summary>
    public bool IsSlice { get; set; }

  }

  /// <summary>Where the result of a function goes; nothing named is somewhere that needs the pointer.</summary>
  private sealed record Taker(bool IsRead = false, Function? Passed = null, int Parameter = 0, Place? Variable = null, Function? Returned = null);

  /// <summary>A call of a function, and what is known of the caller.</summary>
  private sealed record Site(Body Caller, GoCall Call);

  /// <summary>A function of the package.</summary>
  private sealed class Function(GoFuncDecl declaration, bool isKnown) {

    public GoFuncDecl Declaration => declaration;

    /// <summary>Whether its name names nothing else in the package, so that a call of the name is one of it.</summary>
    public bool IsKnown => isKnown;

    /// <summary>Whether something but a call names it, or its signature is one others rely on.</summary>
    public bool IsFixed { get; set; } = !isKnown || declaration.IsHelper || declaration.TypeParameters.Count > 0 || char.IsUpper(declaration.Name[0]);

    public Dictionary<string, Place> Places { get; } = new(StringComparer.Ordinal);

    /// <summary>Its parameters in their order; <see langword="null"/> for one that is no list.</summary>
    public List<Place?> Parameters { get; } = [];

    /// <summary>What it returns; <see langword="null"/> for what is no list of its own.</summary>
    public List<Given?> Returned { get; } = [];

    public List<Taker> Takers { get; } = [];

    public List<Site> Sites { get; } = [];

    /// <summary>The calls it makes of functions of the package.</summary>
    public List<(GoCall Call, Function To)> Calls { get; } = [];

    /// <summary>Whether it, or a function it calls, may change the length of a list it neither made nor was passed.</summary>
    public bool Resizes { get; set; }

    /// <summary>Whether a call of it may be seen before it returns: it writes what it did not make, or calls what nobody knows.</summary>
    public bool IsSeen { get; set; }

    /// <summary>Whether a call of it leaves every list as long as it was.</summary>
    public bool IsStill => !this.Resizes && !this.Parameters.Exists(place => place is { IsResized: true });

    /// <summary>Whether its result is a slice now.</summary>
    public bool IsSlice { get; set; }

    public bool IsChanged => this.IsSlice || this.Places.Values.Any(place => place.IsSlice);

  }

  /// <summary>The functions of a package, what they hand each other and the package written so.</summary>
  private sealed class Package {

    private readonly Dictionary<GoFuncDecl, Function> _byDeclaration = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<string, Function> _byName = new(StringComparer.Ordinal);

    private readonly Dictionary<Function, Body> _bodies = [];

    /// <summary>What the package declares: any other name that no function declares is one of Go's own packages or functions.</summary>
    public IReadOnlySet<string> Names { get; }

    private bool HasNew { get; }

    /// <summary>The fields, variables and elements whose address something takes: a list may be the slice there.</summary>
    public IReadOnlySet<string> Addressed { get; }

    public Package(GoFile tree, bool hasNew) {
      var nodes = tree.Declarations.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).ToList();
      this.Addressed = nodes.OfType<GoUnary>().Where(node => node.Op == "&").Select(node => node.Operand).Select(Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
      // Fields, the methods of interfaces and what else a declaration names: a selector or a call may mean those.
      var others = nodes.SelectMany(node => node switch {
        GoStructType structure => structure.Fields.SelectMany(field => field.Names),
        GoInterfaceType type => type.Methods.SelectMany(method => method.Names),
        _ => []
      }).Concat(tree.Declarations.SelectMany(declaration => declaration switch {
        GoVarDecl variable => variable.Spec.Names,
        GoConstDecl constant => constant.Spec.Names,
        GoTypeDecl type => [type.Name],
        _ => (IEnumerable<string>)[]
      })).ToHashSet(StringComparer.Ordinal);
      var functions = tree.Declarations.OfType<GoFuncDecl>().ToList();
      this.HasNew = hasNew && !others.Contains("new") && !functions.Exists(function => function.Name == "new");
      this.Names = others.Concat(functions.Select(function => function.Name)).ToHashSet(StringComparer.Ordinal);
      var twice = functions.GroupBy(function => function.Name, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
      foreach (var declaration in functions) {
        var function = new Function(declaration, !others.Contains(declaration.Name) && !twice.Contains(declaration.Name));
        this._byDeclaration.Add(declaration, function);
        if (function.IsKnown)
          this._byName.Add(declaration.Name, function);
      }

      foreach (var function in this.Functions)
        this.BodyOf(function).Declare();
      foreach (var function in this.Functions)
        this.BodyOf(function).Read();

      // What the variables of the package are made of calls functions as well: nothing is known of those calls.
      foreach (var name in tree.Declarations.Where(declaration => declaration is not GoFuncDecl).SelectMany(GoSyntaxRewriter.Names))
        if (this.Of(name) is { } named)
          named.IsFixed = true;
    }

    public IEnumerable<Function> Functions => this._byDeclaration.Values;

    /// <summary>The name the address of a place goes by: that of the variable or the field, one name for all elements.</summary>
    public static string? Name(GoExpr place) => place switch {
      GoIdent { Name: var name } => name,
      GoSelector { Name: var name } => name,
      GoIndex => "[]",
      _ => null
    };

    /// <summary>The body of a function, read once.</summary>
    public Body BodyOf(Function function) {
      if (!this._bodies.TryGetValue(function, out var body))
        this._bodies.Add(function, body = new(this, function));
      return body;
    }

    /// <summary>The function a name means wherever it is no variable's.</summary>
    public Function? Of(string name) => this._byName.GetValueOrDefault(name);

    /// <summary>Decides which places are slices: all that may, less those that turn out not to.</summary>
    public void Settle() {
      while (this.Functions.Aggregate(false, (changed, function) => Followed(function, this.BodyOf(function)) || changed))
        ;

      foreach (var function in this.Functions) {
        function.IsSlice = !function.IsFixed && function.Declaration.Signature.Results is [{ Names.Count: 0 } result] && IsList(result.FieldType) && function.Returned.Count > 0;
        foreach (var place in function.Places.Values)
          place.IsSlice = !place.IsFixed && (place.IsParameter
            ? !function.IsFixed && function.IsStill && !place.IsShared && !place.IsReturned && place.Given.Count == 0 && place.Copies.Count == 0
            : place.Given.Count > 0 && !(place.IsShared && place.Given.Count > 1));
      }

      bool isNew;
      do {
        isNew = false;
        foreach (var function in this.Functions) {
          foreach (var (index, place) in function.Parameters.Index())
            if (place is { IsSlice: true } && !(place.Passed.TrueForAll(IsPassedOn) && function.Sites.TrueForAll(site => site.Caller.MayPass(site.Call, function, index))))
              (place.IsSlice, isNew) = (false, true);

          foreach (var place in function.Places.Values)
            if (place is { IsParameter: false, IsSlice: true } && !IsVariable(place))
              (place.IsSlice, isNew) = (false, true);

          if (function.IsSlice && !(function.Returned.TrueForAll(IsOwn) && (this.HasNew ? function.Takers.Exists(IsTaken) : function.Takers.TrueForAll(IsTaken))))
            (function.IsSlice, isNew) = (false, true);
        }
      } while (isNew);
    }

    /// <summary>Whether what a function does turns out to be done by one it calls.</summary>
    private static bool Followed(Function function, Body body) {
      var before = (function.Resizes, function.IsSeen, function.Places.Values.Sum(Count));
      function.IsSeen |= function.Calls.Exists(made => made.To.IsSeen);
      function.Resizes |= function.Calls.Exists(made => made.To.Resizes || made.To.Parameters.Index().Any(parameter => parameter.Item is { IsResized: true } && !body.IsOwned(made.Call.Arguments.ElementAtOrDefault(parameter.Index), true, 0)))
        || function.Places.Values.Any(place => place is { IsParameter: false, IsResized: true } && !body.IsOwned(place, 0));
      foreach (var place in function.Places.Values)
        foreach (var (to, at) in place.Passed) {
          var parameter = to.Parameters[at]!;
          place.IsShared |= parameter.IsShared || parameter.IsFixed || parameter.IsReturned || parameter.Copies.Count > 0;
          place.IsResized |= parameter.IsResized;
        }

      return before != (function.Resizes, function.IsSeen, function.Places.Values.Sum(Count));

      static int Count(Place place) => (place.IsShared ? 1 : 0) + (place.IsResized ? 1 : 0);
    }

    private static bool IsPassedOn((Function To, int Parameter) passed) => passed.To.Parameters[passed.Parameter] is { IsSlice: true };

    /// <summary>Whether a variable holds nothing but slices nobody else has, or shares one nobody makes longer.</summary>
    private static bool IsVariable(Place place)
      => place.Given.TrueForAll(given => given.IsNew || given.From is { IsSlice: true } || given.Named is { IsSlice: true, IsParameter: false } named && IsStill(named) && IsStill(place))
        && place.Copies.TrueForAll(copy => copy.IsSlice);

    private static bool IsStill(Place place) => !place.IsResized && !place.IsShared;

    private static bool IsOwn(Given? returned) => returned is { IsNew: true } or { From.IsSlice: true } or { Named: { IsSlice: true, IsParameter: false, IsShared: false } };

    private static bool IsTaken(Taker taker)
      => taker.IsRead || taker.Variable is { IsSlice: true } || taker.Returned is { IsSlice: true } || taker.Passed is { } passed && passed.Parameters[taker.Parameter] is { IsSlice: true };

    /// <summary>A function as it is written now.</summary>
    public GoFuncDecl Written(GoFuncDecl declaration) {
      var function = this._byDeclaration[declaration];
      if (declaration.IsHelper)
        return declaration;

      var body = new Rewriting(this, function).Block(declaration.Body);
      if (!function.IsSlice && !function.Parameters.Exists(place => place is { IsSlice: true }))
        return ReferenceEquals(body, declaration.Body) ? declaration : declaration with { Body = body };

      var signature = declaration.Signature;
      return declaration with {
        Body = body,
        Signature = signature with {
          Parameters = Parameters(signature.Parameters, function),
          Results = function.IsSlice ? [new GoField([], Slice(signature.Results[0].FieldType))] : signature.Results
        }
      };
    }

    /// <summary>The parameters, those that are slices now with their type; neighbours of one type stand in one field.</summary>
    private static List<GoField> Parameters(IReadOnlyList<GoField> fields, Function function) {
      var output = new List<GoField>();
      foreach (var field in fields)
        foreach (var name in field.Names.DefaultIfEmpty()) {
          var type = name is not null && IsList(field.FieldType) && function.Places.GetValueOrDefault(name) is { IsParameter: true, IsSlice: true } ? Slice(field.FieldType) : field.FieldType;
          if (name is not null && output is [.., var last] && last.Names.Count > 0 && GoSyntaxRewriter.Shape(last.FieldType) == GoSyntaxRewriter.Shape(type))
            output[^1] = last with { Names = [.. last.Names, name] };
          else
            output.Add(field with { Names = name is null ? [] : [name], FieldType = type });
        }

      return output;
    }

  }

  private static GoExpr Slice(GoExpr list) => ((GoStar)list).Operand;

}
