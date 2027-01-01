using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The small arrays the functions of a package hand each other are values (#4100): <c>func mix(s []uint32) [4]uint32</c>
/// and <c>state = mix(state[:])</c>, where a slice would ask the heap for each result. An exported function keeps its
/// signature and calls the one of values.
/// </summary>
/// <remarks>
/// An array of Go is copied where a slice names the same elements, so a variable is one only where nothing can tell: no
/// second name that lives on beside a write, no address, no closure, and no function that keeps what it is passed.
/// </remarks>
public static partial class GoArrayValues {

  /// <summary>The most bytes an array that is copied from function to function may have.</summary>
  private const int MostBytes = 1024;

  /// <summary>The types of elements and their bytes.</summary>
  private static readonly Dictionary<string, int> _sizes = new(StringComparer.Ordinal) {
    ["bool"] = 1, ["uint8"] = 1, ["int8"] = 1, ["uint16"] = 2, ["int16"] = 2, ["uint32"] = 4, ["int32"] = 4, ["float32"] = 4, ["uint64"] = 8, ["int64"] = 8, ["float64"] = 8
  };

  /// <summary>A package whose functions hand each other small arrays as values.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    var package = new Package(tree);
    package.Settle();
    return package.Functions.Any(function => function.Places.Values.Any(place => place.IsValue)) || package.Functions.Any(function => function.IsValue)
      ? tree with { Declarations = [.. tree.Declarations.SelectMany(package.Written)] }
      : tree;
  }

  /// <summary>What a place is given or a function returns: a new array, the result of a function or what another variable holds.</summary>
  private sealed record Value(int Length, string? Element, Function? From = null, Place? Named = null);

  /// <summary>A variable given what another one holds: from there on both name one slice.</summary>
  private sealed record Copy(Place To, int At, int Loop);

  /// <summary>A variable or a parameter of a function, and what its body does with it.</summary>
  private sealed class Place(bool isParameter) {

    public bool IsParameter => isParameter;

    /// <summary>Whether a slice of it may live on, or something is done with it an array has no form for.</summary>
    public bool IsKept { get; set; }

    public bool IsWritten { get; set; }

    /// <summary>Whether a loop takes its elements: of an array it takes those it had in front of the loop.</summary>
    public bool IsWalked { get; set; }

    /// <summary>Whether the function returns it.</summary>
    public bool IsReturned { get; set; }

    /// <summary>The length its constant indexes and bounds need.</summary>
    public int Needed { get; set; }

    public int LastUse { get; set; }

    /// <summary>The loop its declaration stands in.</summary>
    public int Loop { get; set; }

    public List<Value?> Given { get; } = [];

    public List<Copy> Copies { get; } = [];

    /// <summary>The parameters it is passed to.</summary>
    public List<(Function To, int Parameter)> Passed { get; } = [];

    public bool IsValue { get; set; }

    public int Length { get; set; }

    public string? Element { get; set; }

  }

  /// <summary>A function of the package.</summary>
  private sealed class Function(GoFuncDecl declaration, bool isKnown) {

    public GoFuncDecl Declaration => declaration;

    /// <summary>Whether its name names nothing else in the package, so that a call of the name is one of it.</summary>
    public bool IsKnown => isKnown;

    public Dictionary<string, Place> Places { get; } = new(StringComparer.Ordinal);

    /// <summary>Its parameters in their order; <see langword="null"/> for one without a slice.</summary>
    public List<Place?> Parameters { get; } = [];

    public List<Value?> Returned { get; } = [];

    /// <summary>Whether something calls or names it that needs a slice.</summary>
    public bool IsNeeded { get; set; }

    /// <summary>Whether an element of its result is assigned, or has its address taken, where it is called: Go does neither with an array that is no variable (#4690).</summary>
    public bool IsAssigned { get; set; }

    /// <summary>The length the elements need that are read of its result where it is called; 0 for none.</summary>
    public int Needed { get; set; }

    public bool IsValue { get; set; }

    public int Length { get; set; }

    public string? Element { get; set; }

    /// <summary>The name of the function that gives the array.</summary>
    public string Name { get; set; } = declaration.Name;

  }

  /// <summary>The functions of a package, what they hand each other and the package written so.</summary>
  private sealed class Package {

    private readonly Dictionary<GoDecl, Function> _byDeclaration = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<string, Function> _byName = new(StringComparer.Ordinal);

    private readonly HashSet<string> _names;

    /// <summary>The constants of the package: an index of them is checked by the compiler.</summary>
    public IReadOnlySet<string> Constants { get; }

    public Package(GoFile tree) {
      var nodes = tree.Declarations.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).ToList();
      this.Constants = tree.Declarations.OfType<GoConstDecl>().SelectMany(constant => constant.Spec.Names).ToHashSet(StringComparer.Ordinal);
      var functions = tree.Declarations.OfType<GoFuncDecl>().ToList();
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
      var twice = functions.GroupBy(function => function.Name, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
      foreach (var declaration in functions) {
        var function = new Function(declaration, !others.Contains(declaration.Name) && !twice.Contains(declaration.Name));
        this._byDeclaration.Add(declaration, function);
        if (function.IsKnown)
          this._byName.Add(declaration.Name, function);
      }

      this._names = [.. others, .. functions.Select(function => function.Name), .. nodes.SelectMany(node => GoSyntaxRewriter.Declared(node, false)),
        .. nodes.OfType<GoIdent>().Select(name => name.Name), .. nodes.OfType<GoSelector>().Select(selector => selector.Name)];
      foreach (var function in this.Functions)
        new Body(this, function).Read();

      // A function a table or a variable of the package names is called through it.
      foreach (var node in tree.Declarations.Where(declaration => declaration is not GoFuncDecl).SelectMany(GoSyntaxRewriter.DescendantsAndSelf))
        if (node is GoIdent { Name: var name } && this.Of(name) is { } named)
          named.IsNeeded = true;
    }

    public IEnumerable<Function> Functions => this._byDeclaration.Values;

    /// <summary>The function a name means wherever it is no variable's.</summary>
    public Function? Of(string name) => this._byName.GetValueOrDefault(name);

    /// <summary>Decides which variables and which functions hold arrays: all that may, less those that turn out not to.</summary>
    public void Settle() {
      foreach (var function in this.Functions)
        foreach (var place in function.Places.Values.Where(place => place.IsParameter))
          place.IsKept |= place.Given.Count > 0 || place.IsReturned || place.Copies.Count > 0;

      var places = this.Functions.SelectMany(function => function.Places.Values).ToList();
      while (places.Aggregate(false, (changed, place) => PassedOn(place) || changed))
        ;

      var variables = places.Where(place => !place.IsParameter).ToList();
      foreach (var place in variables)
        place.IsValue = !place.IsKept && place.Given.Count > 0 && !(place.IsWalked && place.IsWritten);

      foreach (var function in this.Functions)
        function.IsValue = function is { IsKnown: true, IsAssigned: false, Declaration: { IsHelper: false, TypeParameters.Count: 0, Signature.Results: [{ Names.Count: 0, FieldType: GoArrayType { Length: null } }] }, Returned.Count: > 0 };

      while (this.Measured(variables) || this.Dropped(variables))
        ;

      // Where an array does not do, the call is one of the function that gives the slice.
      var slices = places.Where(place => !place.IsValue).SelectMany(place => place.Given).Concat(this.Functions.Where(function => !function.IsValue).SelectMany(function => function.Returned));
      foreach (var from in slices.Select(value => value?.From).OfType<Function>())
        from.IsNeeded = true;

      foreach (var function in this.Functions.Where(function => function.IsValue && (function.IsNeeded || IsExported(function.Declaration.Name)))) {
        var name = function.Declaration.Name;
        function.Name = GoNaming.Free(IsExported(name) ? GoNaming.Local(name) : name + "Array", this._names.Contains);
        this._names.Add(function.Name);
      }
    }

    /// <summary>Whether a place turns out to be kept or written by a function it is passed to.</summary>
    private static bool PassedOn(Place place) {
      var (isKept, isWritten) = (place.IsKept, place.IsWritten);
      foreach (var (to, at) in place.Passed) {
        var parameter = at < to.Parameters.Count ? to.Parameters[at] : null;
        place.IsKept |= parameter is not { IsKept: false };
        place.IsWritten |= parameter is { IsWritten: true };
      }

      return place.IsKept != isKept || place.IsWritten != isWritten;
    }

    /// <summary>Gives every place and function the length of what it is given; one that is given two lengths holds no array.</summary>
    private bool Measured(IReadOnlyList<Place> variables) {
      var changed = false;
      foreach (var place in variables.Where(place => place.IsValue))
        if (Common(place.Given, place.Length, place.Element) is not { } common)
          (place.IsValue, changed) = (false, true);
        else if (common != (place.Length, place.Element))
          ((place.Length, place.Element), changed) = (common, true);

      foreach (var function in this.Functions.Where(function => function.IsValue))
        if (Common(function.Returned, function.Length, function.Element) is not { } common)
          (function.IsValue, changed) = (false, true);
        else if (common != (function.Length, function.Element))
          ((function.Length, function.Element), changed) = (common, true);

      return changed;
    }

    /// <summary>The length and the element values share as far as they are known yet; <see langword="null"/> where they differ or one is no array.</summary>
    private static (int Length, string? Element)? Common(IEnumerable<Value?> values, int length, string? element) {
      foreach (var value in values) {
        if (value is null or { From.IsValue: false } or { Named.IsValue: false })
          return null;

        var (own, type) = value switch {
          { From: { } from } => (from.Length, from.Element),
          { Named: { } named } => (named.Length, named.Element),
          _ => (value.Length, value.Element)
        };
        if (own == 0)
          continue;

        if (length != 0 && (length != own || element != type))
          return null;

        (length, element) = (own, type);
      }

      return (length, element);
    }

    /// <summary>Drops the places and the functions that hold no array, or gain nothing by one.</summary>
    private bool Dropped(IReadOnlyList<Place> variables) {
      var changed = false;
      var gaining = this.Functions.Where(function => function.IsValue).SelectMany(function => function.Returned).Select(value => value!.Named).ToHashSet();
      var consumed = this.Functions.Where(function => function.Needed > 0).ToHashSet();
      foreach (var place in variables.Where(place => place.IsValue)) {
        var gains = place.Copies.Count > 0 || gaining.Contains(place) || place.Given.Any(value => value is { From: not null } or { Named: not null });
        if (!gains || place.Needed > place.Length && place.Length > 0 || place.Copies.Any(copy => !IsFree(place, copy)))
          (place.IsValue, changed) = (false, true);
      }

      foreach (var place in variables.Where(place => place.IsValue))
        consumed.UnionWith(place.Given.Select(value => value!.From).OfType<Function>());

      foreach (var function in this.Functions.Where(function => function.IsValue))
        consumed.UnionWith(function.Returned.Select(value => value!.From).OfType<Function>().Where(from => from != function));

      foreach (var function in this.Functions.Where(function => function.IsValue && (!consumed.Contains(function) || function.Length > 0 && function.Needed > function.Length)))
        (function.IsValue, changed) = (false, true);

      // What only names itself never gets a length.
      if (!changed) {
        foreach (var place in variables.Where(place => place is { IsValue: true, Length: 0 }))
          (place.IsValue, changed) = (false, true);

        foreach (var function in this.Functions.Where(function => function is { IsValue: true, Length: 0 }))
          (function.IsValue, changed) = (false, true);
      }

      return changed;
    }

    /// <summary>Whether two names of one slice are as good as two arrays: neither writes, or the first is not used any more.</summary>
    private static bool IsFree(Place from, Copy copy)
      => copy.To.IsValue && (!from.IsWritten && !copy.To.IsWritten || from.LastUse <= copy.At && from.Loop == copy.Loop);

    /// <summary>A declaration as it is written now; an exported function is followed by the one that gives the array.</summary>
    public IEnumerable<GoDecl> Written(GoDecl declaration) {
      if (declaration is not GoFuncDecl written || !this._byDeclaration.TryGetValue(declaration, out var function)) {
        yield return declaration;
        yield break;
      }

      var body = new Rewriting(this, function).Block(written.Body);
      if (!function.IsValue) {
        yield return written with { Body = body };
        yield break;
      }

      var values = written with {
        Name = function.Name,
        Body = body,
        Signature = written.Signature with { Results = [new GoField([], ArrayOf(function.Length, function.Element!))] }
      };
      if (function.Name == written.Name) {
        yield return values;
        yield break;
      }

      var parameters = written.Signature.Parameters.SelectMany(field => field.Names).ToList();
      var receiver = written.Receiver is { Names: [var own] } ? own : null;
      var name = GoNaming.Free("out", taken => taken == receiver || parameters.Contains(taken));
      GoExpr callee = receiver is null ? new GoIdent(function.Name) : new GoSelector(new GoIdent(receiver), function.Name);
      yield return written with {
        Body = new([
          new GoAssign([new GoIdent(name)], ":=", [new GoCall(callee, [.. parameters.Select(parameter => new GoIdent(parameter))])]) { GivesType = true },
          new GoReturn([new GoSliceExpr(new GoIdent(name), null, null)])
        ])
      };
      yield return values with { Leading = GoTrivia.Blank };
    }

  }

  private static bool IsExported(string name) => char.IsUpper(name[0]);

  private static GoArrayType ArrayOf(int length, string element) => new(new GoInt(length), new GoIdent(element));

  /// <summary>A new array of a known length: a literal of its elements or a <c>make</c>; <see langword="null"/> for anything else.</summary>
  private static Value? Made(GoExpr expression) => expression switch {
    GoComposite { LiteralType: GoArrayType { Length: null, Element: GoIdent { Name: var element } }, Elements: var elements } when elements.All(value => value is not GoKeyValue) => Room(elements.Count, element),
    GoCall { Callee: GoIdent { Name: "make" }, Arguments: [GoArrayType { Length: null, Element: GoIdent { Name: var element } }, GoInt { Value: var length }] } when length <= MostBytes => Room((int)length, element),
    _ => null
  };

  private static Value? Room(int length, string element) => length > 0 && _sizes.TryGetValue(element, out var size) && length * size <= MostBytes ? new(length, element) : null;

}
