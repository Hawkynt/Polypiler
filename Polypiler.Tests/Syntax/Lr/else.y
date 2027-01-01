// The dangling else (Aho, Sethi and Ullman, section 4.8; the Bison manual, "Shift/Reduce Conflicts"):
// the else belongs to the nearest if, because the else binds tighter than the then.
%define api.parser.class {ElseParser}
%define api.namespace {Polypiler.Tests.Syntax.Lr}

%token <TestLexer.Token> IF ELSE X E
%token UNDEF "invalid token"
%type <string> stmt

%nonassoc THEN
%nonassoc ELSE

%%

stmt: IF E stmt %prec THEN { $$ = "if(" + $3 + ")"; }
    | IF E stmt[then] ELSE stmt[otherwise] { $$ = "if(" + $then + "," + $otherwise + ")"; }
    | X semi { $$ = $2 is null ? "x" : "x;"; }
    ;

semi: %empty | ';' ;
