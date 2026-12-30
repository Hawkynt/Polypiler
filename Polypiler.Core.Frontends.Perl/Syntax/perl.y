/* Perl's statements and expressions as an LR grammar (#1676): the structure of perl's own grammar,
   perly.y (https://github.com/Perl/perl5/blob/v5.42.0/perly.y): one expression nonterminal whose
   operators perlop's precedence table orders, list operators and named unary operators as tokens the
   lexer classifies (toke.c's FUNC, UNIOP, LSTOP, METHCALL), the comparison chains of perl 5.32, and
   statements whose ';' the lexer supplies before a closing brace. perly.y is GPL-1.0-or-later OR
   Artistic-1.0-Perl, which the compiler projects cannot absorb, so it is a rung 2 reference of
   AGENTS.md: read for its structure, with no rule, action or comment copied; the token names it shares
   with perly.y (LSTOP, UNIOP, ANDOP, OROP, ASSIGNOP, ...) are the names perl reports its parse under,
   kept so the two can be compared. perlop's precedence and associativity table
   (https://perldoc.perl.org/5.42.0/perlop) is a fact of the language and is copied as it stands,
   lowest first.

   The lexer is the frontend parser's (PerlLexer), driven by the parser's state: a state that takes a term
   reads the position as a term, every other as an operator. The classification of words, of braces
   and of what follows '->' is the frontend parser's own decisions, made on the token as it is read; so are
   the scopes, the declarations and the pragmas, which the reductions apply before the next token is
   read wherever the grammar lets them. The actions build the frontend parser's tree (PerlNode). */
%define api.parser.class {PerlLrParser.LrEngine}
%define api.namespace {Polypiler.Core.Frontends.Perl.Syntax}
%define lr.type lalr
%code imports {
using System.Collections.Generic;
using Polypiler.Core.Frontends.Perl.Ast;
}

/* The start tokens: statements (a file, an interpolated block), an interpolated expression. */
%token GRAMPROG GRAMEXPR

%token <PerlToken> LABEL IF UNLESS WHILE UNTIL FOR ELSIF ELSE CONTINUE TRY CATCH FINALLY DEFER YADA
%token <Word> PACKAGE USE USEVERSION PHASE SUBNAME ANONSUB
%token <PerlToken> PKGVERSION MODVERSION MY LOCAL QUOTE QWLIST
%token <object> THING
%token <PerlExpr> HANDLEWORD ISACLASS
%token <PerlToken> HANDLEVAR SORTHANDLE
%token <PerlToken> SCALAR ARRAY HASH KVHASH ARYLEN GLOB GLOBSUB AMPER CAST FILETEST
%token <Word> FUNCPAREN UNIOP LSTOP PRINTOP PRINTPAREN SORTOP SORTPAREN MAPOP MAPPAREN BLOCKSUB
%token <Word> INDIRMETH INDIRPAREN DOBLOCK EVALBLOCK RETURN LOOPEX METHOD METHODPAREN METHVAR METHVARPAREN
%token <Word> POSTDEREF POSTLASTIDX POSTSLICE
%token <PerlToken> METHCAST
%token <PerlToken> NOTOP OROP ANDOP ASSIGNOP QUESTION COLON DOTDOT OROR ANDAND BITOROP BITANDOP
%token <PerlToken> CHEQOP NCEQOP CHRELOP ISA SHIFTOP ADDOP CONCAT MULOP MATCHOP NOT TILDE REFGEN POWOP INCOP ARROW
%token <PerlToken> COMMA SEMI LPAREN RPAREN LBRACKET RBRACKET LBRACE RBRACE HASHBRACK SUBBRACE
%token UNKNOWN "invalid token"

%type <List<PerlStatement>> stmts
%type <PerlStatement> fullstmt barestmt
%type <Begun> stmtstart
%type <PerlBlock> block cont else finally subbody
%type <List<(PerlExpr Condition, PerlBlock Body)>> elsifs
%type <PerlExpr> cond expr optexpr listexpr optlistexpr term castinner sigdefault
%type <PerlExpr> handle
%type <Loop> forvar
%type <List<PerlToken>> forvars
%type <PerlVariable> catchvar
%type <PerlToken> pkgversion modversion
%type <PerlSub> subdef
%type <SortArguments> sortargs sortparen mapargs mapparen printargs printparen
%type <List<PerlParameter>> sigparams siglist
%type <PerlParameter> sigparam
%type <PerlExpr> start

