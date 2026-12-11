public static class Kernel { public static int Run() { int n = 0, sum = 0;
        for (int i = 0; i != 5; i = i + 1) {
          if (i == 1) continue;
          if (i == 4) break;
          sum = sum + i;
        }
        do { n = n + 1; } while (n != 2);
        while (n != 3) n = n + 1;
        if (sum == 5) return sum + n;
        else return 42; } }
