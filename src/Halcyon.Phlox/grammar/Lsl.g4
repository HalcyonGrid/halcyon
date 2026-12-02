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

	private bool IsNotVector() => IsNotVector(1);

	/// <summary>Whether the operand starting <paramref name="at"/> tokens ahead is not a vector literal or a negated one.</summary>
	private bool IsNotVector(int at)
	{
		IToken tok1 = TokenStream.LT(at);
		IToken tok2 = TokenStream.LT(at + 1);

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

@lexer::members
{
	/// <summary>Where lexer errors go; set by the front end.</summary>
	internal SyntaxErrorReporter Errors;

	// The ERR_ rules match what ANTLR 3's lexer committed to and then failed on, where longest
	// match would quietly lex something else ("0x;" was an error, not 0 then x). Each is
	// reported as ANTLR 3 reported it, at the character where it failed, and the lexer goes on
	// where ANTLR 3's went on: after that character.
	public override IToken NextToken()
	{
		while (true)
		{
			IToken token = base.NextToken();
			switch (token.Type)
			{
				case ERR_HEX:
				case ERR_EXPONENT:
					// ANTLR 3 consumed the character it failed on as its recovery.
					Fail(token, End(token), "required (...)+ loop did not match anything at character ");
					if (InputStream.LA(1) != IntStreamConstants.EOF) Interpreter.Consume((ICharStream)InputStream);
					continue;
				case ERR_ESCAPE:
					Fail(token, BeforeLast(token), "mismatched character ", " expecting set ");
					continue;
				case ERR_LINE_COMMENT:
					Fail(token, BeforeLast(token), "mismatched character ", " expecting '<EOF>'");
					continue;
				case ERR_STRING:
					Fail(token, End(token), "mismatched character ", " expecting '\"'");
					continue;
				case ERR_ESCAPE_EOF:
					Fail(token, End(token), "mismatched character ", " expecting set ");
					continue;
				case ERR_COMMENT:
					Fail(token, End(token), "mismatched character ", token.Text.EndsWith("*") ? " expecting '/'" : " expecting '*'");
					continue;
				default:
					return token;
			}
		}
	}

	/// <summary>A character no token can start with.</summary>
	public override void NotifyListeners(LexerNoViableAltException e)
	{
		Errors.Report(TokenStartLine, TokenStartColumn, "no viable alternative at character " + Display(InputStream.LA(1)));
	}

	private struct Position
	{
		public int Line, Column, Index;
	}

	private Position End(IToken token)
	{
		var p = new Position { Line = token.Line, Column = token.Column, Index = token.StopIndex + 1 };
		foreach (char c in token.Text)
		{
			if (c == '\n') { p.Line++; p.Column = 0; }
			else p.Column++;
		}
		return p;
	}

	private Position BeforeLast(IToken token)
	{
		var p = new Position { Line = token.Line, Column = token.Column, Index = token.StopIndex };
		for (int i = 0; i < token.Text.Length - 1; i++)
		{
			if (token.Text[i] == '\n') { p.Line++; p.Column = 0; }
			else p.Column++;
		}
		return p;
	}

	/// <summary>At the end of the token, the failing character is the next one in the input; before its last, it is that last one.</summary>
	private void Fail(IToken token, Position at, string before, string after = "")
	{
		int c = at.Index > token.StopIndex ? InputStream.LA(1) : token.Text[token.Text.Length - 1];
		Errors.Report(at.Line, at.Column, before + Display(c) + after);
	}

	/// <summary>ANTLR 3's getCharErrorDisplay.</summary>
	private static string Display(int c)
	{
		switch (c)
		{
			case IntStreamConstants.EOF: return "'<EOF>'";
			case '\n': return "'\\n'";
			case '\t': return "'\\t'";
			case '\r': return "'\\r'";
			default: return "'" + char.ConvertFromUtf32(c) + "'";
		}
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

// LSL.g decided whether to take '>' or '>=' as an operator by trying to parse the operator and
// its operand (a syntactic predicate, since '>' can also end a vector), and that trial included
// IsNotVector; '<' and '<=' it took on sight. Hence IsNotVector(2) here, in the prediction.
relationalOp
	:	'<'
	|	{GTNotDisabled() && IsNotVector(2)}? '>'
	|	'<='
	|	{GTNotDisabled() && IsNotVector(2)}? '>='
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

// LSL has four escapes (\t \n \" \\); for any other character the backslash is dropped,
// as in Second Life. Phlox also gives \r its C meaning. See ADR phlox/0009 and
// BytecodeGenerator.UnescapeStringChars, which does the translation.
fragment
ESC_SEQ
	:	'\\' .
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

// What ANTLR 3's lexer started and could not finish; see NextToken. Each only wins the
// longest match when the real token cannot be completed.
ERR_HEX : '0x' ;
ERR_EXPONENT
	:	[0-9]+ ('.' [0-9]*)? [eE] [+-]?
	|	'.' [0-9]+ [eE] [+-]?
	;
ERR_ESCAPE : '"' ( ESC_SEQ | ~[\\"] )* '\\' ~[tn"\\] ;
ERR_ESCAPE_EOF : '"' ( ESC_SEQ | ~[\\"] )* '\\' EOF ;
ERR_STRING : '"' ( ESC_SEQ | ~[\\"] )* EOF ;
ERR_COMMENT : '/*' ( ~'*' | '*'+ ~[*/] )* '*'* EOF ;
ERR_LINE_COMMENT : '//' ~[\n\r]* '\r' ~'\n' ;