/* perlop, "Operator Precedence and Associativity", from the lowest; the named levels below the table's
   are perly.y's (PREC_LOW, the reductions of a list; UMINUS, PREINC, POSTINC the unary forms). */
%nonassoc PREC_LOW
%left OROP
%left ANDOP
%right NOTOP
%nonassoc LSTOP RETURN PRINTOP SORTOP MAPOP INDIRMETH BLOCKSUB
%left COMMA
%right ASSIGNOP
%right QUESTION COLON
%nonassoc DOTDOT
%left OROR
%left ANDAND
%left BITOROP
%left BITANDOP
%left CHEQOP NCEQOP
%left CHRELOP
%nonassoc ISA
%nonassoc UNIOP LOOPEX FILETEST
%left SHIFTOP
%left ADDOP CONCAT
%left MULOP
%left MATCHOP
%right NOT TILDE REFGEN UMINUS LOCAL
%right POWOP
%nonassoc PREINC
%nonassoc INCOP POSTINC
%left ARROW
%nonassoc RPAREN SCALAR ARRAY KVHASH GLOB GLOBSUB AMPER CAST QWLIST METHCAST
%left LPAREN
%left LBRACKET SUBBRACE

%%

start: GRAMPROG stmts { this.Statements = $2; }
     | GRAMEXPR expr { $$ = $2; }
     ;

stmts: %empty { $$ = []; }
     | stmts fullstmt { $$ = $1; $$.Add($2); }
     ;

stmtstart: %empty { $$ = this.Begin(); } ;

fullstmt: stmtstart barestmt { $$ = this.Finish($1, $2, null); }
        | stmtstart LABEL COLON barestmt { $$ = this.Finish($1, $4, $2.Text); }
        ;

barestmt: SEMI { $$ = new PerlEmpty(); }
        | YADA SEMI { $$ = new PerlExpressionStatement(new PerlCall("...", []) { Line = $1.Line, Builtin = true }); }
        | block cont { $$ = new PerlBareBlock($1, $2); }
        | expr SEMI { $$ = this.Statement($1, null, null); }
        | expr IF expr SEMI { $$ = this.Statement($1, $2, $3); }
        | expr UNLESS expr SEMI { $$ = this.Statement($1, $2, $3); }
        | expr WHILE expr SEMI { $$ = this.Statement($1, $2, $3); }
        | expr UNTIL expr SEMI { $$ = this.Statement($1, $2, $3); }
        | expr FOR expr SEMI { $$ = this.Statement($1, $2, $3); }
        | IF { this.PushScope(); } cond block elsifs else { $$ = this.If($3, $4, $5, $6, unless: false); }
        | UNLESS { this.PushScope(); } cond block elsifs else { $$ = this.If($3, $4, $5, $6, unless: true); }
        | WHILE { this.PushScope(); } LPAREN optexpr RPAREN { this.Introduce(); } block cont { $$ = this.PopScope(new PerlWhile($4, $7, $8, false)); }
        | UNTIL { this.PushScope(); } LPAREN optexpr RPAREN { this.Introduce(); } block cont { $$ = this.PopScope(new PerlWhile($4, $7, $8, true)); }
        | FOR forscope forvar LPAREN optexpr RPAREN { this.Introduce(); } block cont { $$ = this.PopScope(this.Foreach($3, $5, $8, $9)); }
        | FOR forscope LPAREN optexpr SEMI { this.Introduce(); } optexpr SEMI { this.Introduce(); } optexpr RPAREN { this.Introduce(); } block
          { $$ = this.PopScope(new PerlCFor($4, $7, $10, $13)); }
        | FOR forscope LPAREN optexpr RPAREN { this.Introduce(); } block cont
          { $$ = this.PopScope(new PerlForeach([], null, $4 ?? new PerlList([]) { Parenthesized = true, Line = @3 }, $7, $8)); }
        | SUBNAME subdef { $$ = this.NamedSub($1, $2); }
        | PHASE { this.EnterUnit($1.Name); } block { $$ = this.Phase($1.Name, $3); }
        | PACKAGE pkgversion SEMI { $$ = this.Package($1, $2); }
        | PACKAGE pkgversion { this.PushScope(); this.SetPackage($1.Name); } block { $$ = this.PopScope(new PerlPackage($1.Name, $2?.Text, $4)); }
        | USE modversion { this.EnterUnit("BEGIN"); } optexpr SEMI { $$ = this.Use($1, $2, $4); }
        | USEVERSION SEMI { $$ = this.UseVersion($1); }
        | TRY block CATCH { this.PushScope(); } LPAREN catchvar RPAREN { this.Introduce(); } block { this.PopScope(); } finally { $$ = new PerlTry($2, $6, $9, $11); }
        | TRY block FINALLY block { $$ = new PerlTry($2, null, null, $4); }
        | TRY block { $$ = this.TryAlone(); }
        | DEFER block { $$ = new PerlDefer($2); }
        ;

