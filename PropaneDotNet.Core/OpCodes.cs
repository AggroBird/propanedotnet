namespace PropaneDotNet.Core
{
    public enum OpCode : byte
    {
        Noop,

        Set,
        Conv,

        Not,
        Neg,
        Mul,
        Div,
        Mod,
        Add,
        Sub,
        Lsh,
        Rsh,
        And,
        Xor,
        Or,

        Padd,
        Psub,
        Pdif,

        Ceq,
        Cne,
        Cgt,
        Cge,
        Clt,
        Cle,
        Cze,
        Cnz,

        Br,
        Beq,
        Bne,
        Bgt,
        Bge,
        Blt,
        Ble,
        Bze,
        Bnz,

        Sw,

        Call,
        Callv,
        Ret,
        Retv,

        Dump,
    }
}