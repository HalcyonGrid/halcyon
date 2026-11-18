// Token types of the LSL AST, with the numbers LSL.g (ANTLR 3) gave them: the semantic passes
// and the emitter test them, and syntax errors name them (brief 22). Copied from the last generated
// LSLParser.cs when LSL.g was removed; Lsl.g4's tokens are mapped onto these by name.
namespace Halcyon.Phlox.Compiler
{
    public static class LslTokens
    {
        public const int EOF = -1;
        public const int ASSIGN_EQ = 4;
        public const int COMMA = 5;
        public const int COMMENT_BLOCK = 6;
        public const int COMMENT_SINGLE = 7;
        public const int DO_WHILE_STMT = 8;
        public const int ELIST = 9;
        public const int ELSE_PART = 10;
        public const int ESC_SEQ = 11;
        public const int EVENT_DEF = 12;
        public const int EXPONENT = 13;
        public const int EXPR = 14;
        public const int FLOAT_LITERAL = 15;
        public const int FOR_STMT = 16;
        public const int FUNC_BLOCK = 17;
        public const int GT = 18;
        public const int ID = 19;
        public const int IF_STMT = 20;
        public const int INDEX = 21;
        public const int INTEGER_LITERAL = 22;
        public const int JUMP_STMT = 23;
        public const int LABEL = 24;
        public const int LIST_LITERAL = 25;
        public const int LPAREN = 26;
        public const int LT = 27;
        public const int METHOD_CALL = 28;
        public const int METHOD_DEF = 29;
        public const int MINUS = 30;
        public const int NEWLINE = 31;
        public const int PARAM_DECL = 32;
        public const int POST_DECREMENT = 33;
        public const int POST_INCREMENT = 34;
        public const int PRE_DECREMENT = 35;
        public const int PRE_INCREMENT = 36;
        public const int RETURN_STMT = 37;
        public const int ROTATION_LITERAL = 38;
        public const int RPAREN = 39;
        public const int SEMI = 40;
        public const int STATE_BLOCK = 41;
        public const int STATE_CHG = 42;
        public const int STATE_DEF = 43;
        public const int STRING_LITERAL = 44;
        public const int SUBSCRIPT = 45;
        public const int TYPE = 46;
        public const int TYPE_CAST = 47;
        public const int UNARY_BIT_NOT = 48;
        public const int UNARY_BOOL_NOT = 49;
        public const int UNARY_MINUS = 50;
        public const int VAR_DECL = 51;
        public const int VECTOR_LITERAL = 52;
        public const int WHILE_STMT = 53;
        public const int WS = 54;

        /// <summary>Display names by type, as in error messages: LSL.g's token names, quoted literals for its implicit tokens.</summary>
        public static readonly string[] Names = new string[] {
            "<invalid>", "<EOR>", "<DOWN>", "<UP>", "ASSIGN_EQ", "COMMA", "COMMENT_BLOCK", "COMMENT_SINGLE",
            "DO_WHILE_STMT", "ELIST", "ELSE_PART", "ESC_SEQ", "EVENT_DEF", "EXPONENT", "EXPR", "FLOAT_LITERAL",
            "FOR_STMT", "FUNC_BLOCK", "GT", "ID", "IF_STMT", "INDEX", "INTEGER_LITERAL", "JUMP_STMT",
            "LABEL", "LIST_LITERAL", "LPAREN", "LT", "METHOD_CALL", "METHOD_DEF", "MINUS", "NEWLINE",
            "PARAM_DECL", "POST_DECREMENT", "POST_INCREMENT", "PRE_DECREMENT", "PRE_INCREMENT", "RETURN_STMT", "ROTATION_LITERAL", "RPAREN",
            "SEMI", "STATE_BLOCK", "STATE_CHG", "STATE_DEF", "STRING_LITERAL", "SUBSCRIPT", "TYPE", "TYPE_CAST",
            "UNARY_BIT_NOT", "UNARY_BOOL_NOT", "UNARY_MINUS", "VAR_DECL", "VECTOR_LITERAL", "WHILE_STMT", "WS", "'!'",
            "'!='", "'%'", "'%='", "'&&'", "'&'", "'*'", "'*='", "'+'",
            "'++'", "'+='", "'--'", "'-='", "'.'", "'/'", "'/='", "'<<'",
            "'<<='", "'<='", "'=='", "'>='", "'>>'", "'>>='", "'@'", "'['",
            "']'", "'^'", "'default'", "'do'", "'else'", "'for'", "'if'", "'jump'",
            "'return'", "'state'", "'while'", "'{'", "'|'", "'||'", "'}'", "'~'",
        };
    }
}
