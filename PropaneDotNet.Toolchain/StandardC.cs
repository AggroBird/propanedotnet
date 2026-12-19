using PropaneDotNet.Core;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace PropaneDotNet.Toolchain
{
    using Int8 = SByte;
    using Type = Core.Type;
    using UInt8 = Byte;

    public static class StandardC
    {
        private const char StackVarPostfix = 's';
        private const char ParamPostfix = 'p';

        private struct ExtendedArgument(Header header)
        {
            public Header header = header;
            public uint index;
            public Literal literal;
            public TypeIndex argumentType = TypeIndex.Invalid;
            public TypeIndex baseType = TypeIndex.Invalid;

            public override string ToString()
            {
                return new Argument(new PackedHeader(header, index), literal).ToString();
            }
        }

        private unsafe struct STDCExporter
        {
            public STDCExporter(ReadOnlySpan<byte> assemblyDataBytes, Stream output, PropaneRuntimeLibrary? runtimeLibrary, ReadOnlySpan<char> additionalIncludes)
            {
                fixed (byte* ptr = assemblyDataBytes)
                {
                    assemblyData = (AssemblyData*)ptr;

                    initializers = assemblyData->initializers.GetPointer();
                    remainingInitializerCount = assemblyData->initializers.Length;

                    includes = new();
                    typeDefinitions = new();
                    functionDeclarations = new();
                    constantDefinitions = new();
                    globalDefinitions = new();
                    functionDefinitions = new();
                    declaredTypes = new TypeDeclaration[assemblyData->types.Length];
                    declaredGlobals = new SymbolDeclaration[assemblyData->globals.Length];
                    declaredFunctions = new SymbolDeclaration[assemblyData->functions.Length];

                    includes.AppendLine("#include \"stdint.h\"");
                    includes.AppendLine("#include \"stdio.h\"");
                    includes.AppendLine("#include \"math.h\"");
                    if (additionalIncludes.Length > 0)
                    {
                        includes.Append(additionalIncludes);
                        includes.AppendLine();
                    }

                    declaredTypes[0] = new() { declaration = new("int8_t"), isDefined = true, };
                    declaredTypes[1] = new() { declaration = new("uint8_t"), isDefined = true, };
                    declaredTypes[2] = new() { declaration = new("int16_t"), isDefined = true, };
                    declaredTypes[3] = new() { declaration = new("uint16_t"), isDefined = true, };
                    declaredTypes[4] = new() { declaration = new("int32_t"), isDefined = true, };
                    declaredTypes[5] = new() { declaration = new("uint32_t"), isDefined = true, };
                    declaredTypes[6] = new() { declaration = new("int64_t"), isDefined = true, };
                    declaredTypes[7] = new() { declaration = new("uint64_t"), isDefined = true, };
                    declaredTypes[8] = new() { declaration = new("float"), isDefined = true, };
                    declaredTypes[9] = new() { declaration = new("double"), isDefined = true, };
                    declaredTypes[10] = new() { declaration = new("void*"), isDefined = true, };
                    declaredTypes[11] = new() { declaration = new("void"), isDefined = true, };

                    for (int i = 0; i < assemblyData->types.Length; i++)
                    {
                        ref Type type = ref assemblyData->types[i];
                        if (type.IsBaseType)
                        {
                            continue;
                        }

                        DefineType(ref type);
                    }

                    for (int i = 0; i < assemblyData->globals.Length; i++)
                    {
                        DefineGlobal(ref assemblyData->globals[i]);
                    }

                    for (int i = 0; i < assemblyData->functions.Length; i++)
                    {
                        ref Function function = ref assemblyData->functions[i];
                        if (function.IsExternal)
                        {
                            DeclareFunction(ref function);
                        }
                        else
                        {
                            DefineFunction(ref assemblyData->functions[i]);
                        }
                    }

                    using (StreamWriter writer = new(output, Encoding.UTF8))
                    {
                        if (includes.Length > 0)
                        {
                            writer.Write(includes);
                            writer.WriteLine();
                        }
                        if (typeDefinitions.Length > 0)
                        {
                            writer.Write(typeDefinitions);
                        }
                        if (functionDeclarations.Length > 0)
                        {
                            writer.Write(functionDeclarations);
                            writer.WriteLine();
                        }
                        if (constantDefinitions.Length > 0)
                        {
                            writer.Write(constantDefinitions);
                            writer.WriteLine();
                        }
                        if (globalDefinitions.Length > 0)
                        {
                            writer.Write(globalDefinitions);
                            writer.WriteLine();
                        }
                        if (functionDefinitions.Length > 0)
                        {
                            writer.Write(functionDefinitions);
                        }
                    }
                }
            }

            private readonly AssemblyData* assemblyData;
            private readonly StringBuilder includes;
            private readonly StringBuilder typeDefinitions;
            private readonly StringBuilder functionDeclarations;
            private readonly StringBuilder constantDefinitions;
            private readonly StringBuilder globalDefinitions;
            private readonly StringBuilder functionDefinitions;
            private struct TypeDeclaration
            {
                public TypeDeclString? declaration;
                public bool isDefined;
            }
            private readonly TypeDeclaration[] declaredTypes;
            private struct SymbolDeclaration
            {
                public string? declaration;
                public bool isDefined;
            }
            private readonly SymbolDeclaration[] declaredGlobals;
            private readonly SymbolDeclaration[] declaredFunctions;

            public TypeDeclString DeclareType(TypeIndex typeIndex)
            {
                ref TypeDeclaration decl = ref declaredTypes[(int)typeIndex];
                if (decl.declaration == null)
                {
                    ref Type type = ref assemblyData->types[(int)typeIndex];
                    if (type.IsPointerType)
                    {
                        var underlying = DeclareType(type.generatedTypeInfo.pointerInfo.underlyingType);
                        decl.declaration = new($"{underlying.start}*", underlying.end, DeclType.Pointer);
                    }
                    else if (type.IsArrayType)
                    {
                        decl.declaration = new($"struct {GenerateArrayName(type.generatedTypeInfo.arrayInfo)}");
                    }
                    else if (type.IsSignatureType)
                    {
                        ref Signature signature = ref assemblyData->signatures[(int)type.generatedTypeInfo.signatureInfo.signatureIndex];
                        decl.declaration = new($"{DeclareType(signature.returnType)}(*", $")({BuildParameterList(ref signature)})", DeclType.FunctionPointer);
                    }
                    else
                    {
                        decl.declaration = new($"struct {assemblyData->GetString(type.identifier)}");
                        //typeDeclarations.Append(decl.declaration.start);
                        //typeDeclarations.AppendLine(';');
                    }
                }
                return decl.declaration;
            }
            private void DefineType(ref Type type)
            {
                ref TypeDeclaration decl = ref declaredTypes[(int)type.index];
                if (!decl.isDefined)
                {
                    if (type.IsArrayType)
                    {
                        DefineType(type.generatedTypeInfo.arrayInfo.underlyingType);
                        string name = GenerateArrayName(type.generatedTypeInfo.arrayInfo);
                        typeDefinitions.Append("struct ");
                        typeDefinitions.AppendLine(name);
                        typeDefinitions.AppendLine('{');
                        typeDefinitions.AppendSingleIndent();
                        var typename = DeclareType(type.generatedTypeInfo.arrayInfo.underlyingType);
                        typename.Write(typeDefinitions, $"data[{type.generatedTypeInfo.arrayInfo.arraySize}]");
                        typeDefinitions.AppendLine(';');
                        typeDefinitions.AppendLine("};");
                        typeDefinitions.AppendLine();
                        decl.declaration ??= new($"struct {name}");
                    }
                    else if (!type.IsGeneratedType)
                    {
                        for (int i = 0; i < type.fields.Length; i++)
                        {
                            ref Field field = ref type.fields[i];
                            DefineType(field.type);
                        }
                        uint pack = type.Packing;
                        if (pack != 0)
                        {
                            typeDefinitions.AppendLine($"#pragma pack(push, {pack})");
                        }
                        string name = assemblyData->GetString(type.identifier);
                        typeDefinitions.Append("struct ");
                        typeDefinitions.AppendLine(name);
                        typeDefinitions.AppendLine('{');
                        for (int i = 0; i < type.fields.Length; i++)
                        {
                            ref Field field = ref type.fields[i];
                            var typename = DeclareType(field.type);
                            typeDefinitions.AppendSingleIndent();
                            typename.Write(typeDefinitions, assemblyData->GetString(field.identifier));
                            typeDefinitions.AppendLine(';');
                        }
                        typeDefinitions.AppendLine("};");
                        if (pack != 0)
                        {
                            typeDefinitions.AppendLine($"#pragma pack(pop)");
                        }
                        typeDefinitions.AppendLine();
                        decl.declaration ??= new($"struct {name}");
                    }
                    decl.isDefined = true;
                }
            }
            private void DefineType(TypeIndex typeIndex)
            {
                DefineType(ref assemblyData->types[(int)typeIndex]);
            }
            private string BuildParameterList(ref Signature signature)
            {
                if (signature.parameters.Length == 0)
                {
                    return string.Empty;
                }
                else if (signature.parameters.Length == 1)
                {
                    return DeclareType(signature.parameters[0].type).ToString();
                }
                else
                {
                    StringBuilder result = new();
                    result.Append(DeclareType(signature.parameters[0].type));
                    for (int i = 1; i < signature.parameters.Length; i++)
                    {
                        result.Append(", ");
                        result.Append(DeclareType(signature.parameters[i].type));
                    }
                    return result.ToString();
                }
            }
            private string GenerateArrayName(in GeneratedTypeInfo.ArrayInfo arrayInfo)
            {
                ref Type underlyingType = ref assemblyData->types[(int)arrayInfo.underlyingType];
                return $"__ARRAY_{(underlyingType.IsGeneratedType ? underlyingType.index.ToString() : assemblyData->GetString(underlyingType.identifier))}_{arrayInfo.arraySize}";
            }

            private GlobalIndex globalIndex;
            private byte* globalAddress;
            private Initializer* initializers;
            private int remainingInitializerCount;

            private void DefineGlobal(ref Global global)
            {
                ref SymbolDeclaration decl = ref declaredGlobals[(int)global.index];
                if (!decl.isDefined)
                {
                    ref Type globalType = ref assemblyData->types[(int)global.type];
                    globalAddress = (global.IsConstant ? assemblyData->constantData.GetPointer() : assemblyData->globalData.GetPointer()) + global.offset;
                    byte* readPtr = globalAddress;
                    if (global.identifier != IdentifierIndex.Invalid)
                    {
                        globalIndex = global.index;

                        StringBuilder writer = global.IsConstant ? constantDefinitions : globalDefinitions;

                        var typename = DeclareType(global.type);
                        string name = assemblyData->GetString(global.identifier);
                        typename.Write(writer, name, global.IsConstant);
                        writer.Append(" = ");
                        InitializeRecursive(writer, ref readPtr, ref globalType, false, 0);
                        writer.AppendLine(';');
                        decl.declaration ??= name;
                    }
                    else
                    {
                        IntPtr functionAddress = *(IntPtr*)readPtr;
                        FunctionIndex functionIndex = assemblyData->DecodeFunctionAddress(functionAddress);
                        decl.declaration ??= assemblyData->GetString(assemblyData->functions[(int)functionIndex].identifier);
                    }
                    decl.isDefined = true;
                }
            }
            private void InitializeRecursive(StringBuilder writer, ref byte* readPtr, ref Type type, bool isArrayElement, int indent)
            {
                void WriteIndent(int indent)
                {
                    for (int i = 0; i < indent; i++)
                    {
                        writer.AppendSingleIndent();
                    }
                }

                if (!type.IsBaseType && !type.IsGeneratedType)
                {
                    if (type.fields.Length > 0)
                    {
                        byte* currentReadAddress = readPtr;
                        if (!isArrayElement)
                        {
                            writer.AppendLine();
                            WriteIndent(indent);
                        }
                        indent++;
                        writer.AppendLine('{');
                        for (int i = 0; i < type.fields.Length; i++)
                        {
                            WriteIndent(indent);
                            ref Field fieldInfo = ref type.fields[i];
                            ref Type fieldType = ref assemblyData->types[(int)fieldInfo.type];
                            writer.Append('.');
                            writer.Append(assemblyData->GetString(fieldInfo.identifier));
                            writer.Append(" = ");
                            readPtr = currentReadAddress + fieldInfo.offset;
                            InitializeRecursive(writer, ref readPtr, ref fieldType, false, indent);
                            writer.AppendLine(',');
                        }
                        WriteIndent(--indent);
                        writer.Append('}');
                        readPtr = currentReadAddress + type.size;
                    }
                }
                else if (type.IsArrayType)
                {
                    writer.AppendLine();
                    WriteIndent(indent++);
                    writer.AppendLine('{');
                    WriteIndent(indent);
                    writer.AppendLine(".data = ");
                    WriteIndent(indent++);
                    writer.AppendLine('{');
                    var arrayInfo = type.generatedTypeInfo.arrayInfo;
                    ref Type underlyingType = ref assemblyData->types[(int)arrayInfo.underlyingType];
                    for (nuint i = 0; i < arrayInfo.arraySize; i++)
                    {
                        WriteIndent(indent);
                        InitializeRecursive(writer, ref readPtr, ref underlyingType, true, indent);
                        writer.AppendLine(',');
                    }
                    WriteIndent(--indent);
                    writer.AppendLine('}');
                    WriteIndent(--indent);
                    writer.Append('}');
                }
                else if (type.IsSignatureType)
                {
                    IntPtr functionAddress = *(IntPtr*)readPtr;
                    if (functionAddress == IntPtr.Zero)
                    {
                        WriteConversion(writer, type.index);
                        writer.Append("NULL");
                    }
                    else
                    {
                        FunctionIndex functionIndex = assemblyData->DecodeFunctionAddress(functionAddress);
                        writer.Append(DeclareFunction(functionIndex));
                    }
                    readPtr += BaseTypes.pointerSize;
                }
                else
                {
                    if (remainingInitializerCount > 0 && initializers->global == globalIndex && (nuint)(readPtr - globalAddress) == initializers->offset)
                    {
                        ref Initializer init = ref *initializers;
                        if (init.IsPointerInitializer)
                        {
                            ref Global targetGlobal = ref assemblyData->globals[(int)init.data.pointer.target];
                            WriteConversion(writer, type.index);
                            writer.Append('&');
                            writer.Append(assemblyData->GetString(targetGlobal.identifier));
                            switch (init.flags & InitializerFlags.Modifier)
                            {
                                case InitializerFlags.ApplyOffset:
                                {
                                    TypeIndex baseType = targetGlobal.type;
                                    ref Offset offset = ref assemblyData->offsets[(int)init.data.pointer.modifier.offset];
                                    for (int i = 0; i < offset.address.Length; i++)
                                    {
                                        writer.Append('.');
                                        int fieldIndex = offset.address[i];
                                        ref Field field = ref assemblyData->types[(int)baseType].fields[fieldIndex];
                                        baseType = field.type;
                                        writer.Append(assemblyData->GetString(field.identifier));
                                    }
                                }
                                break;
                                case InitializerFlags.ApplyIndex:
                                {
                                    writer.Append(".data[");
                                    writer.Append(init.data.pointer.modifier.index);
                                    writer.Append(']');
                                }
                                break;
                            }
                        }
                        else if (init.IsSizeOfInitializer)
                        {
                            writer.Append("sizeof(");
                            writer.Append(DeclareType(init.data.sizeOf.type));
                            writer.Append(')');
                        }
                        remainingInitializerCount--;
                        initializers++;
                        readPtr += BaseTypes.pointerSize;
                    }
                    else
                    {
                        if (type.IsPointerType)
                        {
                            WriteConversion(writer, type.index, TypeIndex.UInt64);
                            WriteLiteral(writer, TypeIndex.VoidPointer, *(Literal*)readPtr);
                            readPtr += type.size;
                        }
                        else
                        {
                            WriteLiteral(writer, type.index, *(Literal*)readPtr);
                            readPtr += type.size;
                        }
                    }
                }
            }

            private void DeclareFunction(StringBuilder writer, string name, ref Signature signature)
            {
                writer.Append(DeclareType(signature.returnType));
                writer.Append(' ');
                writer.Append(name);
                if (signature.parameters.Length > 0)
                {
                    writer.Append('(');
                    for (int i = 0; i < signature.parameters.Length; i++)
                    {
                        if (i > 0)
                        {
                            writer.Append(", ");
                        }
                        ref Variable parameter = ref signature.parameters[i];
                        var typename = DeclareType(parameter.type);
                        typename.Write(writer, $"${i}{ParamPostfix}");
                    }
                    writer.Append(')');
                }
                else
                {
                    writer.Append("(void)");
                }
            }
            private string DeclareFunction(ref Function function)
            {
                ref SymbolDeclaration decl = ref declaredFunctions[(int)function.index];
                if (decl.declaration == null)
                {
                    ref Signature signature = ref assemblyData->signatures[(int)function.signature];
                    string name = assemblyData->GetString(function.identifier);
                    DeclareFunction(functionDeclarations, name, ref signature);
                    functionDeclarations.AppendLine(';');
                    decl.declaration = name;
                }
                return decl.declaration;
            }
            private string DeclareFunction(FunctionIndex functionIndex)
            {
                return DeclareFunction(ref assemblyData->functions[(int)functionIndex]);
            }
            private void DefineFunction(ref Function function)
            {
                ref SymbolDeclaration decl = ref declaredFunctions[(int)function.index];
                if (!decl.isDefined)
                {
                    ref Signature signature = ref assemblyData->signatures[(int)function.signature];
                    decl.declaration ??= assemblyData->GetString(function.identifier);
                    DeclareFunction(functionDefinitions, decl.declaration, ref signature);
                    functionDefinitions.AppendLine();
                    functionDefinitions.AppendLine('{');
                    WriteFunctionBody(ref function, ref signature);
                    functionDefinitions.AppendLine('}');
                    functionDefinitions.AppendLine();
                    decl.isDefined = true;
                }
            }
            private void DefineFunction(FunctionIndex functionIndex)
            {
                DefineFunction(ref assemblyData->functions[(int)functionIndex]);
            }

            public enum DeclType
            {
                Regular = 0,
                Pointer,
                FunctionPointer,
            }
            public class TypeDeclString(string start, string? end = null, DeclType declType = DeclType.Regular)
            {
                public readonly string start = start;
                public readonly string end = end ?? string.Empty;
                public readonly DeclType declType = declType;

                public void Write(StringBuilder writer, string? name = null, bool isConstant = false)
                {
                    if (isConstant && declType == DeclType.Regular)
                    {
                        writer.Append("const ");
                    }
                    writer.Append(start);
                    bool spaceRequired = declType != DeclType.FunctionPointer;
                    if (isConstant && declType != DeclType.Regular)
                    {
                        writer.Append(" const");
                        spaceRequired = true;
                    }
                    if (!string.IsNullOrEmpty(name))
                    {
                        writer.Append(' ');
                        writer.Append(name);
                    }
                    writer.Append(end);
                }

                public override string ToString()
                {
                    return string.IsNullOrEmpty(end) ? start : (start + end);
                }
            }

            private byte* iptr;
            private Variable* stackVars;
            private Variable* parameterTypes;
            private uint lastStackIndex = 0;
            private TypeIndex retvalType = TypeIndex.Void;
            private uint currentRetvalStackIndex = ~0u;
            private readonly Buffer<uint> stackVarIndices = new();
            private readonly Buffer<ExtendedArgument> callArgs = new();
            private readonly Dictionary<TypeIndex, uint> retvalStackVars = new();

            private void PushVariable(TypeIndex type, uint index)
            {
                functionDefinitions.AppendSingleIndent();
                DeclareType(type).Write(functionDefinitions, $"${index}{StackVarPostfix}");
                functionDefinitions.AppendLine(';');
            }

            private uint SetReturnValue(TypeIndex returnType)
            {
                if (returnType == TypeIndex.Void)
                {
                    retvalType = TypeIndex.Void;
                    currentRetvalStackIndex = ~0u;
                }
                else
                {
                    retvalType = returnType;
                    if (!retvalStackVars.TryGetValue(returnType, out uint value))
                    {
                        PushVariable(returnType, lastStackIndex);
                        retvalStackVars[returnType] = value = lastStackIndex++;
                    }
                    currentRetvalStackIndex = value;
                }
                return currentRetvalStackIndex;
            }
            private void ClearReturnValue()
            {
                retvalType = TypeIndex.Void;
                currentRetvalStackIndex = ~0u;
            }
            private uint GetStackVar(uint index)
            {
                var indices = stackVarIndices.AsSpan();
                ref uint translatedIndex = ref indices[(int)index];
                if (translatedIndex == ~0u)
                {
                    PushVariable(stackVars[index].type, lastStackIndex);
                    translatedIndex = lastStackIndex++;
                }
                return translatedIndex;
            }


            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private T Read<T>() where T : unmanaged
            {
                T result = *(T*)iptr;
                iptr += sizeof(T);
                return result;
            }

            private void WriteFunctionBody(ref Function function, ref Signature signature)
            {
                iptr = function.bytecode.GetPointer();
                stackVars = function.stack.GetPointer();
                parameterTypes = signature.parameters.GetPointer();
                byte* ibeg = iptr;
                byte* iend = iptr + function.bytecode.Length;

                stackVarIndices.Length = function.stack.Length;
                for (int i = 0; i < stackVarIndices.Length; i++)
                {
                    stackVarIndices[i] = ~0u;
                }

                lastStackIndex = 0;
                retvalType = TypeIndex.Void;
                currentRetvalStackIndex = ~0u;
                retvalStackVars.Clear();

                int labelIndex = 0;
                while (iptr < iend)
                {
                    uint instructionOffset = (uint)(iptr - ibeg);
                    while (labelIndex < function.labels.Length && instructionOffset >= function.labels[labelIndex])
                    {
                        if (instructionOffset != function.labels[labelIndex])
                        {
                            throw new Exception("Invalid label offset");
                        }
                        functionDefinitions.AppendLine();
                        WriteLabel((LabelIndex)labelIndex);
                        functionDefinitions.AppendLine(":;");
                        labelIndex++;
                    }

                    OpCode op = Read<OpCode>();
                    switch (op)
                    {
                        case OpCode.Noop:
                            break;

                        case OpCode.Set:
                        case OpCode.Conv:
                            WriteInfixExpression("=");
                            break;

                        case OpCode.Not: WritePrefixExpression("~"); break;
                        case OpCode.Neg: WritePrefixExpression("-"); break;

                        case OpCode.Mul: WriteInfixExpression("*="); break;
                        case OpCode.Div: WriteInfixExpression("/="); break;
                        case OpCode.Mod: WriteModExpression(); break;
                        case OpCode.Add: WriteInfixExpression("+="); break;
                        case OpCode.Sub: WriteInfixExpression("-="); break;
                        case OpCode.Lsh: WriteInfixExpression("<<=", TypeIndex.UInt32); break;
                        case OpCode.Rsh: WriteInfixExpression(">>=", TypeIndex.UInt32); break;
                        case OpCode.And: WriteInfixExpression("&="); break;
                        case OpCode.Xor: WriteInfixExpression("^="); break;
                        case OpCode.Or: WriteInfixExpression("|="); break;
                        case OpCode.Padd: WriteInfixExpression("+=", BaseTypes.offsetType); break;
                        case OpCode.Psub: WriteInfixExpression("-=", BaseTypes.offsetType); break;

                        case OpCode.Pdif:
                            ExtendedArgument lhs = ReadArgument();
                            ExtendedArgument rhs = ReadArgument();
                            uint retval = SetReturnValue(BaseTypes.offsetType);
                            functionDefinitions.AppendSingleIndent();
                            WriteVariable(retval);
                            functionDefinitions.Append(" = ");
                            WriteArgument(lhs);
                            functionDefinitions.Append(" - ");
                            WriteArgument(rhs);
                            functionDefinitions.AppendLine(';');
                            break;

                        case OpCode.Ceq: WriteTwoArgumentComparison("=="); break;
                        case OpCode.Cne: WriteTwoArgumentComparison("!="); break;
                        case OpCode.Cgt: WriteTwoArgumentComparison(">"); break;
                        case OpCode.Cge: WriteTwoArgumentComparison(">="); break;
                        case OpCode.Clt: WriteTwoArgumentComparison("<"); break;
                        case OpCode.Cle: WriteTwoArgumentComparison("<="); break;

                        case OpCode.Cze: WriteOneArgumentComparison("=="); break;
                        case OpCode.Cnz: WriteOneArgumentComparison("!="); break;

                        case OpCode.Br:
                            LabelIndex label = ReadLabel();
                            functionDefinitions.AppendSingleIndent();
                            functionDefinitions.Append("goto ");
                            WriteLabel(label);
                            functionDefinitions.AppendLine(';');
                            ClearReturnValue();
                            break;

                        case OpCode.Beq: WriteTwoArgumentConditionalBranchExpression("=="); break;
                        case OpCode.Bne: WriteTwoArgumentConditionalBranchExpression("!="); break;
                        case OpCode.Bgt: WriteTwoArgumentConditionalBranchExpression(">"); break;
                        case OpCode.Bge: WriteTwoArgumentConditionalBranchExpression(">="); break;
                        case OpCode.Blt: WriteTwoArgumentConditionalBranchExpression("<"); break;
                        case OpCode.Ble: WriteTwoArgumentConditionalBranchExpression("<="); break;

                        case OpCode.Bze: WriteOneArgumentConditionalBranchExpression("== 0"); break;
                        case OpCode.Bnz: WriteOneArgumentConditionalBranchExpression("!= 0"); break;

                        case OpCode.Sw:
                            ExtendedArgument arg = ReadArgument();
                            functionDefinitions.AppendSingleIndent();
                            functionDefinitions.Append("switch(");
                            WriteConversion(TypeIndex.UInt32, arg);
                            WriteArgument(arg);
                            functionDefinitions.AppendLine(')');
                            functionDefinitions.AppendSingleIndent();
                            functionDefinitions.AppendLine('{');
                            uint labelCount = PackedInteger.ReadUnsigned(ref iptr);
                            for (int i = 0; i < labelCount; i++)
                            {
                                functionDefinitions.AppendDoubleIndent();
                                functionDefinitions.Append("case ");
                                functionDefinitions.Append(i);
                                functionDefinitions.Append(": goto ");
                                WriteLabel(ReadLabel());
                                functionDefinitions.AppendLine(';');
                            }
                            functionDefinitions.AppendSingleIndent();
                            functionDefinitions.AppendLine('}');
                            ClearReturnValue();
                            break;

                        case OpCode.Call:
                            FunctionIndex callFunction = Read<FunctionIndex>();
                            ref Signature callSignature = ref assemblyData->signatures[(int)assemblyData->functions[(int)callFunction].signature];
                            byte argCount = Read<byte>();
                            callArgs.Length = callSignature.parameters.Length;
                            for (int i = 0; i < argCount; i++)
                            {
                                callArgs[i] = ReadArgument();
                            }
                            retval = SetReturnValue(callSignature.returnType);
                            functionDefinitions.AppendSingleIndent();
                            if (retval != ~0u)
                            {
                                WriteVariable(retval);
                                functionDefinitions.Append(" = ");
                            }
                            functionDefinitions.Append(DeclareFunction(callFunction));
                            functionDefinitions.Append('(');
                            for (int i = 0; i < argCount; i++)
                            {
                                if (i > 0)
                                {
                                    functionDefinitions.Append(", ");
                                }
                                ExtendedArgument callArg = callArgs[i];
                                WriteConversion(callSignature.parameters[i].type, callArg);
                                WriteArgument(callArg);
                            }
                            functionDefinitions.Append(')');
                            functionDefinitions.AppendLine(';');
                            break;
                        case OpCode.Callv:
                            ExtendedArgument fptr = ReadArgument();
                            callSignature = ref assemblyData->signatures[(int)assemblyData->types[(int)fptr.argumentType].generatedTypeInfo.signatureInfo.signatureIndex];
                            argCount = Read<byte>();
                            callArgs.Length = callSignature.parameters.Length;
                            for (int i = 0; i < argCount; i++)
                            {
                                callArgs[i] = ReadArgument();
                            }
                            retval = SetReturnValue(callSignature.returnType);
                            functionDefinitions.AppendSingleIndent();
                            if (retval != ~0u)
                            {
                                WriteVariable(retval);
                                functionDefinitions.Append(" = ");
                            }
                            WriteArgument(fptr);
                            functionDefinitions.Append('(');
                            for (int i = 0; i < argCount; i++)
                            {
                                if (i > 0)
                                {
                                    functionDefinitions.Append(", ");
                                }
                                ExtendedArgument callArg = callArgs[i];
                                WriteConversion(callSignature.parameters[i].type, callArg);
                                WriteArgument(callArg);
                            }
                            functionDefinitions.Append(')');
                            functionDefinitions.AppendLine(';');
                            break;

                        case OpCode.Ret:
                            functionDefinitions.AppendSingleIndent();
                            functionDefinitions.AppendLine("return;");
                            break;
                        case OpCode.Retv:
                            arg = ReadArgument();
                            functionDefinitions.AppendSingleIndent();
                            functionDefinitions.Append("return ");
                            WriteConversion(signature.returnType, arg);
                            WriteArgument(arg);
                            functionDefinitions.AppendLine(';');
                            break;
                        case OpCode.Dump:
                            WriteDump();
                            break;
                    }
                }
                // Labels placed after the last instruction
                while (labelIndex < function.labels.Length)
                {
                    if ((uint)(iptr - ibeg) != function.labels[labelIndex])
                    {
                        throw new Exception("Invalid label offset");
                    }
                    functionDefinitions.AppendLine();
                    WriteLabel((LabelIndex)labelIndex);
                    functionDefinitions.AppendLine(":;");
                    labelIndex++;
                }
            }

            private void WritePrefixExpression(string op)
            {
                ExtendedArgument rhs = ReadArgument();
                functionDefinitions.AppendSingleIndent();
                WriteArgument(rhs);
                functionDefinitions.Append(" = ");
                functionDefinitions.Append(op);
                WriteArgument(rhs);
                functionDefinitions.AppendLine(';');
            }
            private void WriteInfixExpression(string op, TypeIndex conversionType = TypeIndex.Invalid)
            {
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                functionDefinitions.AppendSingleIndent();
                WriteArgument(lhs);
                functionDefinitions.Append(' ');
                functionDefinitions.Append(op);
                functionDefinitions.Append(' ');
                WriteConversion(conversionType == TypeIndex.Invalid ? lhs.argumentType : conversionType, rhs);
                WriteArgument(rhs);
                functionDefinitions.AppendLine(';');
            }
            private void WriteModExpression()
            {
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                functionDefinitions.AppendSingleIndent();
                if (BaseTypes.IsIntegral(lhs.argumentType))
                {
                    WriteArgument(lhs);
                    functionDefinitions.Append(" %= ");
                    WriteConversion(lhs.argumentType, rhs);
                    WriteArgument(rhs);
                    functionDefinitions.AppendLine(';');
                }
                else if (lhs.argumentType == TypeIndex.Float)
                {
                    WriteArgument(lhs);
                    functionDefinitions.Append(" = fmodf(");
                    WriteArgument(lhs);
                    functionDefinitions.Append(", ");
                    WriteConversion(TypeIndex.Float, rhs);
                    WriteArgument(rhs);
                    functionDefinitions.AppendLine(");");
                }
                else if (lhs.argumentType == TypeIndex.Double)
                {
                    WriteArgument(lhs);
                    functionDefinitions.Append(" = fmod(");
                    WriteArgument(lhs);
                    functionDefinitions.Append(", ");
                    WriteConversion(TypeIndex.Double, rhs);
                    WriteArgument(rhs);
                    functionDefinitions.AppendLine(");");
                }
            }
            private void WriteTwoArgumentComparison(string op)
            {
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                uint retval = SetReturnValue(TypeIndex.Int32);
                functionDefinitions.AppendSingleIndent();
                WriteVariable(retval);
                functionDefinitions.Append(" = ");
                if (lhs.argumentType != rhs.argumentType)
                {
                    BaseTypes.ComparisonConversionAllowed(lhs.argumentType, rhs.argumentType, out TypeIndex upcast);
                    WriteConversion(upcast, lhs);
                    WriteArgument(lhs);
                    functionDefinitions.Append(' ');
                    functionDefinitions.Append(op);
                    functionDefinitions.Append(' ');
                    WriteConversion(upcast, rhs);
                    WriteArgument(rhs);
                }
                else
                {
                    WriteArgument(lhs);
                    functionDefinitions.Append(' ');
                    functionDefinitions.Append(op);
                    functionDefinitions.Append(' ');
                    WriteArgument(rhs);
                }
                functionDefinitions.AppendLine(';');
            }
            private void WriteOneArgumentComparison(string op)
            {
                ExtendedArgument lhs = ReadArgument();
                uint retval = SetReturnValue(TypeIndex.Int32);
                functionDefinitions.AppendSingleIndent();
                WriteVariable(retval);
                functionDefinitions.Append(" = ");
                WriteArgument(lhs);
                functionDefinitions.Append(' ');
                functionDefinitions.Append(op);
                functionDefinitions.Append(' ');
                ref Type type = ref assemblyData->types[(int)lhs.argumentType];
                if (type.IsPointerType || type.IsSignatureType)
                {
                    WriteConversion(functionDefinitions, lhs.argumentType);
                    functionDefinitions.Append("NULL");
                }
                else
                {
                    functionDefinitions.Append('0');
                }
                functionDefinitions.AppendLine(';');
            }
            private void WriteTwoArgumentConditionalBranchExpression(string op)
            {
                LabelIndex label = ReadLabel();
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                functionDefinitions.AppendSingleIndent();
                functionDefinitions.Append("if(");
                if (lhs.argumentType != rhs.argumentType)
                {
                    BaseTypes.ComparisonConversionAllowed(lhs.argumentType, rhs.argumentType, out TypeIndex upcast);
                    WriteConversion(upcast, lhs);
                    WriteArgument(lhs);
                    functionDefinitions.Append(' ');
                    functionDefinitions.Append(op);
                    functionDefinitions.Append(' ');
                    WriteConversion(upcast, rhs);
                    WriteArgument(rhs);
                }
                else
                {
                    WriteArgument(lhs);
                    functionDefinitions.Append(' ');
                    functionDefinitions.Append(op);
                    functionDefinitions.Append(' ');
                    WriteArgument(rhs);
                }
                functionDefinitions.AppendLine(')');
                functionDefinitions.AppendDoubleIndent();
                functionDefinitions.Append("goto ");
                WriteLabel(label);
                functionDefinitions.AppendLine(';');
                ClearReturnValue();
            }
            private void WriteOneArgumentConditionalBranchExpression(string op)
            {
                LabelIndex label = ReadLabel();
                ExtendedArgument lhs = ReadArgument();
                functionDefinitions.AppendSingleIndent();
                functionDefinitions.Append("if(");
                WriteArgument(lhs);
                functionDefinitions.Append(' ');
                functionDefinitions.Append(op);
                functionDefinitions.AppendLine(')');
                functionDefinitions.AppendDoubleIndent();
                functionDefinitions.Append("goto ");
                WriteLabel(label);
                functionDefinitions.AppendLine(';');
                ClearReturnValue();
            }
            private void WriteDump()
            {
                ExtendedArgument arg = ReadArgument();
                functionDefinitions.AppendSingleIndent();
                switch (arg.argumentType)
                {
                    case TypeIndex.Int8:
                    case TypeIndex.Int16:
                    case TypeIndex.Int32:
                        functionDefinitions.Append("printf(\"%d\\n\", ");
                        WriteConversion(TypeIndex.Int32, arg);
                        break;
                    case TypeIndex.UInt8:
                    case TypeIndex.UInt16:
                    case TypeIndex.UInt32:
                        functionDefinitions.Append("printf(\"%u\\n\", ");
                        WriteConversion(TypeIndex.UInt32, arg);
                        break;
                    case TypeIndex.Int64:
                        functionDefinitions.Append("printf(\"%lld\\n\", ");
                        break;
                    case TypeIndex.UInt64:
                        functionDefinitions.Append("printf(\"%llu\\n\", ");
                        break;
                    case TypeIndex.Float:
                        functionDefinitions.Append("printf(\"%.*g\\n\", 9, ");
                        break;
                    case TypeIndex.Double:
                        functionDefinitions.Append("printf(\"%.*g\\n\", 17, ");
                        break;
                    default:
                        ref Type type = ref assemblyData->types[(int)arg.argumentType];
                        if (type.IsPointerType || type.IsSignatureType)
                        {
                            functionDefinitions.Append("printf(\"%p\\n\", (void*)");
                        }
                        else
                        {
                            functionDefinitions.Append("printf(\"");
                            functionDefinitions.Append(DeclareType(arg.argumentType));
                            functionDefinitions.AppendLine("\\n\");");
                            return;
                        }
                        break;
                }
                WriteArgument(arg);
                functionDefinitions.AppendLine(");");
            }

            private ExtendedArgument ReadArgument()
            {
                Header header = Read<Header>();
                ExtendedArgument result = new(header);

                if (result.header.Type == ArgumentType.Constant)
                {
                    ConstantType constantType = result.header.GetConstantType(out result.argumentType);
                    result.baseType = result.argumentType;
                    if ((header.InlineFlags & ArgumentInlineFlags.Zero) == ArgumentInlineFlags.None)
                    {
                        if ((header.InlineFlags & ArgumentInlineFlags.Packed) != ArgumentInlineFlags.None)
                        {
                            switch (constantType)
                            {
                                case ConstantType.Int16:
                                    result.literal.i16 = (Int16)PackedInteger.ReadSigned(ref iptr);
                                    break;
                                case ConstantType.UInt16:
                                    result.literal.u16 = (UInt16)PackedInteger.ReadUnsigned(ref iptr);
                                    break;

                                case ConstantType.Int32:
                                    result.literal.i32 = PackedInteger.ReadSigned(ref iptr);
                                    break;
                                case ConstantType.UInt32:
                                    result.literal.u32 = PackedInteger.ReadUnsigned(ref iptr);
                                    break;

                                case ConstantType.Int64:
                                    result.literal.i64 = PackedInteger.ReadSigned(ref iptr);
                                    break;
                                case ConstantType.UInt64:
                                    result.literal.u64 = PackedInteger.ReadUnsigned(ref iptr);
                                    break;

                                case ConstantType.Float:
                                    result.literal.f32 = PackedInteger.ReadSigned(ref iptr);
                                    break;
                                case ConstantType.Double:
                                    result.literal.f64 = PackedInteger.ReadSigned(ref iptr);
                                    break;

                                case ConstantType.Pointer:
                                    result.literal.vptr = (IntPtr)PackedInteger.ReadUnsigned(ref iptr);
                                    break;

                                case ConstantType.TypeSize:
                                    result.argumentType = BaseTypes.sizeType;
                                    result.literal.type = (TypeIndex)PackedInteger.ReadUnsigned(ref iptr);
                                    return result;

                                default:
                                    throw new Exception("Malformed constant type");
                            }
                        }
                        else
                        {
                            switch (result.argumentType)
                            {
                                case TypeIndex.Int8: result.literal.i8 = Read<Int8>(); break;
                                case TypeIndex.UInt8: result.literal.u8 = Read<UInt8>(); break;
                                case TypeIndex.Int16: result.literal.i16 = Read<Int16>(); break;
                                case TypeIndex.UInt16: result.literal.u16 = Read<UInt16>(); break;
                                case TypeIndex.Int32: result.literal.i32 = Read<Int32>(); break;
                                case TypeIndex.UInt32: result.literal.u32 = Read<UInt32>(); break;
                                case TypeIndex.Int64: result.literal.i64 = Read<Int64>(); break;
                                case TypeIndex.UInt64: result.literal.u64 = Read<UInt64>(); break;
                                case TypeIndex.Float: result.literal.f32 = Read<Single>(); break;
                                case TypeIndex.Double: result.literal.f64 = Read<Double>(); break;
                                case TypeIndex.VoidPointer: result.literal.vptr = Read<IntPtr>(); break;
                                default: throw new Exception("Malformed constant type");
                            }
                        }
                    }

                    return result;
                }
                else
                {
                    if ((header.InlineFlags & ArgumentInlineFlags.Zero) != ArgumentInlineFlags.None)
                    {
                        result.index = Constants.IndexMax;
                    }
                    else
                    {
                        result.index = PackedInteger.ReadUnsigned(ref iptr);
                    }

                    switch (header.Type)
                    {
                        case ArgumentType.Stackvar:
                            if (result.index == Constants.IndexMax)
                            {
                                result.index = currentRetvalStackIndex;
                                result.argumentType = retvalType;
                            }
                            else
                            {
                                result.argumentType = stackVars[(int)result.index].type;
                                result.index = GetStackVar(result.index);
                            }
                            break;
                        case ArgumentType.Parameter:
                            result.argumentType = parameterTypes[(int)result.index].type;
                            break;
                        case ArgumentType.Global:
                            result.argumentType = assemblyData->globals[(int)result.index].type;
                            break;
                        default:
                            throw new Exception("Malformed header type");
                    }
                    result.baseType = result.argumentType;

                    switch (header.Modifier)
                    {
                        case ArgumentModifier.DirectField:
                        case ArgumentModifier.IndirectField:
                            result.literal.offset = (OffsetIndex)PackedInteger.ReadUnsigned(ref iptr);
                            result.argumentType = assemblyData->offsets[(int)result.literal.offset].fieldType;
                            break;
                        case ArgumentModifier.Index:
                            result.literal.index = Read<nint>();
                            ref Type currentType = ref assemblyData->types[(int)result.argumentType];
                            if ((currentType.flags & TypeFlags.IsPointerType) != TypeFlags.None)
                            {
                                result.argumentType = currentType.generatedTypeInfo.pointerInfo.underlyingType;
                            }
                            else
                            {
                                result.argumentType = currentType.generatedTypeInfo.arrayInfo.underlyingType;
                            }
                            break;
                    }

                    switch (header.Prefix)
                    {
                        case ArgumentPrefix.Dereference:
                            result.argumentType = assemblyData->types[(int)result.argumentType].generatedTypeInfo.pointerInfo.underlyingType;
                            break;
                        case ArgumentPrefix.AddressOf:
                            result.argumentType = assemblyData->types[(int)result.argumentType].pointerType;
                            break;
                        case ArgumentPrefix.SizeOf:
                            result.argumentType = BaseTypes.sizeType;
                            break;
                    }

                    return result;
                }
            }
            private void WriteArgument(ExtendedArgument argument)
            {
                if (argument.header.Type == ArgumentType.Constant)
                {
                    if (argument.header.ConstantType == ConstantType.TypeSize)
                    {
                        functionDefinitions.Append("sizeof(");
                        DeclareType(argument.literal.type).Write(functionDefinitions);
                        functionDefinitions.Append(')');
                    }
                    else
                    {
                        WriteLiteral(functionDefinitions, argument.argumentType, argument.literal);
                    }
                }
                else
                {
                    switch (argument.header.Prefix)
                    {
                        case ArgumentPrefix.Dereference:
                            functionDefinitions.Append('*');
                            break;
                        case ArgumentPrefix.AddressOf:
                            functionDefinitions.Append('&');
                            break;
                        case ArgumentPrefix.SizeOf:
                            functionDefinitions.Append("sizeof(");
                            break;
                    }

                    switch (argument.header.Type)
                    {
                        case ArgumentType.Stackvar:
                            WriteVariable(argument.index);
                            break;
                        case ArgumentType.Parameter:
                            functionDefinitions.Append($"${argument.index}{ParamPostfix}");
                            break;
                        case ArgumentType.Global:
                            functionDefinitions.Append(declaredGlobals[(int)argument.index].declaration);
                            break;
                    }

                    switch (argument.header.Modifier)
                    {
                        case ArgumentModifier.DirectField:
                            functionDefinitions.Append('.');
                            AppendOffset(functionDefinitions, argument.literal.offset);
                            break;
                        case ArgumentModifier.IndirectField:
                            functionDefinitions.Append("->");
                            AppendOffset(functionDefinitions, argument.literal.offset);
                            break;
                        case ArgumentModifier.Index:
                            if (assemblyData->types[(int)argument.baseType].IsArrayType)
                            {
                                functionDefinitions.Append(".data[");
                            }
                            else
                            {
                                functionDefinitions.Append('[');
                            }
                            functionDefinitions.Append(argument.literal.index);
                            functionDefinitions.Append(']');
                            break;
                    }

                    if (argument.header.Prefix == ArgumentPrefix.SizeOf)
                    {
                        functionDefinitions.Append(')');
                    }
                }
            }
            private void WriteLiteral(StringBuilder writer, TypeIndex type, Literal literal)
            {
                void EnsureFloatingPoint(int start)
                {
                    // A C literal without '.' or an exponent is an integer, which also drops the sign of -0
                    for (int i = start; i < writer.Length; i++)
                    {
                        char c = writer[i];
                        if (c == '.' || c == 'e' || c == 'E')
                        {
                            return;
                        }
                    }
                    writer.Append(".0");
                }
                switch (type)
                {
                    case TypeIndex.Int8:
                        writer.Append(literal.i8);
                        break;
                    case TypeIndex.UInt8:
                        writer.Append(literal.u8);
                        break;
                    case TypeIndex.Int16:
                        writer.Append(literal.i16);
                        break;
                    case TypeIndex.UInt16:
                        writer.Append(literal.u16);
                        break;
                    case TypeIndex.Int32:
                        writer.Append(literal.i32);
                        break;
                    case TypeIndex.UInt32:
                        writer.Append(literal.u32);
                        break;
                    case TypeIndex.Int64:
                        writer.Append(literal.i64);
                        break;
                    case TypeIndex.UInt64:
                        writer.Append(literal.u64);
                        break;
                    case TypeIndex.Float:
                        if (float.IsNaN(literal.f32))
                        {
                            writer.Append("NAN");
                        }
                        else if (float.IsPositiveInfinity(literal.f32))
                        {
                            writer.Append("INFINITY");
                        }
                        else if (float.IsNegativeInfinity(literal.f32))
                        {
                            writer.Append("-INFINITY");
                        }
                        else
                        {
                            int len = writer.Length;
                            writer.AppendFormat(CultureInfo.InvariantCulture, "{0:G9}", literal.f32);
                            EnsureFloatingPoint(len);
                            writer.Append('f');
                        }
                        break;
                    case TypeIndex.Double:
                        if (double.IsNaN(literal.f64))
                        {
                            writer.Append("NAN");
                        }
                        else if (double.IsPositiveInfinity(literal.f64))
                        {
                            writer.Append("INFINITY");
                        }
                        else if (double.IsNegativeInfinity(literal.f64))
                        {
                            writer.Append("-INFINITY");
                        }
                        else
                        {
                            int len = writer.Length;
                            writer.AppendFormat(CultureInfo.InvariantCulture, "{0:G17}", literal.f64);
                            EnsureFloatingPoint(len);
                        }
                        break;
                    case TypeIndex.VoidPointer:
                        if (literal.u64 == 0)
                        {
                            writer.Append("NULL");
                        }
                        else
                        {
                            writer.Append("0x");
                            if (BaseTypes.pointerSize == 4)
                            {
                                writer.AppendFormat("{0:x}", literal.u32);
                            }
                            else
                            {
                                writer.AppendFormat("{0:x}", literal.u64);
                            }
                        }
                        break;
                    default:
                        throw new Exception("Malformed constant type");
                }
            }
            private void AppendOffset(StringBuilder writer, OffsetIndex offsetIndex)
            {
                ref Offset offset = ref assemblyData->offsets[(int)offsetIndex];
                TypeIndex baseType = offset.parentType;
                ref Field field = ref assemblyData->types[(int)baseType].fields[offset.address[0]];
                writer.Append(assemblyData->GetString(field.identifier));
                baseType = field.type;
                for (int i = 1; i < offset.address.Length; i++)
                {
                    writer.Append('.');
                    field = ref assemblyData->types[(int)baseType].fields[offset.address[i]];
                    writer.Append(assemblyData->GetString(field.identifier));
                    baseType = field.type;
                }
            }

            private void WriteVariable(uint index)
            {
                functionDefinitions.Append($"${index}{StackVarPostfix}");
            }
            private void WriteConversion(TypeIndex dstType, TypeIndex operandType)
            {
                WriteConversion(functionDefinitions, dstType, operandType);
            }
            private void WriteConversion(TypeIndex dstType, in ExtendedArgument operand)
            {
                WriteConversion(functionDefinitions, dstType, operand.argumentType);
            }
            private void WriteConversion(StringBuilder writer, TypeIndex dstType, TypeIndex operandType)
            {
                if (operandType != dstType)
                {
                    WriteConversion(writer, dstType);
                }
            }
            private void WriteConversion(StringBuilder writer, TypeIndex dstType)
            {
                writer.Append('(');
                writer.Append(DeclareType(dstType));
                writer.Append(')');
            }

            private LabelIndex ReadLabel()
            {
                return Read<LabelIndex>();
            }
            private void WriteLabel(LabelIndex labelIndex)
            {
                functionDefinitions.Append('L');
                functionDefinitions.Append((uint)labelIndex);
            }
        }

        public static void Export(PropaneAssembly assembly, Stream output, PropaneRuntimeLibrary? runtimeLibrary = null, ReadOnlySpan<char> additionalIncludes = default)
        {
            ReadOnlySpan<byte> assemblyData = assembly.GetData();

            AssemblyData.ValidateData(assemblyData, runtimeLibrary);

            _ = new STDCExporter(assemblyData, output, runtimeLibrary, additionalIncludes);
        }
    }
}