forscope: %empty { this.PushScope(); } ;

catchvar: SCALAR { $$ = this.LoopVariable($1, PerlDeclarator.My); } ;

finally: %empty { $$ = null; }
       | FINALLY block { $$ = $2; }
       ;

cond: LPAREN expr RPAREN { this.Introduce(); $$ = $2; } ;

elsifs: %empty { $$ = []; }
      | elsifs ELSIF cond block { $$ = $1; $$.Add(($3, $4)); }
      ;

else: %empty { $$ = null; }
    | ELSE block { $$ = $2; }
    ;

cont: %empty { $$ = null; }
    | CONTINUE block { $$ = $2; }
    ;

block: LBRACE { this.PushScope(); } stmts RBRACE { $$ = this.PopScope(new PerlBlock($3) { Line = @1 }); } ;

forvar: MY SCALAR { $$ = this.Loop($1, [$2]); }
      | MY LPAREN forvars RPAREN { $$ = this.Loop($1, $3); }
      | MY LPAREN RPAREN { $$ = this.Loop($1, []); }
      | SCALAR { $$ = new Loop([this.Variable('$', $1)], null, $1.Line); }
      | CAST castinner { $$ = new Loop([new PerlVariable('$', "", null) { Line = $1.Line }], null, $1.Line); }
      ;

forvars: SCALAR { $$ = [$1]; }
       | COMMA forvars { $$ = $2; }
       | forvars COMMA { $$ = $1; }
       | forvars COMMA SCALAR { $$ = $1; $$.Add($3); }
       ;

pkgversion: %empty { $$ = null; }
          | PKGVERSION
          ;

modversion: %empty { $$ = null; }
          | MODVERSION
          ;

subdef: substart sigparams { this.EndSignature($2); } subbody { $$ = this.EndSub($4); } ;

substart: %empty { this.StartSub(); } ;

subbody: block
       | SEMI { $$ = null; }
       ;

sigparams: %empty { $$ = null; }
         | LPAREN RPAREN { $$ = []; }
         | LPAREN siglist RPAREN { $$ = $2; }
         | LPAREN siglist COMMA RPAREN { $$ = $2; }
         ;

siglist: sigparam { $$ = this.AddParameter([], $1); }
       | siglist COMMA sigparam { $$ = this.AddParameter($1, $3); }
       ;

sigparam: SCALAR { $$ = this.Parameter($1, null, null); }
        | SCALAR ASSIGNOP sigdefault { $$ = this.Parameter($1, $2, $3); }
        | ARRAY { $$ = this.Parameter($1, null, null); }
        | HASH { $$ = this.Parameter($1, null, null); }
        ;

sigdefault: %empty { $$ = null; }
          | term
          ;

expr: expr ANDOP expr { $$ = new PerlBinary("and", $1, $3) { Line = $2.Line }; }
    | expr OROP expr { $$ = new PerlBinary($2.Text, $1, $3) { Line = $2.Line }; }
    | listexpr %prec PREC_LOW
    ;

optexpr: %empty { $$ = null; }
       | expr
       ;

listexpr: listexpr COMMA { $$ = Open($1, @1); }
        | listexpr COMMA term { $$ = Append(Open($1, @1), $3); }
        | term %prec PREC_LOW
        ;

optlistexpr: %empty %prec PREC_LOW { $$ = null; }
           | listexpr %prec PREC_LOW
           ;

