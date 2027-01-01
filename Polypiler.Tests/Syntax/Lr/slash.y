// JavaScript's '/' (ECMA-262, "Lexical Grammar": the InputElementDiv and InputElementRegExp goal
// symbols): a division where an operator may stand, a regular expression literal where a term may. The
// lexer reads the slash by asking the state whether it takes REGEX. A string's text is parsed again
// by the same parser, from an action, as an expression of its own.
%define api.parser.class {SlashParser}
%define api.namespace {Polypiler.Tests.Syntax.Lr}
%define lr.type canonical-lr

%token <TestLexer.Token> NUM NAME REGEX STRING
%token UNDEF "invalid token"
%type <string> exp

%left '+'
%left '/'

%%

exp: NUM { $$ = $1.Text; }
   | NAME { $$ = $1.Text; }
   | REGEX { $$ = "re" + $1.Text; }
   | STRING { $$ = "str(" + this.Nested($1.Text[1..^1]) + ")"; }
   | exp '/' exp { $$ = "(" + $1 + " div " + $3 + ")"; }
   | exp '+' exp { $$ = "(" + $1 + " plus " + $3 + ")"; }
   | '(' exp ')' { $$ = $2; }
   ;
