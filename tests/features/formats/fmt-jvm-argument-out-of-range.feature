@EndToEnd @Layer.jvm
Feature: Handlers of an index outside a list on the JVM

  Scenario: A handler of ArgumentOutOfRangeException takes the failed write of a list (#3086)
    Given the C# handler method "static int f(int n) { var l = new List<string> { "a" }; try { l[n] = "b"; } catch (ArgumentOutOfRangeException) { return 1; } return 0; }"
    When the handlers are translated to JVM bytecode
    Then java gives "0 1" for f of 0 and 2, as .NET does

  Scenario: A handler of IndexOutOfRangeException does not take the failure of a list (#3086)
    Given the C# handler method "static int f(int n) { var l = new List<int> { 5 }; try { return l[n]; } catch (IndexOutOfRangeException) { return 1; } }"
    When the handlers are translated to JVM bytecode
    Then java gives "5 Handlers$ArgumentOutOfRangeException" for f of 0 and 2, as .NET does

  Scenario: A Kotlin handler of IllegalArgumentException takes a failed require (#3086)
    Given the Kotlin handler function "fun f(n: Int): Int { try { require(n == 0) { "no" } } catch (e: IllegalArgumentException) { return 1 }; return 0 }"
    When the handlers are translated to JVM bytecode
    Then java gives "0 1" for f of 0 and 2, as Kotlin does

  Scenario: Without a handler that asks, the JDK's exception stays (#3086)
    Given the C# handler method "static int f(int n) { var l = new List<int> { 5 }; return l[n]; }"
    When the handlers are translated to JVM bytecode
    Then java gives "5 java.lang.IndexOutOfBoundsException" for f of 0 and 2
