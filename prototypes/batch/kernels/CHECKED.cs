public static class Kernel { public static int Run() { var value = int.MaxValue - 1; return checked(value + 1); } }
