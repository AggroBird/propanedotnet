using PropaneDotNet.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Toolchain
{
    internal unsafe sealed class PTFParser : PropaneGenerator
    {
        private readonly struct TokenString(string str, PTFTokenType tokenType)
        {
            public readonly string str = str;
            public readonly PTFTokenType type = tokenType;

            public override string ToString() => str;
        }
        private static readonly TokenString[] tokenStrings =
        [
            new("global", PTFTokenType.KeywordGlobal),
            new("constant", PTFTokenType.KeywordConstant),
            new("function", PTFTokenType.KeywordFunction),
            new("struct", PTFTokenType.KeywordStruct),
            new("import", PTFTokenType.KeywordImport),
            new("stack", PTFTokenType.KeywordStack),
            new("returns", PTFTokenType.KeywordReturns),
            new("param", PTFTokenType.KeywordParam),
            new("pack", PTFTokenType.KeywordPack),
            new("def", PTFTokenType.KeywordDef),
            new("end", PTFTokenType.KeywordEnd),
            new("null", PTFTokenType.KeywordNull),
            new("nan", PTFTokenType.KeywordNaN),
            new("inf", PTFTokenType.KeywordInf),
            new("nint", PTFTokenType.KeywordNInt),
            new("nuint", PTFTokenType.KeywordNUint),

            new("noop", PTFTokenType.OpNoop),
            new("set", PTFTokenType.OpSet),
            new("conv", PTFTokenType.OpConv),
            new("not", PTFTokenType.OpNot),
            new("neg", PTFTokenType.OpNeg),
            new("mul", PTFTokenType.OpMul),
            new("div", PTFTokenType.OpDiv),
            new("mod", PTFTokenType.OpMod),
            new("add", PTFTokenType.OpAdd),
            new("sub", PTFTokenType.OpSub),
            new("lsh", PTFTokenType.OpLsh),
            new("rsh", PTFTokenType.OpRsh),
            new("and", PTFTokenType.OpAnd),
            new("xor", PTFTokenType.OpXor),
            new("or", PTFTokenType.OpOr),
            new("padd", PTFTokenType.OpPadd),
            new("psub", PTFTokenType.OpPsub),
            new("pdif", PTFTokenType.OpPdif),
            new("ceq", PTFTokenType.OpCeq),
            new("cne", PTFTokenType.OpCne),
            new("cgt", PTFTokenType.OpCgt),
            new("cge", PTFTokenType.OpCge),
            new("clt", PTFTokenType.OpClt),
            new("cle", PTFTokenType.OpCle),
            new("cze", PTFTokenType.OpCze),
            new("cnz", PTFTokenType.OpCnz),
            new("br", PTFTokenType.OpBr),
            new("beq", PTFTokenType.OpBeq),
            new("bne", PTFTokenType.OpBne),
            new("bgt", PTFTokenType.OpBgt),
            new("bge", PTFTokenType.OpBge),
            new("blt", PTFTokenType.OpBlt),
            new("ble", PTFTokenType.OpBle),
            new("bze", PTFTokenType.OpBze),
            new("bnz", PTFTokenType.OpBnz),
            new("sw", PTFTokenType.OpSw),
            new("call", PTFTokenType.OpCall),
            new("callv", PTFTokenType.OpCallv),
            new("ret", PTFTokenType.OpRet),
            new("retv", PTFTokenType.OpRetv),
            new("dump", PTFTokenType.OpDump),
        ];
        private static readonly byte[] lookupTable = new byte[113]
        {
            0x4A, 0x20, 0x0B, 0x15, 0x4A, 0x4A, 0x4A, 0x01,
            0x4A, 0x0D, 0x1F, 0x02, 0x4A, 0x1C, 0x2E, 0x4A,
            0x4A, 0x4A, 0x1E, 0x4A, 0x4A, 0x25, 0x4A, 0x1B,
            0x4A, 0x4A, 0x4A, 0x4A, 0x10, 0x4A, 0x14, 0x16,
            0x05, 0x4A, 0x04, 0x4A, 0x4A, 0x4A, 0x4A, 0x4A,
            0x4A, 0x0A, 0x30, 0x09, 0x4A, 0x00, 0x4A, 0x06,
            0x4A, 0x27, 0x2C, 0x4A, 0x32, 0x4A, 0x4A, 0x4A,
            0x33, 0x23, 0x4A, 0x29, 0x36, 0x4A, 0x4A, 0x4A,
            0x4A, 0x0F, 0x07, 0x11, 0x4A, 0x2D, 0x34, 0x4A,
            0x13, 0x4A, 0x12, 0x1D, 0x24, 0x19, 0x4A, 0x4A,
            0x37, 0x35, 0x4A, 0x31, 0x2B, 0x4A, 0x18, 0x2A,
            0x08, 0x03, 0x28, 0x22, 0x4A, 0x17, 0x1A, 0x4A,
            0x21, 0x2F, 0x4A, 0x4A, 0x4A, 0x4A, 0x4A, 0x4A,
            0x26, 0x4A, 0x4A, 0x4A, 0x4A, 0x38, 0x0E, 0x0C,
            0x4A,
        };
        private const ulong LookupHash = 12791240119903212259;

        private enum CommentType
        {
            None,
            Single,
            Multi,
        }

        private readonly unsafe struct PTFToken(PTFTokenType type, char* ptr, int len, int lineNumber) : IEquatable<PTFToken>
        {
            public readonly PTFTokenType type = type;
            public readonly char* ptr = ptr;
            public readonly int len = len;
            public readonly int lineNumber = lineNumber;

            public bool Equals(PTFToken other)
            {
                return AsSpan().SequenceEqual(other.AsSpan());
            }
            public override bool Equals([NotNullWhen(true)] object? obj)
            {
                return obj is PTFToken other && Equals(other);
            }
            public override int GetHashCode() => string.GetHashCode(AsSpan());

            public override string ToString()
            {
                if (type == PTFTokenType.Eof)
                {
                    return "EOF";
                }
                else if (ptr == null || len == 0)
                {
                    return "???";
                }
                else
                {
                    return new(ptr, 0, len);
                }
            }
            public ReadOnlySpan<char> AsSpan() => new(ptr, len);
        }


        public PTFParser(ReadOnlySpan<char> text, ReadOnlySpan<PropaneIntermediate> import) : base(name: string.Empty, import: import)
        {
            fixed (char* textPtr = text)
            {
                ptr = textPtr;
                end = ptr + text.Length;

                try
                {
                    while (true)
                    {
                        PTFToken next = Pop();
                        switch (next.type)
                        {
                            case PTFTokenType.Eof:
                                return;

                            case PTFTokenType.KeywordStruct:
                                ParseStruct();
                                break;

                            case PTFTokenType.KeywordFunction:
                                ParseFunction(false);
                                break;

                            case PTFTokenType.KeywordGlobal:
                                ParseGlobalBlock(false);
                                break;

                            case PTFTokenType.KeywordConstant:
                                ParseGlobalBlock(true);
                                break;

                            case PTFTokenType.KeywordImport:
                                Pop(PTFTokenType.KeywordFunction);
                                ParseFunction(true);
                                break;

                            default:
                                throw new Exception($"Unexpected token: '{next}'");
                        }
                    }
                }
                catch (Exception ex)
                {
                    throw new Exception($"{ex.Message} (line {currentLineNumber})", ex);
                }
            }
        }

        private void ParseStruct()
        {
            TypeIndex index = DeclareType(MakeIdentifier(Pop(PTFTokenType.Identifier)));
            uint desiredPack = 0;
            if (Peek().type == PTFTokenType.KeywordPack)
            {
                Pop();
                desiredPack = ParseUInt();
            }
            if (Peek().type == PTFTokenType.KeywordDef)
            {
                Pop();
                TypeWriter typeWriter = DefineType(index, desiredPack);
                while (true)
                {
                    PTFToken next = Peek();
                    if (next.type == PTFTokenType.KeywordEnd)
                    {
                        Pop();
                        typeWriter.Dispose();
                        break;
                    }
                    if (next.type == PTFTokenType.Identifier || next.type == PTFTokenType.KeywordNInt || next.type == PTFTokenType.KeywordNUint)
                    {
                        typeWriter.DeclareField(ParseType(), MakeIdentifier(Pop(PTFTokenType.Identifier)));
                    }
                    else
                    {
                        break;
                    }
                }
            }
            else if (desiredPack != 0)
            {
                throw new Exception($"Packing can only be applied to type definitions");
            }
        }
        private void ParseFunction(bool import)
        {
            namedParameters.Clear();
            numberedParameters.Clear();
            namedVariables.Clear();
            numberedVariables.Clear();
            namedLabels.Clear();

            PTFToken name = Pop(PTFTokenType.Identifier);
            TypeIndex returnType = TypeIndex.Void;
            if (Peek().type == PTFTokenType.KeywordReturns)
            {
                Pop();
                returnType = ParseType();
            }
            ReadOnlySpan<TypeIndex> types = [];
            if (Peek().type == PTFTokenType.KeywordParam)
            {
                Pop();
                types = ParseVariableBlock(null);
            }
            SignatureIndex signature = MakeSignature(returnType, types);
            FunctionIndex index = import ? ImportFunction(name.AsSpan(), signature) : DeclareFunction(name.AsSpan(), signature);
            PTFToken next = Peek();
            if (next.type == PTFTokenType.KeywordDef)
            {
                if (import)
                {
                    throw new Exception($"Unexpected token: '{next}'");
                }
                Pop();
                FunctionWriter writer = DefineFunction(index);
                while (true)
                {
                    next = Pop();
                    switch (next.type)
                    {
                        case PTFTokenType.KeywordStack:
                        {
                            ParseVariableBlock(writer);
                        }
                        break;

                        case PTFTokenType.KeywordEnd:
                            writer.Dispose();
                            return;

                        case PTFTokenType.OpNoop:
                            writer.WriteNoop();
                            break;

                        case PTFTokenType.OpSet: writer.WriteSet(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpConv: writer.WriteConv(ParseArgument(writer), ParseArgument(writer)); break;

                        case PTFTokenType.OpNot: writer.WriteNot(ParseArgument(writer)); break;
                        case PTFTokenType.OpNeg: writer.WriteNeg(ParseArgument(writer)); break;

                        case PTFTokenType.OpMul: writer.WriteMul(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpDiv: writer.WriteDiv(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpMod: writer.WriteMod(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpAdd: writer.WriteAdd(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpSub: writer.WriteSub(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpLsh: writer.WriteLsh(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpRsh: writer.WriteRsh(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpAnd: writer.WriteAnd(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpXor: writer.WriteXor(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpOr: writer.WriteOr(ParseArgument(writer), ParseArgument(writer)); break;

                        case PTFTokenType.OpPadd: writer.WritePadd(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpPsub: writer.WritePsub(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpPdif: writer.WritePdif(ParseArgument(writer), ParseArgument(writer)); break;

                        case PTFTokenType.OpCeq: writer.WriteCeq(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpCne: writer.WriteCne(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpCgt: writer.WriteCgt(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpCge: writer.WriteCge(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpClt: writer.WriteClt(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpCle: writer.WriteCle(ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpCze: writer.WriteCze(ParseArgument(writer)); break;
                        case PTFTokenType.OpCnz: writer.WriteCnz(ParseArgument(writer)); break;

                        case PTFTokenType.OpBr: writer.WriteBr(ParseLabelIndex(writer)); break;
                        case PTFTokenType.OpBeq: writer.WriteBeq(ParseLabelIndex(writer), ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpBne: writer.WriteBne(ParseLabelIndex(writer), ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpBgt: writer.WriteBgt(ParseLabelIndex(writer), ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpBge: writer.WriteBge(ParseLabelIndex(writer), ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpBlt: writer.WriteBlt(ParseLabelIndex(writer), ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpBle: writer.WriteBle(ParseLabelIndex(writer), ParseArgument(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpBze: writer.WriteBze(ParseLabelIndex(writer), ParseArgument(writer)); break;
                        case PTFTokenType.OpBnz: writer.WriteBnz(ParseLabelIndex(writer), ParseArgument(writer)); break;

                        case PTFTokenType.OpSw:
                        {
                            Argument arg = ParseArgument(writer);
                            indexBuffer.Clear();
                            while (true)
                            {
                                next = Peek();
                                if (next.type != PTFTokenType.Identifier || PeekNext().type == PTFTokenType.Colon)
                                {
                                    break;
                                }
                                indexBuffer.Add((uint)ParseLabelIndex(writer));
                            }
                            writer.WriteSw(arg, MemoryMarshal.Cast<uint, LabelIndex>(indexBuffer.AsSpan()));
                        }
                        break;

                        case PTFTokenType.OpCall: writer.WriteCall(ParseFunctionIndex(), ParseArguments(writer)); break;
                        case PTFTokenType.OpCallv: writer.WriteCallv(ParseArgument(writer), ParseArguments(writer)); break;
                        case PTFTokenType.OpRet: writer.WriteRet(); break;
                        case PTFTokenType.OpRetv: writer.WriteRetv(ParseArgument(writer)); break;

                        case PTFTokenType.OpDump: writer.WriteDump(ParseArgument(writer)); break;

                        case PTFTokenType.Identifier:
                            if (Peek().type != PTFTokenType.Colon)
                            {
                                throw new Exception($"Unexpected token: '{next}'");
                            }
                            Pop();
                            if (!namedLabels.TryGetValue(next, out LabelIndex label))
                            {
                                namedLabels[next] = label = writer.DeclareLabel(next.AsSpan());
                            }
                            writer.WriteLabel(label);
                            break;

                        default:
                            throw new Exception($"Unexpected token: '{next}'");
                    }
                }
            }
        }

        private void ParseGlobalBlock(bool constant)
        {
            while (true)
            {
                PTFToken next = Peek();
                if (next.type == PTFTokenType.KeywordEnd)
                {
                    Pop();
                    break;
                }
                TypeIndex type = ParseType();
                PTFToken name = Pop(PTFTokenType.Identifier);
                GlobalIndex index = DeclareGlobal(name.AsSpan(), type, constant);
                if (Peek().type == PTFTokenType.KeywordDef)
                {
                    Pop();
                    DefineGlobal(index, ParseArguments(null));
                    Pop(PTFTokenType.KeywordEnd);
                }
            }
        }
        private ReadOnlySpan<Argument> ParseArguments(FunctionWriter? writer)
        {
            arguments.Clear();
            while (true)
            {
                PTFToken next = Peek();
                if (next.type == PTFTokenType.KeywordNull)
                {
                    Pop();
                    arguments.Add(IntPtr.Zero);
                }
                else if (next.type == PTFTokenType.Literal || next.type == PTFTokenType.KeywordNaN || next.type == PTFTokenType.KeywordInf)
                {
                    arguments.Add(ParseConstant());
                }
                else
                {
                    if (next.type < PTFTokenType.LBrace || (next.type == PTFTokenType.Identifier && PeekNext().type == PTFTokenType.Colon))
                    {
                        break;
                    }
                    arguments.Add(ParseArgument(writer));
                }
            }
            return arguments.AsSpan();
        }

        private ReadOnlySpan<TypeIndex> ParseVariableBlock(FunctionWriter? function)
        {
            indexBuffer.Clear();
            while (true)
            {
                PTFToken next = Peek();
                switch (next.type)
                {
                    // <number>: <type>
                    case PTFTokenType.Literal:
                    {
                        uint index = ParseUInt();
                        Pop(PTFTokenType.Colon);
                        TypeIndex type = ParseType();
                        if (function != null)
                        {
                            if (!numberedVariables.TryAdd(index, function.Push(type)))
                            {
                                throw new Exception($"Variable at index {index} has already been defined");
                            }
                        }
                        else
                        {
                            if (!numberedParameters.TryAdd(index, Argument.Param((uint)indexBuffer.Count)))
                            {
                                throw new Exception($"Parameter at index {index} has already been defined");
                            }
                        }
                        indexBuffer.Add((uint)type);
                    }
                    break;

                    // <type> <identifier>
                    case PTFTokenType.KeywordNInt:
                    case PTFTokenType.KeywordNUint:
                    case PTFTokenType.Identifier:
                    {
                        TypeIndex type = ParseType();
                        PTFToken name = Pop(PTFTokenType.Identifier);
                        if (function != null)
                        {
                            if (!namedVariables.TryAdd(name, function.Push(type)))
                            {
                                throw new Exception($"Variable '{name}' has already been defined");
                            }
                        }
                        else
                        {
                            if (!namedParameters.TryAdd(name, Argument.Param((uint)indexBuffer.Count)))
                            {
                                throw new Exception($"Parameter '{name}' has already been defined");
                            }
                        }
                        indexBuffer.Add((uint)type);
                    }
                    break;

                    case PTFTokenType.KeywordEnd:
                        Pop();
                        return MemoryMarshal.Cast<uint, TypeIndex>(indexBuffer.AsSpan());

                    default:
                        throw new Exception($"Unexpected token: '{next}'");
                }
            }
        }

        private TypeIndex ParseType()
        {
            PTFToken identifier = Pop();
            TypeIndex type;
            if (identifier.type == PTFTokenType.KeywordNInt)
            {
                type = BaseTypes.offsetType;
            }
            else if (identifier.type == PTFTokenType.KeywordNUint)
            {
                type = BaseTypes.sizeType;
            }
            else
            {
                if (identifier.type != PTFTokenType.Identifier)
                {
                    throw new Exception($"Unexpected token: '{identifier}' (expected {PTFTokenType.Identifier})");
                }
                IdentifierIndex identifierIndex = MakeIdentifier(identifier);
                if (GetIdentifierType(identifierIndex, out _) != IdentifierType.Type)
                {
                    throw new Exception($"Unknown type identifier: '{identifier}'");
                }
                type = DeclareType(identifierIndex);
            }
            while (true)
            {
                switch (Peek().type)
                {
                    case PTFTokenType.Asterisk:
                        Pop();
                        type = MakePointerType(type);
                        break;
                    case PTFTokenType.LBracket:
                        Pop();
                        type = MakeArrayType(type, ParseSize());
                        Pop(PTFTokenType.RBracket);
                        break;
                    case PTFTokenType.LParen:
                        Pop();
                        if (Peek().type == PTFTokenType.RParen)
                        {
                            type = MakeSignatureType(MakeSignature(type, []));
                            Pop();
                        }
                        else
                        {
                            List<TypeIndex> argTypes = [ParseType()];
                            while (true)
                            {
                                if (Peek().type == PTFTokenType.RParen)
                                {
                                    Pop();
                                    break;
                                }
                                Pop(PTFTokenType.Comma);
                                argTypes.Add(ParseType());
                            }
                            Pop(PTFTokenType.Asterisk);
                            type = MakeSignatureType(MakeSignature(type, argTypes.AsSpan()));
                        }
                        break;
                    default:
                        return type;
                }
            }
        }
        private Argument ParseArgument(FunctionWriter? writer)
        {
            ArgumentPrefix prefix = ArgumentPrefix.None;
            PTFToken next = Peek();
            switch (next.type)
            {
                case PTFTokenType.Asterisk: Pop(); prefix = ArgumentPrefix.Dereference; break;
                case PTFTokenType.Ampersand: Pop(); prefix = ArgumentPrefix.AddressOf; break;
                case PTFTokenType.Exclamation: Pop(); prefix = ArgumentPrefix.SizeOf; break;
            }

            next = Peek();
            Argument result;
            switch (next.type)
            {
                case PTFTokenType.KeywordNull: Pop(); return IntPtr.Zero;
                case PTFTokenType.KeywordNaN:
                case PTFTokenType.KeywordInf:
                case PTFTokenType.Literal: result = ParseConstant(); break;

                case PTFTokenType.KeywordNInt:
                    Pop();
                    if (prefix == ArgumentPrefix.SizeOf)
                    {
                        return Argument.SizeOf(BaseTypes.offsetType);
                    }
                    throw new Exception($"Unexpected token: '{next}'");
                case PTFTokenType.KeywordNUint:
                    Pop();
                    if (prefix == ArgumentPrefix.SizeOf)
                    {
                        return Argument.SizeOf(BaseTypes.sizeType);
                    }
                    throw new Exception($"Unexpected token: '{next}'");

                case PTFTokenType.Identifier:
                {
                    Pop();
                    if (namedVariables.TryGetValue(next, out StackVariableReference stackVariableReference))
                    {
                        result = stackVariableReference;
                    }
                    else if (namedParameters.TryGetValue(next, out ParameterReference parameterReference))
                    {
                        result = parameterReference;
                    }
                    else
                    {
                        IdentifierType identifierType = GetIdentifierType(MakeIdentifier(next), out uint index);
                        if (identifierType == IdentifierType.Global)
                        {
                            result = Argument.Global((GlobalIndex)index);
                        }
                        else if (identifierType == IdentifierType.Function)
                        {
                            result = Argument.Global((FunctionIndex)index);
                        }
                        else if (identifierType == IdentifierType.Type && prefix == ArgumentPrefix.SizeOf)
                        {
                            return Argument.SizeOf((TypeIndex)index);
                        }
                        else
                        {
                            throw new Exception($"Invalid global identifier: '{next}'");
                        }
                    }
                }
                break;

                case PTFTokenType.LBrace:
                {
                    Pop();
                    if (Peek().type == PTFTokenType.Circumflex)
                    {
                        Pop();
                        result = Argument.Retval;
                        Pop(PTFTokenType.RBrace);
                    }
                    else
                    {
                        uint index = ParseUInt();
                        if (numberedVariables.TryGetValue(index, out StackVariableReference stackVariableReference))
                        {
                            result = stackVariableReference;
                        }
                        else
                        {
                            throw new Exception($"Stack variable index out of range");
                        }
                        Pop(PTFTokenType.RBrace);
                    }
                }
                break;

                case PTFTokenType.LParen:
                {
                    Pop();
                    uint index = ParseUInt();
                    if (numberedParameters.TryGetValue(index, out ParameterReference parameterReference))
                    {
                        result = parameterReference;
                    }
                    else
                    {
                        throw new Exception($"Parameter index out of range");
                    }
                    Pop(PTFTokenType.RParen);
                }
                break;

                default:
                    throw new Exception($"Unexpected token: '{next}'");
            }
            result.header.Prefix = prefix;

            next = Peek();
            switch (next.type)
            {
                case PTFTokenType.Period:
                case PTFTokenType.Deref:
                    Pop();
                    TypeIndex declaringType;
                    if (writer == null)
                    {
                        if (next.type == PTFTokenType.Period && result.header.Type == ArgumentType.Global)
                        {
                            result.header.Modifier = ArgumentModifier.DirectField;
                            declaringType = GetGlobalType((GlobalIndex)result.header.Index);
                        }
                        else
                        {
                            throw new Exception("Dereference not valid in this context");
                        }
                    }
                    else
                    {
                        if (next.type == PTFTokenType.Period)
                        {
                            result.header.Modifier = ArgumentModifier.DirectField;
                            declaringType = writer.GetArgumentResultType(result.Base);
                        }
                        else
                        {
                            result.header.Modifier = ArgumentModifier.IndirectField;
                            declaringType = GetUnderlyingType(writer.GetArgumentResultType(result.Base));
                        }
                    }
                    TypeIndex currentType = declaringType;
                    indexBuffer.Clear();
                    while (true)
                    {
                        IdentifierIndex fieldName = MakeIdentifier(Pop(PTFTokenType.Identifier));
                        FieldIndex field = GetField(currentType, fieldName);
                        indexBuffer.Add((uint)field);
                        currentType = GetFieldType(field);

                        if (Peek().type != PTFTokenType.Period)
                        {
                            break;
                        }
                        Pop();
                    }
                    result.literal.offset = MakeOffset(declaringType, MemoryMarshal.Cast<uint, FieldIndex>(indexBuffer.AsSpan()));
                    break;
                case PTFTokenType.LBracket:
                    Pop();
                    result.header.Modifier = ArgumentModifier.Index;
                    result.literal.index = ParseIndex();
                    Pop(PTFTokenType.RBracket);
                    break;
            }

            return result;
        }
        private Constant ParseConstant()
        {
            switch (Peek().type)
            {
                case PTFTokenType.KeywordNull:
                    Pop();
                    return IntPtr.Zero;
                case PTFTokenType.KeywordNaN:
                    Pop();
                    return float.NaN;
                case PTFTokenType.KeywordInf:
                    Pop();
                    return float.PositiveInfinity;
                default:
                    var literal = Pop(PTFTokenType.Literal);
                    if (literal.AsSpan().SequenceEqual(Utility.NegInfKeyword))
                    {
                        return float.NegativeInfinity;
                    }
                    else
                    {
                        return LiteralUtility.ParseConstant(literal.AsSpan());
                    }
            }
        }
        private LabelIndex ParseLabelIndex(FunctionWriter writer)
        {
            PTFToken name = Pop(PTFTokenType.Identifier);
            if (!namedLabels.TryGetValue(name, out LabelIndex label))
            {
                namedLabels[name] = label = writer.DeclareLabel(name.AsSpan());
            }
            return label;
        }
        private FunctionIndex ParseFunctionIndex()
        {
            PTFToken identifier = Pop(PTFTokenType.Identifier);
            IdentifierIndex identiferIndex = MakeIdentifier(identifier);
            IdentifierType identifierType = GetIdentifierType(identiferIndex, out uint index);
            if (identifierType != IdentifierType.Function)
            {
                throw new Exception($"Not a valid function identifier: '{identifier}'");
            }
            return (FunctionIndex)index;
        }

        private uint ParseUInt()
        {
            return uint.Parse(Pop(PTFTokenType.Literal).AsSpan());
        }
        private nuint ParseSize()
        {
            return nuint.Parse(Pop(PTFTokenType.Literal).AsSpan());
        }
        private nint ParseIndex()
        {
            return nint.Parse(Pop(PTFTokenType.Literal).AsSpan());
        }

        private char* ptr;
        private readonly char* end;
        private CommentType commentType = CommentType.None;
        private int currentLineNumber = 1;
        private int parserLineNumber = 1;
        private readonly List<Argument> arguments = new();
        private readonly List<uint> indexBuffer = new();
        private readonly Dictionary<PTFToken, ParameterReference> namedParameters = new();
        private readonly Dictionary<uint, ParameterReference> numberedParameters = new();
        private readonly Dictionary<PTFToken, StackVariableReference> namedVariables = new();
        private readonly Dictionary<uint, StackVariableReference> numberedVariables = new();
        private readonly Dictionary<PTFToken, LabelIndex> namedLabels = new();

        private PTFToken ReadNext()
        {
            PTFToken MakeToken(PTFTokenType tokenType, int length)
            {
                return new PTFToken(tokenType, ptr - length, length, parserLineNumber);
            }

            while (ptr < end)
            {
                char c = *ptr++;

                if (c == '\n')
                {
                    if (commentType == CommentType.Single)
                    {
                        commentType = CommentType.None;
                    }
                    parserLineNumber++;
                    continue;
                }

                if (commentType != CommentType.None)
                {
                    if (commentType == CommentType.Multi && c == '*' && ptr < end && *ptr == '/')
                    {
                        ptr++;
                        commentType = CommentType.None;
                    }
                    continue;
                }

                if (Utility.IsIdentifier(c, false))
                {
                    char* start = ptr - 1;
                    while (ptr < end)
                    {
                        char n = *ptr;
                        if (!Utility.IsIdentifier(n, true))
                        {
                            break;
                        }
                        ptr++;
                    }
                    int length = (int)(ptr - start);
                    if (length <= 8)
                    {
                        ulong hash = 0;
                        for (int i = 0; i < length; i++)
                        {
                            hash |= (byte)start[i];
                            hash <<= 8;
                        }
                        hash ^= LookupHash;
                        hash %= (ulong)lookupTable.Length;
                        PTFTokenType tokenType = (PTFTokenType)lookupTable[hash];
                        if (tokenType != PTFTokenType.Invalid)
                        {
                            if (new Span<char>(start, length).SequenceEqual(tokenStrings[(int)tokenType].str))
                            {
                                return MakeToken(tokenType, length);
                            }
                        }
                    }
                    return new(PTFTokenType.Identifier, start, length, parserLineNumber);
                }
                else if (Utility.IsLiteral(c) && (ptr == end || *ptr != '>'))
                {
                    char* start = ptr - 1;
                    while (ptr < end)
                    {
                        char n = *ptr;
                        if (!((n >= '0' && n <= '9') || (n >= 'a' && n <= 'z') || (n >= 'A' && n <= 'Z') || n == '.' || n == '-' || n == '+'))
                        {
                            break;
                        }
                        ptr++;
                    }
                    int length = (int)(ptr - start);
                    return new(PTFTokenType.Literal, start, length, parserLineNumber);
                }
                else
                {
                    switch (c)
                    {
                        case ' ':
                        case '\r':
                        case '\t':
                        case '\v':
                            break;

                        case '{': return MakeToken(PTFTokenType.LBrace, 1);
                        case '}': return MakeToken(PTFTokenType.RBrace, 1);
                        case '[': return MakeToken(PTFTokenType.LBracket, 1);
                        case ']': return MakeToken(PTFTokenType.RBracket, 1);
                        case '(': return MakeToken(PTFTokenType.LParen, 1);
                        case ')': return MakeToken(PTFTokenType.RParen, 1);
                        case '-':
                        {
                            if (ptr < end)
                            {
                                char n = *ptr;
                                if (n == '>')
                                {
                                    ptr++;
                                    return MakeToken(PTFTokenType.Deref, 2);
                                }
                                else
                                {
                                    throw new Exception($"Unexpected token: '{n}'");
                                }
                            }
                            throw new Exception($"Unexpected token: '{c}'");
                        }
                        case '*': return MakeToken(PTFTokenType.Asterisk, 1);
                        case '&': return MakeToken(PTFTokenType.Ampersand, 1);
                        case '!': return MakeToken(PTFTokenType.Exclamation, 1);
                        case '^': return MakeToken(PTFTokenType.Circumflex, 1);
                        case ':': return MakeToken(PTFTokenType.Colon, 1);
                        case ',': return MakeToken(PTFTokenType.Comma, 1);
                        case '.': return MakeToken(PTFTokenType.Period, 1);

                        case '/':
                        {
                            if (ptr < end)
                            {
                                char n = *ptr;
                                if (n == '/')
                                {
                                    ptr++;
                                    commentType = CommentType.Single;
                                }
                                else if (n == '*')
                                {
                                    ptr++;
                                    commentType = CommentType.Multi;
                                }
                                else
                                {
                                    throw new Exception($"Unexpected token: '{n}'");
                                }
                            }
                            else
                            {
                                throw new Exception($"Unexpected token: '{c}'");
                            }
                        }
                        break;

                        default:
                            throw new Exception($"Unexpected token: '{c}'");
                    }
                }
            }

            return new(PTFTokenType.Eof, end, 0, parserLineNumber);
        }

        private InlineArray2<PTFToken> queue;
        private int queueLength = 0;
        private PTFToken Peek()
        {
            if (queueLength < 1)
            {
                queue[queueLength++] = ReadNext();
            }
            return queue[0];
        }
        private PTFToken PeekNext()
        {
            while (queueLength < 2)
            {
                queue[queueLength++] = ReadNext();
            }
            return queue[1];
        }
        private PTFToken Pop()
        {
            if (queueLength > 0)
            {
                PTFToken result = queue[0];
                if (queueLength > 1)
                {
                    queue[0] = queue[1];
                }
                queueLength--;
                currentLineNumber = result.lineNumber;
                return result;
            }
            else
            {
                PTFToken result = ReadNext();
                currentLineNumber = result.lineNumber;
                return result;
            }
        }
        private PTFToken Pop(PTFTokenType expectedType)
        {
            PTFToken token = Pop();
            if (token.type != expectedType)
            {
                throw new Exception($"Unexpected token: '{token}' (expected {expectedType})");
            }
            return token;
        }
        private PTFToken Pop(PTFTokenType expectedType, PTFTokenType optionalExpectedType)
        {
            PTFToken token = Pop();
            if (token.type != expectedType && token.type != optionalExpectedType)
            {
                throw new Exception($"Unexpected token: '{token}' (expected {expectedType})");
            }
            return token;
        }

        private IdentifierIndex MakeIdentifier(PTFToken token)
        {
            return MakeIdentifier(token.AsSpan());
        }
        private IdentifierType GetIdentifierType(PTFToken token, out uint index)
        {
            return GetIdentifierType(MakeIdentifier(token.AsSpan()), out index);
        }
    }
}