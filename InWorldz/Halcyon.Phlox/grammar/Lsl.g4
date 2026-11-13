// The LSL grammar for ANTLR 4 (brief 22, ADR phlox/0007).
//
// It mirrors LSL.g rule for rule: LslAstBuilder turns each rule's parse tree into the AST
// LSL.g's rewrite rules build, and a rule's token span becomes its AST node's token
// boundaries, which the semantic passes quote in messages. Keep rule names, alternative order
// and the expression chain as they are; LL(*) chooses as ANTLR 3's backtracking did only
// because the alternatives are in the same order.
//
// Not carried over: the NEWLINE and COMMENT_* alternatives of globalStmt, stateBlockContent
// and funcBlockContent. NEWLINE was a fragment the lexer never emitted and comments are on the
// hidden channel, so the parser could never match them.
grammar Lsl;

@parser::members
{
	// LSL.g turned '>' and '>=' off while it parsed a vector or rotation literal, with a flag
	// set on entry to the literal's rule and cleared on exit, so a nested literal clears it for
	// the rest of the outer one. The same flag, set and cleared at the same points.
	bool GTDisabled = false;

	private bool IsNotVector()
	{
		IToken tok1 = TokenStream.LT(1);
		IToken tok2 = TokenStream.LT(2);

		//"standard vector" case
		if (tok1 != null && tok1.Type == LT)
		{
			return false;
		}

		//"negative vector" case
		if (tok2 != null && tok2.Type == LT && tok1.Type == MINUS)
		{
			return false;
		}

		return true;
	}

	private bool GTNotDisabled()
	{
		return !GTDisabled;
	}
}

prog
	:	globalStmt+ EOF
	;

globalStmt
	:	varDecl
	|	funcDef
	|	stateDef
	;

stateDef
	:	'state' ID stateBlock
	|	'default' stateBlock
	;

stateBlock
	:	'{' stateBlockContent* '}'
	;

stateBlockContent
	:	eventDef
	;

funcDef
	:	TYPE? ID LPAREN paramList? RPAREN funcBlock
	;

funcBlock
	:	'{' funcBlockContent* '}'
	;

statement
	:	funcBlock
	|	funcBlockContent
	;

exprStatement
	:	SEMI
	|	expression SEMI
	;

label
	:	'@' ID
	;

funcBlockContent
	:	SEMI																					# EmptyStatement
	|	LPAREN? lhs ('.' subscript=ID)? t=('=' | '+=' | '-=' | '*=' | '/=' | '%=' | '<<=' | '>>=') expression RPAREN? SEMI	# AssignStatement
	|	'if' '(' expression ')' s=statement ('else' e=statement)?								# IfStatement
	|	'while' '(' expression ')' statement													# WhileStatement
	|	'for' '(' init=exprStatement cond=exprStatement loop=expression? ')' statement			# ForStatement
	|	'do' statement 'while' '(' expression ')' SEMI											# DoWhileStatement
	|	varDecl																					# DeclarationStatement
	|	funcCall																				# CallStatement
	|	'++' ID ('.' subscript=ID)? SEMI														# PreIncrementStatement
	|	'--' ID ('.' subscript=ID)? SEMI														# PreDecrementStatement
	|	ID ('.' subscript=ID)? '++' SEMI														# PostIncrementStatement
	|	ID ('.' subscript=ID)? '--' SEMI														# PostDecrementStatement
	|	'return' expression? SEMI																# ReturnStatement
	|	'state' (ID | 'default') SEMI															# StateChangeStatement
	|	label SEMI																				# LabelStatement
	|	'jump' ID SEMI																			# JumpStatement
	|	funcBlock																				# BlockStatement
	;

lhs
	:	ID
	;

funcCall
	:	ID '(' callParamList ')' SEMI
	;

eventDef
	:	ID LPAREN paramList? RPAREN funcBlock
	;

paramList
	:	paramDecl (',' paramDecl)*
	;

paramDecl
	:	TYPE ID
	;

varDecl
	:	TYPE ID ('=' expression)? SEMI
	;

