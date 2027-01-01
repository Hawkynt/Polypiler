using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>The form of every container and string of the module (#3206).</summary>
    private CppForms _forms = null!;

    /// <summary>The function whose expressions are being written; empty for the initializer of a global.</summary>
    private string FunctionName => this._currentFunction?.Name ?? "";

    private CppForm? FormOf(IrExpr expression) => this._forms.Of(this.FunctionName, expression);

    /// <summary>The C++ type of a variable of the current function.</summary>
    private string TypeOf(IrLocal local) => this.CppType(local.Type, inHeader: false, this._forms.Of(this.FunctionName, local));

    /// <summary>The C++ type of the value of an expression.</summary>
    private string TypeOf(IrExpr expression) => this.CppType(expression.Type, inHeader: false, this.FormOf(expression));

    /// <summary>The C++ type of the container an expression is, without the pointer that may hold it.</summary>
    private string HeldTypeOf(IrExpr expression) => this.HeldType(expression.Type, inHeader: false, this.FormOf(expression));

    /// <summary>The C++ type of the elements of the container an expression is.</summary>
    private string ElementTypeOf(IrExpr expression) => this.CppType(expression.Type.Element!, inHeader: false, this.FormOf(expression)?.Element);

    /// <summary>
    /// Whether an optional holds a list, an array, a map or a set: a value in C++, which the optional holds
    /// as the <c>std::shared_ptr</c> its container has, so that some never copies it (#1756). A string and a
    /// function value cannot be changed and an object is a <c>std::shared_ptr</c> already: their optional
    /// stays a <c>std::optional</c>.
    /// </summary>
    private static bool HoldsContainer(IrType type) => type.Underlying is { } held && CppForm.IsContainer(held);

    /// <summary>Whether an expression makes a new container, which C++ gives by value.</summary>
    private static bool IsNew(IrExpr expression) => CppForm.IsContainer(expression.Type) && expression switch {
      IrNewArray or IrIntrinsic => true,
      IrCollection { Op: var op } => op is not (IrCollectionOp.ListGet or IrCollectionOp.MapGet),
      _ => false
    };

    /// <summary>Whether an expression is a place of C++ a reference may name, not a value that ends with the expression.</summary>
    private bool IsPlace(IrExpr expression) => CppForms.IsLasting(expression);

    /// <summary>A new container in the form of the place it goes to.</summary>
    private string Shared(IrExpr made, string code) {
      if (this.FormOf(made) is not { IsShared: true })
        return code;

      this._sourceIncludes.Add("<memory>");
      var held = this.HeldTypeOf(made);
      return $"std::make_shared<{held}>({(code == held + "{}" ? "" : CppText.Within(code, held, '(') ?? code)})";
    }

    /// <summary>
    /// The container or the string itself, whatever holds it: what an operation on it takes. One that may be
    /// <c>null</c> throws the null reference the IR traps with. Any other expression is written as it is.
    /// </summary>
    private string EmitHeld(IrExpr expression) {
      var form = this.FormOf(expression);
      var isShared = CppForm.IsContainer(expression.Type) && form is { IsShared: true };
      if (!isShared && !(CppForm.IsText(expression.Type) && form is { IsOptionalText: true }))
        return this.EmitExpr(expression);
      if (!form!.MayBeNull || this.IsPresent(expression))
        return $"(*{this.EmitExpr(expression)})";

      this.UseHelper(CppHelpers.Deref);
      return $"{CppHelpers.Deref}({CppText.Alone(this.EmitTyped(expression, expression.Type, form))})";
    }

    /// <summary>An expression in a place with an end of its own, which needs no parentheses around it (<see cref="CppText"/>).</summary>
    private string EmitAlone(IrExpr expression) => CppText.Alone(this.EmitExpr(expression));

    /// <summary>A value nobody reads that does something (#4267): without the conversions that only change it, which g++ warns of. A length and an operator are warned of as well.</summary>
    private string EmitUnread(IrExpr value) {
      while (value is IrConvert { Contract: not IrConversion.Trap } conversion)
        value = conversion.Operand;

      var text = this.EmitAlone(value);
      var measured = value.Type.IsInteger ? CppText.Within(text, $"static_cast<{this.CppType(value.Type, inHeader: false)}>", '(') : null;
      return measured is not null || value is IrBinary or IrUnary || (value is IrArrayLoad or IrCollection { Op: IrCollectionOp.ListGet } && text.EndsWith(']')) ? $"static_cast<void>({measured ?? text})" : text;
    }

    /// <summary>A new vector of what makes one, which is one already where it is written as the vector or as a new array (#3595).</summary>
    private static string Made(string vector, string code)
      => CppText.Within(code, vector, '(') is not null || CppText.Within(code, vector, '{') is not null
        || new[] { CppHelpers.NewArray, CppHelpers.FilledArray, CppHelpers.ToVector, CppHelpers.Join }.Any(maker => CppText.Within(code, maker + vector["std::vector".Length..], '(') is not null)
        ? code
        : $"{vector}({code})";

    /// <summary>What stands behind the name of a variable that is given a new container: <c>(n)</c> for <c>T(n)</c>, else the assignment.</summary>
    private static string Constructed(string type, string code) => CppText.Within(code, type, '(') is not null ? code[type.Length..] : $" = {code}";

    /// <summary>A value where the type it is made of stands in front of the place already: <c>{x}</c> for <c>T{x}</c> (#3595).</summary>
    private static string Braced(string type, string code) => CppText.Within(code, type, '{') is not null ? code[type.Length..] : code;

    /// <summary>
    /// An expression in a place with an end of its own that names its type: a constant text is its literal (#3464),
    /// a constant number has no cast (#3595).
    /// </summary>
    private string EmitGiven(IrExpr expression) => expression switch {
      IrStrConst text => this.EmitLiteral(text),
      IrConst number => this.FormatGiven(number.Type, number.Value),
      _ => this.EmitAlone(expression)
    };

    /// <summary>A constant text beside a <c>std::string</c>, or in a place for one.</summary>
    private string EmitLiteral(IrStrConst text) {
      this._sourceIncludes.Add("<string>");
      return this.ConstantText(text, text.Value);
    }

    /// <summary>
    /// Whether the operand of a comparison or a concatenation has a <c>std::string</c> beside it, which makes the
    /// operator one of <c>std::string</c>: of two constant texts in front the first one names its type.
    /// </summary>
    private static bool IsBesideText(IReadOnlyList<IrExpr> operands, int index) => index > 0 || operands[1] is not IrStrConst;

    /// <summary>An expression as the condition of a statement.</summary>
    private string EmitCondition(IrExpr expression) => CppText.Condition(this.EmitExpr(expression));

    /// <summary>A string where the IR reads <c>null</c> as the empty one: written, or joined to others. Any other expression is written as it is.</summary>
    private string EmitText(IrExpr value) => this.FormOf(value) is { IsOptionalText: true } form
      ? CppText.Member(this.EmitTyped(value, value.Type, form), $"value_or({this.TextLiteral("")})")
      : this.EmitExpr(value);

    /// <summary>A value with exactly the C++ type of the place it goes to, where a template takes both.</summary>
    private string EmitTyped(IrExpr value, IrType type, CppForm? form) {
      if (value is IrNull && (CppForm.IsContainer(type) || CppForm.IsText(type)))
        return $"{this.CppType(type, inHeader: false, form)}()";

      var code = this.EmitExpr(value);
      return CppForm.IsText(type) && form is { IsOptionalText: true } && this.FormOf(value) is not { IsOptionalText: true }
        ? $"{this.CppType(type, inHeader: false, form)}({(value is IrStrConst text ? this.EmitLiteral(text) : CppText.Alone(code))})"
        : code;
    }

    /// <summary>The element a container is given, with exactly the C++ type of its elements.</summary>
    private string EmitElement(IrExpr value, IrExpr container) => this.EmitTyped(value, value.Type, this.FormOf(container)?.Element);

    /// <summary>The elements a new array or list is made of.</summary>
    private string EmitElements(IReadOnlyList<IrExpr> values, IrExpr container)
      => string.Join(", ", values.Select(value => value is IrStrConst or IrConst ? this.EmitGiven(value) : this.EmitElement(value, container)));

    private string EmitConditional(IrConditional choice) {
      var form = this.FormOf(choice);
      // x is null ? "null" : x names x once, as x ?? "null" does.
      if (form is not { IsOptionalText: true })
        foreach (var (fallback, place, whenTrue) in new[] { (choice.WhenTrue, choice.WhenFalse, false), (choice.WhenFalse, choice.WhenTrue, true) })
          if (fallback is IrStrConst text && this._forms.IsShownPresent(this.FunctionName, choice, whenTrue))
            return CppText.Member(this.EmitExpr(place), $"value_or({this.EmitLiteral(text)})");

      string Branch(IrExpr branch, bool whenTrue) {
        if (!this._forms.IsShownPresent(this.FunctionName, choice, whenTrue))
          return CppForm.IsText(branch.Type) ? this.EmitTyped(branch, branch.Type, form) : this.EmitExpr(branch);

        // The condition has just shown the string to be there.
        var present = $"(*{this.EmitExpr(branch)})";
        return form!.IsOptionalText ? $"{this.TypeOf(choice)}({CppText.Alone(present)})" : present;
      }

      return $"({this.EmitExpr(choice.Condition)} ? {Branch(choice.WhenTrue, true)} : {Branch(choice.WhenFalse, false)})";
    }

    /// <summary>Whether a reference is <c>null</c>: a constant for a container and a string whose place never is.</summary>
    private string EmitIsNull(IrExpr value) {
      if (value is IrNull)
        return "true";

      var form = this.FormOf(value);
      var code = this.EmitExpr(value);
      if (CppForm.IsText(value.Type) ? form!.IsOptionalText : !CppForm.IsContainer(value.Type) || form!.IsShared)
        return CppForm.IsText(value.Type) ? CppText.Not(CppText.Member(code, "has_value()")) : $"({CppText.Operand(code)} == nullptr)";

      // The value is still evaluated, and a parameter still used.
      return $"(static_cast<void>({CppText.Alone(code)}), false)";
    }

    /// <summary>Whether two references are one, or two strings are equal; a string or a container is compared with <c>null</c> by a test.</summary>
    private string EmitSame(IrExpr left, IrExpr right) {
      if (left is IrNull)
        return this.EmitIsNull(right);
      if (right is IrNull)
        return this.EmitIsNull(left);

      IrExpr[] sides = [left, right];
      return $"({string.Join(" == ", sides.Select((side, index) => side is IrStrConst text && IsBesideText(sides, index) ? this.EmitLiteral(text) : CppText.Compared(this.EmitExpr(side))))})";
    }

    /// <summary>
    /// A call with its arguments: a value that ends with the expression and that the function writes into is
    /// kept in a variable for the time of the call, or, where the function returns a view of it, for the time of
    /// the expression that reads the view (#4695).
    /// </summary>
    /// <param name="function">The function of the IR that is called.</param>
    /// <param name="first">The number of its parameters that stand in front of the arguments.</param>
    /// <param name="arguments">The arguments.</param>
    /// <param name="result">The type of the call.</param>
    /// <param name="call">Writes the call around the arguments.</param>
    /// <param name="isMade">Whether a constructor is called, of which a class may have several: a <c>const char*</c> would rather be a <c>bool</c> than a <c>std::string</c>.</param>
    private string EmitWithArguments(string function, int first, IReadOnlyList<IrExpr> arguments, IrType result, System.Func<string, string> call, bool isMade = false) {
      var modes = this._functionMap.TryGetValue(function, out var target) ? this._forms.Modes(target) : [];
      var kept = new System.Text.StringBuilder();
      var passed = new string[arguments.Count];
      for (var index = 0; index < passed.Length; ++index) {
        var isReference = index + first < modes.Length && target!.Parameters[index + first].IsReference;
        // The shared pointer a call gives lives until the call around it returns.
        if (this._forms.IsLoan(this.FunctionName, arguments[index], function, index + first)) {
          passed[index] = CppText.Alone(this.EmitHeld(arguments[index]));
          continue;
        }

        if (index + first < modes.Length && this._objects.Holds(function, target!.Parameters[index + first])) {
          passed[index] = this.IsSelf(arguments[index]) ? "*this" : this.EmitAlone(arguments[index]);
          continue;
        }

        var isKept = index + first < modes.Length && modes[index + first] == ParamMode.MutRef && (isReference ? arguments[index] is not IrRef : !this.IsPlace(arguments[index]));
        passed[index] = isReference && !isKept ? this.EmitReference(arguments[index], function) : this.TableOf(arguments[index]) is { } table ? this.EmitAlone(table) : this.ShownBy(arguments[index], function, index + first) is { } shown ? CppText.Alone(this.EmitHeld(shown)) : isMade || isKept ? this.EmitAlone(arguments[index]) : this.EmitGiven(arguments[index]);
        if (!isKept)
          continue;

        if (result.IsView) {
          this.UseHelper(CppHelpers.Kept);
          passed[index] = $"{CppHelpers.Kept}({passed[index]})";
          continue;
        }

        var variable = this.Temp("ply_arg");
        kept.Append("auto ").Append(variable).Append(" = ").Append(passed[index]).Append("; ");
        passed[index] = variable;
      }

      var text = call(string.Join(", ", passed));
      return kept.Length == 0 ? text : $"[&]() {{ {kept}{(result.Representation == IrType.Void ? "" : "return ")}{text}; }}()";
    }

    private string EmitSome(IrSome some) => HoldsContainer(some.Type)
      ? this.EmitExpr(some.Value)
      : $"{this.TypeOf(some)}({this.EmitAlone(some.Value)})";

    private string EmitIsNone(IrIsNone isNone) => HoldsContainer(isNone.Value.Type)
      ? $"({CppText.Operand(this.EmitExpr(isNone.Value))} == nullptr)"
      : CppText.Not(CppText.Member(this.EmitExpr(isNone.Value), "has_value()"));

    private string EmitUnwrap(IrUnwrap unwrap) {
      var value = this.EmitExpr(unwrap.Value);
      if (unwrap.IsTested)
        return HoldsContainer(unwrap.Value.Type) ? value : $"(*{CppText.Operand(value)})";

      this.UseHelper(CppHelpers.Unwrap);
      return $"{CppHelpers.Unwrap}({CppText.Alone(value)})";
    }

    /// <summary>
    /// A value or, where it is missing, its fallback (#3581): a constant or the number a variable holds is given to
    /// <c>value_or</c>, any other one is evaluated only where it is needed. A value that is no place is read once, in a lambda called in place.
    /// </summary>
    private string EmitCoalesce(IrCoalesce coalesce) {
      var value = this.EmitAlone(coalesce.Value);
      var isContainer = HoldsContainer(coalesce.Value.Type);
      if (!isContainer && coalesce.Fallback is IrConst or IrLocalRef { Type.IsNumeric: true })
        return CppText.Member(value, $"value_or({this.EmitAlone(coalesce.Fallback)})");

      var isRead = this.IsReadInPlace(coalesce.Value);
      var held = isRead ? value : "ply_opt";
      var form = this.FormOf(coalesce);
      var test = isContainer ? $"{CppText.Operand(held)} != nullptr" : CppText.Member(held, "has_value()");
      var fallback = isContainer ? this.EmitExpr(coalesce.Fallback) : this.EmitTyped(coalesce.Fallback, coalesce.Type, form);
      var present = isContainer || coalesce.Fallback.Type.IsOptional ? held : "*" + CppText.Operand(held);
      if (!isContainer && form is { IsOptionalText: true })
        present = $"{this.TypeOf(coalesce)}({present})";
      var choice = $"{test} ? {present} : {fallback}";
      return isRead ? $"({choice})" : $"[&]() {{ auto ply_opt = {value}; return {choice}; }}()";
    }

    /// <summary>Whether reading a value twice costs nothing and tests nothing: a variable, or a field of an object that is there.</summary>
    private bool IsReadInPlace(IrExpr value) => value switch {
      IrLocalRef or IrGlobalRef or IrRefLoad => true,
      IrFieldLoad { Target: var target } => this.IsReadInPlace(target) && (!target.Type.IsObject || this.IsPresent(target)),
      _ => false
    };

  }

}
