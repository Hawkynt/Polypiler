public static class Kernel { public static int Run() { int[] a = new int[3]; a[0] = 10; a[1] = 20; a[2] = a[0] + a[1]; return a[2] > 25 ? a[2] + 12 : 0; } }
