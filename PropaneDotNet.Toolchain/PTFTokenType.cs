namespace PropaneDotNet.Toolchain
{
    internal enum PTFTokenType : byte
    {
        // Keywords
        KeywordGlobal,
        KeywordConstant,
        KeywordFunction,
        KeywordStruct,
        KeywordImport,
        KeywordStack,
        KeywordReturns,
        KeywordParam,
        KeywordPack,
        KeywordDef,
        KeywordEnd,
        KeywordNull,
        KeywordNaN,
        KeywordInf,
        KeywordNInt,
        KeywordNUint,

        // Instructions
        OpNoop,

        OpSet,
        OpConv,

        OpNot,
        OpNeg,
        OpMul,
        OpDiv,
        OpMod,
        OpAdd,
        OpSub,
        OpLsh,
        OpRsh,
        OpAnd,
        OpXor,
        OpOr,

        OpPadd,
        OpPsub,
        OpPdif,

        OpCeq,
        OpCne,
        OpCgt,
        OpCge,
        OpClt,
        OpCle,
        OpCze,
        OpCnz,

        OpBr,
        OpBeq,
        OpBne,
        OpBgt,
        OpBge,
        OpBlt,
        OpBle,
        OpBze,
        OpBnz,

        OpSw,

        OpCall,
        OpCallv,
        OpRet,
        OpRetv,

        OpDump,

        // Special characters
        LBrace,
        RBrace,
        LBracket,
        RBracket,
        LParen,
        RParen,
        Deref,
        Asterisk,
        Ampersand,
        Exclamation,
        Circumflex,
        Colon,
        Comma,
        Period,

        Identifier,
        Literal,

        Eof,
        Invalid,
    }
}