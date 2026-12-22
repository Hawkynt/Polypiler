/* Lexical corners: splices, digraphs, trigraphs and comments. */
int spli\
ced = 1;
const char *text = "a long \
string";
// a line comment that goes on \
int not_declared_here;
int array<:2:> = <% 1, 2 %>;
int trigraph_array??(2??) = ??< 3, 4 ??>;
int/**/glued/**/=/**/2;
int 	 tabs 	 = 3;
int dollar$sign = 4;
