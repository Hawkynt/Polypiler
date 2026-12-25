namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of exceptions (#3032). Go's <c>recover</c> stops a panic only in a function a <c>defer</c>
/// runs and gives whatever the panic was given: the text of the generated code's own, a <c>runtime.Error</c>
/// of Go's; and <c>panic</c> takes <c>nil</c>, where the IR traps.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the helper that runs a function and gives the panic that ended it as an <c>error</c>.</summary>
  public const string Try = "plyTry";

  /// <summary>The name of the helper that gives an <c>error</c> back that is none, and panics for <c>nil</c>.</summary>
  public const string NotNilError = "plyNotNilError";

  /// <summary>The text of a helper of exceptions, or <see langword="null"/> for another name.</summary>
  private static string? ExceptionText(string name) => name switch {
    Try => """
      func plyTry(body func()) (err error) {
      	defer func() {
      		if v := recover(); v != nil {
      			e, ok := v.(error)
      			if !ok {
      				e = errors.New(fmt.Sprint(v))
      			}
      			err = e
      		}
      	}()
      	body()
      	return nil
      }
      """,
    NotNilError => Body(name, "e error", "error", ["if e == nil {", "\tpanic(\"null reference\")", "}", "return e"]),
    _ => null
  };

}
