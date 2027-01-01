@EndToEnd @Layer.jvm
Feature: The slots of a .NET dictionary on the JVM
  A key takes the slot freed last, as in .NET, and a loop walks the slots in their order (#3076).

  Scenario: A key takes the slot of a removed one
    Given the C# slot method "static int f(int n) { var d = new Dictionary<int, int>(); for (var i = 1; i < 4; ++i) d[i] = i; d.Remove(1); d.Remove(3); for (var i = 4; i < n; ++i) d[i] = i; var s = 0; foreach (var kv in d) s = s * 10 + kv.Key; return s; }"
    When its dictionary is translated to JVM bytecode
    Then java walks "2 24 524 5246 52467" for f of 4, 5, 6, 7 and 8, as .NET walks

  Scenario: An element of a hash set takes the slot of a removed one
    Given the C# slot method "static int f(int n) { var d = new HashSet<int>(); for (var i = 1; i < 5; ++i) d.Add(i); d.Remove(2); d.Remove(4); d.Remove(1); for (var i = 5; i < n; ++i) d.Add(i); var s = 0; foreach (var k in d) s = s * 10 + k; return s; }"
    When its dictionary is translated to JVM bytecode
    Then java walks "3 53 536 5736 57368" for f of 5, 6, 7, 8 and 9, as .NET walks

  Scenario: A cleared dictionary forgets its freed slots
    Given the C# slot method "static int f(int n) { var d = new Dictionary<int, int>(); for (var i = 1; i < 4; ++i) d[i] = i; d.Remove(2); if (n > 0) d.Clear(); d[5] = 5; d[6] = 6; var s = 0; foreach (var kv in d) s = s * 10 + kv.Key; return s; }"
    When its dictionary is translated to JVM bytecode
    Then java walks "1536 56" for f of 0 and 1, as .NET walks

  Scenario: The keys a loop removes leave their slots to the next ones
    Given the C# slot method "static int f(int n) { var d = new Dictionary<int, int>(); for (var i = 1; i < 6; ++i) d[i] = i; foreach (var kv in d) if (kv.Key <= n) d.Remove(kv.Key); d[7] = 7; d[8] = 8; var s = 0; foreach (var kv in d) s = s * 10 + kv.Key; return s; }"
    When its dictionary is translated to JVM bytecode
    Then java walks "1234578 723458 87345 8745 875 87" for f of 0, 1, 2, 3, 4 and 5, as .NET walks

  Scenario: A dictionary without a removal stays a LinkedHashMap
    Given the C# slot method "static int f(int n) { var d = new Dictionary<int, int>(); for (var i = 1; i < n; ++i) d[i] = i; if (n > 3) d.Clear(); d[9] = 9; var s = 0; foreach (var kv in d) s = s * 10 + kv.Key; return s; }"
    When its dictionary is translated to JVM bytecode
    Then the translation is the class of the module alone
    And java walks "9 129 9" for f of 0, 3 and 4, as .NET walks
