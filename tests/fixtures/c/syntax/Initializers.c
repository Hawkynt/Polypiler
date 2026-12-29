/* Initializers: designators of members and elements, nested and mixed, and strings for arrays. */
struct Point { int x, y; };
struct Line { struct Point from, to; int widths[3]; };
struct Point origin = { 0, 0 };
struct Point named = { .y = 2, .x = 1 };
int elements[5] = { [2] = 5, [4] = 7, };
int grid[2][3] = { [1][2] = 3, [0] = { 1, 2 } };
struct Line line = { .from.x = 1, .to = { 2, 3 }, .widths[1] = 4, .widths = { [2] = 5 } };
struct Line lines[2] = { [0].from.y = 1, [1] = { .to.x = 2 } };
char text[] = "text";
char sized_text[8] = { "abc" };
int nested[2][2] = { { 1, 2 }, { 3, 4 }, };
struct Point *pointer = &(struct Point){ 3, 4 };
int empty_braces_scalar = { 1 };
void locals(int n) {
  int a[3] = { n, n + 1 };
  struct Point p = { .x = n };
  struct Point q = p;
  (void)a; (void)q;
}
