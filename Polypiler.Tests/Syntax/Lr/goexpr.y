/* Go's expressions (The Go Programming Language Specification, "Expressions": operands, selectors,
   index expressions, calls, the unary operators and the five levels of the binary ones) over the Go
   frontend's scanner, one expression per line: the second grammar of the LR spike (#1676), measured
   against the same language in pegen's format (goexpr.pgram) and a precedence-climbing parser. The
   precedence table is the specification's ("Operator precedence"), copied as it stands. */
%define api.parser.class {GoExprLrParser}
%define api.namespace {Polypiler.Tests.Syntax.Lr}
%define lr.type lalr
%code imports {
using System.Collections.Generic;
using Polypiler.Tests.Syntax.Go;
}

%token <GoSpikeToken> IDENT INT
%token OROR "||" ANDAND "&&"
%token EQL "==" NEQ "!=" LSS "<" LEQ "<=" GTR ">" GEQ ">="
%token ADD "+" SUB "-" OR "|" XOR "^"
%token MUL "*" QUO "/" REM "%" SHL "<<" SHR ">>" AND "&" ANDNOT "&^"
%token NOT "!" ARROW "<-" LPAREN "(" RPAREN ")" LBRACK "[" RBRACK "]" COMMA "," PERIOD "." SEMI ";"
%token UNDEF "invalid token"
%type <GoExprNode> expr unary primary operand
%type <List<GoExprNode>> lines arguments list

%left OROR
%left ANDAND
%left EQL NEQ LSS LEQ GTR GEQ
%left ADD SUB OR XOR
%left MUL QUO REM SHL SHR AND ANDNOT

%%

start: lines { this.Result = $1; } ;

lines: %empty { $$ = []; }
     | lines expr SEMI { $$ = $1; $$.Add($2); }
     ;

expr: expr OROR expr { $$ = GoExprNode.Binary("||", $1, $3); }
    | expr ANDAND expr { $$ = GoExprNode.Binary("&&", $1, $3); }
    | expr EQL expr { $$ = GoExprNode.Binary("==", $1, $3); }
    | expr NEQ expr { $$ = GoExprNode.Binary("!=", $1, $3); }
    | expr LSS expr { $$ = GoExprNode.Binary("<", $1, $3); }
    | expr LEQ expr { $$ = GoExprNode.Binary("<=", $1, $3); }
    | expr GTR expr { $$ = GoExprNode.Binary(">", $1, $3); }
    | expr GEQ expr { $$ = GoExprNode.Binary(">=", $1, $3); }
    | expr ADD expr { $$ = GoExprNode.Binary("+", $1, $3); }
    | expr SUB expr { $$ = GoExprNode.Binary("-", $1, $3); }
    | expr OR expr { $$ = GoExprNode.Binary("|", $1, $3); }
    | expr XOR expr { $$ = GoExprNode.Binary("^", $1, $3); }
    | expr MUL expr { $$ = GoExprNode.Binary("*", $1, $3); }
    | expr QUO expr { $$ = GoExprNode.Binary("/", $1, $3); }
    | expr REM expr { $$ = GoExprNode.Binary("%", $1, $3); }
    | expr SHL expr { $$ = GoExprNode.Binary("<<", $1, $3); }
    | expr SHR expr { $$ = GoExprNode.Binary(">>", $1, $3); }
    | expr AND expr { $$ = GoExprNode.Binary("&", $1, $3); }
    | expr ANDNOT expr { $$ = GoExprNode.Binary("&^", $1, $3); }
    | unary
    ;

unary: primary
     | ADD unary { $$ = GoExprNode.Unary("+", $2); }
     | SUB unary { $$ = GoExprNode.Unary("-", $2); }
     | NOT unary { $$ = GoExprNode.Unary("!", $2); }
     | XOR unary { $$ = GoExprNode.Unary("^", $2); }
     | MUL unary { $$ = GoExprNode.Unary("*", $2); }
     | AND unary { $$ = GoExprNode.Unary("&", $2); }
     | ARROW unary { $$ = GoExprNode.Unary("<-", $2); }
     ;

primary: operand
       | primary PERIOD IDENT { $$ = GoExprNode.Binary(".", $1, GoExprNode.Leaf($3.Text)); }
       | primary LBRACK expr RBRACK { $$ = GoExprNode.Binary("index", $1, $3); }
       | primary LPAREN arguments RPAREN { $$ = GoExprNode.Call($1, $3); }
       ;

operand: INT { $$ = GoExprNode.Leaf($1.Text); }
       | IDENT { $$ = GoExprNode.Leaf($1.Text); }
       | LPAREN expr RPAREN { $$ = $2; }
       ;

arguments: %empty { $$ = []; }
         | list
         | list COMMA
         ;

list: expr { $$ = [$1]; }
    | list COMMA expr { $$ = $1; $$.Add($3); }
    ;