term: term ASSIGNOP term { $$ = new PerlAssign($2.Text, $1, $3) { Line = $2.Line }; }
    | term QUESTION term COLON term { $$ = new PerlTernary($1, $3, $5) { Line = $2.Line }; }
    | term DOTDOT term { $$ = new PerlBinary($2.Text, $1, $3) { Line = $2.Line }; }
    | term OROR term { $$ = new PerlBinary($2.Text, $1, $3) { Line = $2.Line }; }
    | term ANDAND term { $$ = new PerlBinary($2.Text, $1, $3) { Line = $2.Line }; }
    | term BITOROP term { $$ = new PerlBinary($2.Text, $1, $3) { Line = $2.Line }; }
    | term BITANDOP term { $$ = new PerlBinary($2.Text, $1, $3) { Line = $2.Line }; }
    | term CHEQOP term { $$ = this.Compare(12, $1, $2, $3); }
    | term NCEQOP term { $$ = this.Compare(12, $1, $2, $3); }
    | term CHRELOP term { $$ = this.Compare(13, $1, $2, $3); }
    | term ISA ISACLASS { $$ = new PerlBinary("isa", $1, $3) { Line = $2.Line }; }
    | term ISA term { $$ = new PerlBinary("isa", $1, $3) { Line = $2.Line }; }
    | term SHIFTOP term { $$ = new PerlBinary($2.Text, $1, $3) { Line = $2.Line }; }
    | term ADDOP term { $$ = new PerlBinary($2.Text, $1, $3) { Line = $2.Line }; }
    | term CONCAT term { $$ = new PerlBinary($2.Text, $1, $3) { Line = $2.Line }; }
    | term MULOP term { $$ = new PerlBinary($2.Text, $1, $3) { Line = $2.Line }; }
    | term MATCHOP term { $$ = Bind($1, $2, $3); }
    | NOT term { $$ = new PerlUnary("!", $2) { Line = $1.Line }; }
    | TILDE term { $$ = new PerlUnary($1.Text, $2) { Line = $1.Line }; }
    | REFGEN term { $$ = new PerlUnary("\\", $2) { Line = $1.Line }; }
    | ADDOP term %prec UMINUS { $$ = new PerlUnary($1.Text, $2) { Line = $1.Line }; }
    | term POWOP term { $$ = new PerlBinary("**", $1, $3) { Line = $2.Line }; }
    | INCOP term %prec PREINC { $$ = new PerlStep($1.Text == "++", true, $2) { Line = $1.Line }; }
    | term INCOP %prec POSTINC { $$ = this.Postfix($1, $2); }
    | NOTOP listexpr { $$ = new PerlUnary("not", $2) { Line = $1.Line }; }
    | LOCAL term { $$ = new PerlLocal($2) { Line = $1.Line }; }
    | THING { $$ = Resolve($1); }
    | QUOTE { $$ = this.Quoted($1); }
    | QWLIST { $$ = this.Quoted($1); }
    | QWLIST LBRACKET optexpr RBRACKET { $$ = Slice(this.Quoted($1), $3, @2, hash: false, keyValue: false); }
    | LPAREN RPAREN { $$ = new PerlList([]) { Line = @1, Parenthesized = true }; }
    | LPAREN expr RPAREN { $$ = Parenthesized($2, @1); }
    | LPAREN RPAREN LBRACKET optexpr RBRACKET { $$ = Slice(new PerlList([]) { Line = @1, Parenthesized = true }, $4, @3, hash: false, keyValue: false); }
    | LPAREN expr RPAREN LBRACKET optexpr RBRACKET { $$ = Slice(Parenthesized($2, @1), $5, @4, hash: false, keyValue: false); }
    | LBRACKET RBRACKET { $$ = new PerlAnonArray([]) { Line = @1 }; }
    | LBRACKET expr RBRACKET { $$ = new PerlAnonArray(Items($2)) { Line = @1 }; }
    | HASHBRACK RBRACE { $$ = new PerlAnonHash([]) { Line = @1 }; }
    | HASHBRACK expr RBRACE { $$ = new PerlAnonHash(Items($2)) { Line = @1 }; }
    | SCALAR { $$ = this.Variable('$', $1); }
    | SCALAR LBRACKET expr RBRACKET { $$ = new PerlElement(this.Variable('@', $1), $3, false) { Line = @2 }; }
    | SCALAR SUBBRACE expr RBRACE { $$ = new PerlElement(this.Variable('%', $1), $3, true) { Line = @2 }; }
    | ARRAY { $$ = this.Variable('@', $1); }
    | ARRAY LBRACKET optexpr RBRACKET { $$ = Slice(this.Variable('@', $1), $3, @2, hash: false, keyValue: false); }
    | ARRAY SUBBRACE optexpr RBRACE { $$ = Slice(this.Variable('%', $1), $3, @2, hash: true, keyValue: false); }
    | HASH { $$ = this.Variable('%', $1); }
    | KVHASH LBRACKET optexpr RBRACKET { $$ = Slice(this.Variable('@', $1), $3, @2, hash: false, keyValue: true); }
    | KVHASH SUBBRACE optexpr RBRACE { $$ = Slice(this.Variable('%', $1), $3, @2, hash: true, keyValue: true); }
    | ARYLEN { $$ = new PerlLastIndex(this.Variable('@', $1)) { Line = $1.Line }; }
    | AMPER { $$ = new PerlCall(Ampersand($1), null) { Line = $1.Line, Ampersand = true }; }
    | AMPER LPAREN optexpr RPAREN { $$ = new PerlCall(Ampersand($1), Arguments($3)) { Line = $1.Line, Ampersand = true, Parenthesized = true }; }
    | GLOB { $$ = this.Variable('*', $1); }
    | GLOBSUB SUBBRACE expr RBRACE { $$ = new PerlElement(this.Variable('*', $1), $3, true) { Line = @2 }; }
    | CAST castinner { $$ = Cast($1, $2); }
    | CAST castinner LBRACKET optexpr RBRACKET { $$ = this.CastSubscript($1, $2, $4, @3, hash: false); }
    | CAST castinner SUBBRACE optexpr RBRACE { $$ = this.CastSubscript($1, $2, $4, @3, hash: true); }
    | CAST castinner LPAREN optexpr RPAREN { $$ = this.CastCall($1, $2, $4); }
    | term ARROW LBRACKET expr RBRACKET { $$ = new PerlElement(new PerlDeref('@', $1) { Line = $2.Line }, $4, false) { Line = @3 }; }
    | term ARROW SUBBRACE expr RBRACE { $$ = new PerlElement(new PerlDeref('%', $1) { Line = $2.Line }, $4, true) { Line = @3 }; }
    | term ARROW LPAREN optexpr RPAREN { $$ = new PerlCallReference($1, Arguments($4)) { Line = $2.Line }; }
    | term ARROW POSTDEREF { $$ = new PerlDeref($3.Name[0], $1) { Line = $2.Line }; }
    | term ARROW POSTLASTIDX { $$ = new PerlLastIndex(new PerlDeref('@', $1) { Line = $2.Line }) { Line = $2.Line }; }
    | term ARROW POSTSLICE LBRACKET optexpr RBRACKET { $$ = Slice(new PerlDeref('@', $1) { Line = $2.Line }, $5, @4, hash: false, keyValue: $3.Name == "%"); }
    | term ARROW POSTSLICE SUBBRACE optexpr RBRACE { $$ = Slice(new PerlDeref('%', $1) { Line = $2.Line }, $5, @4, hash: true, keyValue: $3.Name == "%"); }
    | term ARROW METHOD { $$ = new PerlMethodCall($1, $3.Name, null, []) { Line = $2.Line }; }
    | term ARROW METHODPAREN LPAREN optexpr RPAREN { $$ = new PerlMethodCall($1, $3.Name, null, Arguments($5)) { Line = $2.Line, Parenthesized = true }; }
    | term ARROW METHVAR { $$ = new PerlMethodCall($1, null, this.Invocant($3), []) { Line = $2.Line }; }
    | term ARROW METHVARPAREN LPAREN optexpr RPAREN { $$ = new PerlMethodCall($1, null, this.Invocant($3), Arguments($5)) { Line = $2.Line, Parenthesized = true }; }
    | term ARROW METHCAST castinner { $$ = new PerlMethodCall($1, null, Cast($3, $4), []) { Line = $2.Line }; }
    | term ARROW METHCAST castinner LPAREN optexpr RPAREN { $$ = new PerlMethodCall($1, null, Cast($3, $4), Arguments($6)) { Line = $2.Line, Parenthesized = true }; }
    | term LBRACKET expr RBRACKET { $$ = this.Subscript($1, $3, @2, hash: false); }
    | term SUBBRACE expr RBRACE { $$ = this.Subscript($1, $3, @2, hash: true); }
    | term LPAREN optexpr RPAREN { $$ = this.CallSubscripted($1, $3, @2); }
    | FUNCPAREN LPAREN optexpr RPAREN { $$ = this.Call($1, Arguments($3), true); }
    | UNIOP term { $$ = this.Call($1, [$2], false); }
    | FILETEST term { $$ = new PerlUnary($1.Text, $2) { Line = $1.Line }; }
    | LSTOP listexpr { $$ = this.Call($1, Items($2), false); }
    | RETURN listexpr { $$ = new PerlJump("return", null, $2) { Line = $1.Line }; }
    | LOOPEX term { $$ = new PerlJump($1.Name, null, $2) { Line = $1.Line }; }
    | PRINTOP printargs { $$ = this.Print($1, $2, false); }
    | PRINTPAREN LPAREN printparen RPAREN { $$ = this.Print($1, $3, true); }
    | SORTOP sortargs { $$ = this.ListWithBlock($1, $2, false); }
    | SORTPAREN LPAREN sortparen RPAREN { $$ = this.ListWithBlock($1, $3, true); }
    | MAPOP mapargs { $$ = this.ListWithBlock($1, $2, false); }
    | MAPPAREN LPAREN mapparen RPAREN { $$ = this.ListWithBlock($1, $3, true); }
    | BLOCKSUB { this.EnterUnit(""); } block { $$ = this.BlockArgument($3); } optlistexpr { $$ = BlockCall($1, (PerlExpr)$4!, $5); }
    | INDIRMETH optlistexpr { $$ = new PerlMethodCall(this.Invocant($1), $1.Name, null, Items($2)) { Line = $1.Line }; }
    | INDIRPAREN LPAREN optexpr RPAREN { $$ = new PerlMethodCall(this.Invocant($1), $1.Name, null, Arguments($3)) { Line = $1.Line, Parenthesized = true }; }
    | DOBLOCK block { $$ = new PerlDoBlock($2) { Line = $1.Line }; }
    | EVALBLOCK block { $$ = new PerlEvalBlock($2) { Line = $1.Line }; }
    | ANONSUB subdef { $$ = this.AnonSub($1, $2); }
    ;

