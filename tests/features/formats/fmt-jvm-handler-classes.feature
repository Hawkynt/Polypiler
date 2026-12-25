@EndToEnd @Layer.jvm
Feature: Handlers of arithmetic, state and format failures on the JVM

  Scenario: A handler of OverflowException does not take a division by zero (#3094)
    Given the C# method with a handler "static int f(int n) { try { return checked(int.MaxValue / n + 1); } catch (OverflowException) { return -1; } }"
    When the method and its handler are translated to JVM bytecode
    Then java returns "-1 1073741824 java.lang.ArithmeticException" for f of 1, 2 and 0, as .NET does

  Scenario: A handler of DivideByZeroException does not take an overflow (#3094)
    Given the C# method with a handler "static int f(int n) { try { return checked(int.MaxValue / n + 1); } catch (DivideByZeroException) { return -1; } }"
    When the method and its handler are translated to JVM bytecode
    Then java returns "java.lang.ArithmeticException 1073741824 -1" for f of 1, 2 and 0, as .NET does

  Scenario: A handler of InvalidOperationException takes the end of a loop that changed its list (#3094)
    Given the C# method with a handler "static int f(int n) { var l = new List<string> { "a", "b" }; try { foreach (var x in l) if (n == 0) l.Add(x); } catch (InvalidOperationException) { return -1; } return l.Count; }"
    When the method and its handler are translated to JVM bytecode
    Then java returns "2 2 -1" for f of 1, 2 and 0, as .NET does

  Scenario: A handler of ArgumentException does not take a FormatException (#3094)
    Given the C# method with a handler "static int f(int n) { try { if (n == 0) throw new FormatException(); if (n == 1) throw new ArgumentException(); } catch (ArgumentException) { return -1; } return n; }"
    When the method and its handler are translated to JVM bytecode
    Then java returns "-1 2 HandlerClasses$FormatException" for f of 1, 2 and 0, as .NET does
