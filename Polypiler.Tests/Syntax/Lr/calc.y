/* The expression grammar of the Bison manual's "Infix Notation Calculator" (mfcalc's precedence
   table), with the comparison of C as %nonassoc: precedence and associativity decide every conflict.
   The values are the parenthesized text of each expression, so a test reads the tree the reductions
   built. A mid-rule action counts the assignments as they start. */
%define api.parser.class {CalcParser}
%define api.namespace {Polypiler.Tests.Syntax.Lr}
%define lr.type lalr
%code imports {
using System.Collections.Generic;
}

%token <TestLexer.Token> NUM "number"
%token <TestLexer.Token> NAME
%token UNDEF "invalid token"
%type <string> exp line
%type <List<string>> lines

%right '='
%nonassoc '<'
%left '-' '+'
%left '*' '/'
%precedence NEG
%right '^'

%start input

%%

input: lines { this.Lines = $1; }
     ;

lines: %empty { $$ = []; this.Starts.Add(@$); }
     | lines line[next] { $$ = $lines; $$.Add($next); }
     ;

line: exp ';' { $$ = $1; this.Starts.Add(@$); }
    | NAME '=' { this.Assignments++; this.Starts.Add(@$); } exp ';' { $$ = $1.Text + "=" + $4; this.Starts.Add(@4); }
    ;

exp: NUM { $$ = $1.Text; }
   | NAME { $$ = $NAME.Text; }
   | exp '+' exp { $$ = "(" + $1 + "+" + $3 + ")"; }
   | exp '-' exp { $$ = "(" + $1 + "-" + $3 + ")"; }
   | exp '*' exp { $$ = "(" + $1 + "*" + $3 + ")"; }
   | exp '/' exp { $$ = "(" + $1 + "/" + $3 + ")"; }
   | exp '<' exp { $$ = "(" + $1 + "<" + $3 + ")"; }
   | '-' exp %prec NEG { $$ = "(-" + $2 + ")"; }
   | exp '^' exp { $$ = "(" + $1 + "^" + $3 + ")"; }
   | '(' exp ')' { $$ = $2; /* the parentheses leave nothing: "$1" and '$' stay as written */ }
   ;