callParamList
	:	expr (',' expr)*
	|
	;

expression
	:	expr
	;

expr
	:	assignmentExpression
	;

assignmentExpression
	:	booleanExpression (op+=('=' | '+=' | '-=' | '*=' | '/=' | '%=' | '<<=' | '>>=') assignmentExpression)*
	;

booleanExpression
	:	bitwiseExpression (op+=('||' | '&&') bitwiseExpression)*
	;

bitwiseExpression
	:	equalityExpression (op+=('|' | '&' | '^') equalityExpression)*
	;

equalityExpression
	:	relationalExpression (op+=('!=' | '==') relationalExpression)*
	;

relationalExpression
	:	binaryBitwiseExpression (relationalOp {IsNotVector()}? binaryBitwiseExpression)*
	;

relationalOp
	:	'<'
	|	{GTNotDisabled()}? '>'
	|	'<='
	|	{GTNotDisabled()}? '>='
	;

binaryBitwiseExpression
	:	additiveExpression (op+=('<<' | '>>') additiveExpression)*
	;

additiveExpression
	:	multiplicativeExpression (op+=('+' | '-') multiplicativeExpression)*
	;

multiplicativeExpression
	:	unaryExpression (op+=('*' | '/' | '%') unaryExpression)*
	;

unaryExpression
	:	op='-' unaryExpression
	|	op='!' unaryExpression
	|	op='~' unaryExpression
	|	typeCastExpression
	;

typeCastExpression
	:	LPAREN TYPE RPAREN unaryExpression
	|	preIncDecExpression
	;

preIncDecExpression
	:	op='++' postfixExpression
	|	op='--' postfixExpression
	|	postfixExpression
	;

postfixExpression
	:	primary postfixOperation*
	;

postfixOperation
	:	'(' callParamList ')'
	|	'++'
	|	'--'
	|	'.' ID
	;

primary
	:	STRING_LITERAL
	|	INTEGER_LITERAL
	|	FLOAT_LITERAL
	|	vecLiteral
	|	listLiteral
	|	rotLiteral
	|	ID
	|	'(' expression ')'
	;

vecLiteral
@init { GTDisabled = true; }
	:	LT expr ',' expr ',' expr GT
	;
	finally
	{
		GTDisabled = false;
	}

rotLiteral
@init { GTDisabled = true; }
	:	LT expr ',' expr ',' expr ',' expr GT
	;
	finally
	{
		GTDisabled = false;
	}

listLiteral
	:	'[' listContents ']'
	;

listContents
	:	expr (',' expr)*
	|
	;

ASSIGN_EQ : '=' ;
COMMA : ',' ;

TYPE
	:	'integer' | 'float' | 'key' | 'vector' | 'rotation' | 'string' | 'list'
	;

ID
	:	[a-zA-Z_] [a-zA-Z_0-9]*
	;

WS
	:	(	'\t'
		|	' '
		|	'\r' '\n'
		|	'\r'
		|	'\n'
		)
		-> channel(HIDDEN)
	;

SEMI : ';' ;
LT : '<' ;
GT : '>' ;
MINUS : '-' ;
LPAREN : '(' ;
RPAREN : ')' ;

COMMENT_SINGLE
	:	'//' ~[\n\r]* '\r'? ('\n' | EOF) -> channel(HIDDEN)
	;

COMMENT_BLOCK
	:	'/*' .*? '*/' -> channel(HIDDEN)
	;

STRING_LITERAL
	:	'"' ( ESC_SEQ | ~[\\"] )* '"'
	;

fragment
ESC_SEQ
	:	'\\' [tn"\\]
	;

INTEGER_LITERAL
	:	[0-9]+
	|	'0x' [0-9a-fA-F]+
	;

FLOAT_LITERAL
	:	[0-9]+ '.' [0-9]* EXPONENT?
	|	'.' [0-9]+ EXPONENT?
	|	[0-9]+ EXPONENT
	;

fragment
EXPONENT
	:	[eE] [+-]? [0-9]+
	;