castinner: block { $$ = DerefBlock($1); }
         | SCALAR { $$ = this.Variable('$', $1); }
         | CAST castinner { $$ = this.InnerCast($1, $2); }
         ;

printargs: handle optlistexpr { $$ = new SortArguments(null, $1, Items($2)); }
         | optlistexpr { $$ = new SortArguments(null, null, Items($1)); }
         ;

printparen: handle optexpr { $$ = new SortArguments(null, $1, Arguments($2)); }
          | optexpr { $$ = new SortArguments(null, null, Arguments($1)); }
          ;

handle: HANDLEWORD
      | HANDLEVAR { $$ = this.Variable('$', $1); }
      | block { $$ = new PerlDoBlock($1) { Line = $1.Line }; }
      ;

sortargs: block optlistexpr { $$ = new SortArguments($1, null, Items($2)); }
        | SORTHANDLE optlistexpr { $$ = new SortArguments(null, this.SortHandle($1), Items($2)); }
        | optlistexpr { $$ = new SortArguments(null, null, Items($1)); }
        ;

sortparen: block optexpr { $$ = new SortArguments($1, null, Arguments($2)); }
         | SORTHANDLE optexpr { $$ = new SortArguments(null, this.SortHandle($1), Arguments($2)); }
         | optexpr { $$ = new SortArguments(null, null, Arguments($1)); }
         ;

mapargs: block optlistexpr { $$ = new SortArguments($1, null, Items($2)); }
       | optlistexpr { $$ = new SortArguments(null, null, Items($1)); }
       ;

mapparen: block optexpr { $$ = new SortArguments($1, null, Arguments($2)); }
        | optexpr { $$ = new SortArguments(null, null, Arguments($1)); }
        ;
