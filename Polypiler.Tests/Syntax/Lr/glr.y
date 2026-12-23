/* The GLR cases of the Bison manual ("Using GLR on Unambiguous Grammars", "Using GLR to Resolve
   Ambiguities"), each behind its own start token:
   - LOOK: a reduce/reduce conflict that two tokens of look-ahead decide, "a x c" against "a x d";
     the action of the reduction that dies never runs, and the chain rule above the one that lives,
     which has no action, passes its value up when the stacks join;
   - CPP: C++'s "T (x);", both a declaration and an expression statement, which %dprec decides for
     the declaration; an expression that is no declaration ("T (x) + y;") stays an expression;
   - SUM: "e: e '+' e" without precedence, whose two parses of "1+2+3" nothing decides;
   - OPT: two empty productions in conflict, decided three tokens later; their locations are the
     start token's, the symbols after them their own. */
%define api.parser.class {GlrParser}
%define api.namespace {Polypiler.Tests.Syntax.Lr}
%glr-parser

%token LOOK CPP SUM OPT
%token <TestLexer.Token> A X C D ID TYPENAME NUM
%token UNDEF "invalid token"
%type <string> start look pp p q stmt expr decl declarator sum opt o r

%%

start: LOOK look { $$ = $2; }
     | CPP stmt { $$ = $2; }
     | SUM sum { $$ = $2; }
     | OPT opt { $$ = $2; }
     ;

opt: o A X C { $$ = $1 + "xc@" + @2; }
   | r A X D { $$ = $1 + "xd@" + @4; }
   ;

o: %empty { this.Log.Add("o"); $$ = "o@" + @$; } ;

r: %empty { this.Log.Add("r"); $$ = "r@" + @$; } ;

look: pp X C { $$ = $1 + "xc"; }
    | q X D { $$ = $1 + "xd"; }
    ;

pp: p ;

p: A { this.Log.Add("p"); $$ = "p"; } ;

q: A { this.Log.Add("q"); $$ = "q"; } ;

stmt: expr ';' %dprec 1 { this.Log.Add("expr"); $$ = "expr(" + $1 + ")"; }
    | decl ';' %dprec 2 { this.Log.Add("decl"); $$ = "decl(" + $1 + ")"; }
    ;

expr: ID { $$ = $1.Text; }
    | TYPENAME '(' expr ')' { $$ = $1.Text + "(" + $3 + ")"; }
    | expr '+' expr %dprec 1 { $$ = $1 + "+" + $3; }
    ;

decl: TYPENAME declarator { $$ = $1.Text + " " + $2; } ;

declarator: ID { $$ = $1.Text; }
          | '(' declarator ')' { $$ = $2; }
          ;

sum: sum '+' sum { $$ = "(" + $1 + "+" + $3 + ")"; }
   | NUM { $$ = $1.Text; }
   ;
