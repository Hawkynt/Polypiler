namespace Polypiler.Core.Backends.Cpp;

/// <summary>The steps of a signed integer as wide as <c>int</c> or wider, whose overflow C++ leaves undefined (#3359).</summary>
internal static partial class CppHelpers {

  public const string PostIncrement = "ply_post_inc";
  public const string PostDecrement = "ply_post_dec";
  public const string PreIncrement = "ply_pre_inc";
  public const string PreDecrement = "ply_pre_dec";

  /// <summary>A step computed in the unsigned type, which wraps around.</summary>
  /// <param name="name">The function.</param>
  /// <param name="op">The operator, <c>+</c> or <c>-</c>.</param>
  /// <param name="isPostfix">Whether it returns the value before the step.</param>
  private static HelperSpec StepOf(string name, char op, bool isPostfix) {
    var next = $"static_cast<T>(static_cast<std::make_unsigned_t<T>>(value) {op} 1u)";
    var body = isPostfix ? $"  const T old = value;\n  value = {next};\n  return old;" : $"  return value = {next};";
    return new($"template <typename T>\nT {name}(T& value) {{\n{body}\n}}", ["<type_traits>"]);
  }

}
