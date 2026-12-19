using PropaneDotNet.Core;
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace PropaneDotNet.Toolchain
{
    using Int8 = sbyte;
    using UInt8 = byte;

    internal unsafe ref struct PTFExporter
    {
        private static readonly string[] opCodeStr;

        static PTFExporter()
        {
            opCodeStr = new string[(int)OpCode.Dump + 1];
            for (int i = 0; i < opCodeStr.Length; i++)
            {
                opCodeStr[i] = ((OpCode)i).ToString().ToLower();
            }
        }

        private readonly PropaneIntermediate intermediate;
        private readonly StringBuilder typeDeclarations;
        private readonly StringBuilder typeDefinitions;
        private readonly StringBuilder functionDeclarations;
        private readonly StringBuilder constantDefinitions;
        private readonly StringBuilder globalDefinitions;
        private readonly StringBuilder functionDefinitions;
        private readonly bool[] typesDeclared;
        private readonly bool[] functionsDeclared;

        public PTFExporter(PropaneIntermediate intermediate, Stream output)
        {
            this.intermediate = intermediate;
            typeDeclarations = new();
            typeDefinitions = new();
            functionDeclarations = new();
            constantDefinitions = new();
            globalDefinitions = new();
            functionDefinitions = new();
            typesDeclared = new bool[intermediate.types.Count];
            functionsDeclared = new bool[intermediate.functions.Count];
            currentFunction = null!;

            for (int i = 0; i < BaseTypes.BaseTypeCount; i++)
            {
                typesDeclared[i] = true;
            }

            foreach (var type in intermediate.types)
            {
                if (!type.IsBaseType && !type.flags.IsGeneratedType && type.TryGetDefinition(out var definition))
                {
                    typesDeclared[(int)type.index] = true;
                    typeDefinitions.Append("struct ");
                    typeDefinitions.Append(intermediate.GetName(type));
                    if (definition.desiredPacking != 0)
                    {
                        typeDefinitions.Append($" pack {definition.desiredPacking}");
                    }
                    typeDefinitions.AppendLine(" def");
                    {
                        for (int i = 0; i < definition.fields.Length; i++)
                        {
                            IntermediateField fieldInfo = intermediate.fields.Get(definition.fields[i]);
                            typeDefinitions.AppendSingleIndent();
                            WriteTypeName(typeDefinitions, fieldInfo.fieldType);
                            typeDefinitions.Append(' ');
                            typeDefinitions.Append(intermediate.GetName(fieldInfo.identifier));
                            typeDefinitions.AppendLine();
                        }
                    }
                    typeDefinitions.AppendLine("end");
                    typeDefinitions.AppendLine();
                }
            }
            foreach (var global in intermediate.globals)
            {
                if (global.TryGetDefinition(out var definition))
                {
                    StringBuilder writer = global.flags.IsConstant ? constantDefinitions : globalDefinitions;
                    writer.AppendSingleIndent();
                    WriteTypeName(writer, global.type);
                    writer.Append(' ');
                    writer.Append(intermediate.GetName(global.identifier));
                    writer.Append(" def");
                    for (int i = 0; i < definition.values.Length; i++)
                    {
                        writer.Append(' ');
                        WriteArgument(writer, definition.values[i]);
                    }
                    writer.AppendLine(" end");
                }
            }
            foreach (var function in intermediate.functions)
            {
                if (function.TryGetDefinition(out var definition))
                {
                    functionsDeclared[(int)function.index] = true;

                    var signature = intermediate.signatures.Get(function.signature);
                    functionDefinitions.Append("function ");
                    functionDefinitions.Append(intermediate.GetName(function));
                    if (signature.returnType != TypeIndex.Void)
                    {
                        functionDefinitions.Append(" returns ");
                        WriteTypeName(functionDefinitions, signature.returnType);
                    }

                    if (signature.parameters.Length > 0)
                    {
                        functionDefinitions.AppendLine();
                        functionDefinitions.AppendSingleIndent();
                        functionDefinitions.AppendLine("param");
                        for (int i = 0; i < signature.parameters.Length; i++)
                        {
                            functionDefinitions.AppendDoubleIndent();
                            functionDefinitions.Append(i);
                            functionDefinitions.Append(": ");
                            WriteTypeName(functionDefinitions, signature.parameters[i]);
                            functionDefinitions.AppendLine();
                        }
                        functionDefinitions.AppendSingleIndent();
                        functionDefinitions.AppendLine("end");
                        functionDefinitions.AppendLine();
                        functionDefinitions.AppendSingleIndent();
                        functionDefinitions.AppendLine("def");
                        functionDefinitions.AppendLine();
                    }
                    else
                    {
                        functionDefinitions.AppendLine(" def");
                    }

                    if (definition.stack.Length > 0)
                    {
                        functionDefinitions.AppendSingleIndent();
                        functionDefinitions.AppendLine("stack");
                        for (int i = 0; i < definition.stack.Length; i++)
                        {
                            functionDefinitions.AppendDoubleIndent();
                            functionDefinitions.Append(i);
                            functionDefinitions.Append(": ");
                            WriteTypeName(functionDefinitions, definition.stack[i]);
                            functionDefinitions.AppendLine();
                        }
                        functionDefinitions.AppendSingleIndent();
                        functionDefinitions.AppendLine("end");
                        functionDefinitions.AppendLine();
                    }

                    WriteFunctionBody(definition);

                    functionDefinitions.AppendLine("end");
                    functionDefinitions.AppendLine();
                }
            }

            using (StreamWriter writer = new(output, Encoding.UTF8))
            {
                if (typeDeclarations.Length > 0)
                {
                    writer.Write(typeDeclarations);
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
                    writer.WriteLine("constant");
                    writer.Write(constantDefinitions);
                    writer.WriteLine("end");
                    writer.WriteLine();
                }
                if (globalDefinitions.Length > 0)
                {
                    writer.WriteLine("global");
                    writer.Write(globalDefinitions);
                    writer.WriteLine("end");
                    writer.WriteLine();
                }
                if (functionDefinitions.Length > 0)
                {
                    writer.Write(functionDefinitions);
                }
            }
        }


        private byte* iptr;
        private IntermediateFunction.Definition currentFunction;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private T Read<T>() where T : unmanaged
        {
            T result = *(T*)iptr;
            iptr += sizeof(T);
            return result;
        }


        private void WriteTypeName(StringBuilder output, TypeIndex type)
        {
            IntermediateType typeInfo = intermediate.types.Get(type);
            if (typeInfo.flags.IsGeneratedType)
            {
                var generatedTypeInfo = typeInfo.GetDefinitionSafe().generatedTypeInfo;
                if (typeInfo.flags.IsPointerType)
                {
                    WriteTypeName(output, generatedTypeInfo.pointerInfo.underlyingType);
                    output.Append('*');
                }
                else if (typeInfo.flags.IsArrayType)
                {
                    var arrayInfo = generatedTypeInfo.arrayInfo;
                    WriteTypeName(output, arrayInfo.underlyingType);
                    output.Append('[');
                    output.Append((ulong)arrayInfo.arraySize);
                    output.Append(']');
                }
                else
                {
                    var signature = intermediate.signatures.Get(generatedTypeInfo.signatureInfo.signatureIndex);
                    WriteTypeName(output, signature.returnType);
                    if (signature.parameters.Length > 0)
                    {
                        output.Append('(');
                        WriteTypeName(output, signature.parameters[0]);
                        for (int i = 1; i < signature.parameters.Length; i++)
                        {
                            output.Append(", ");
                            WriteTypeName(output, signature.parameters[i]);
                        }
                        output.Append(")*");
                    }
                    else
                    {
                        output.Append("()*");
                    }
                }
            }
            else
            {
                if (!typesDeclared[(int)type])
                {
                    typeDeclarations.Append("struct ");
                    typeDeclarations.Append(intermediate.GetName(typeInfo));
                    typeDeclarations.AppendLine();
                    typesDeclared[(int)type] = true;
                }
                output.Append(intermediate.GetName(typeInfo));
            }
        }

        private void WriteFunctionBody(IntermediateFunction.Definition function)
        {
            fixed (byte* bytecodePtr = function.bytecode)
            {
                try
                {
                    currentFunction = function;
                    byte* ibeg = bytecodePtr;
                    byte* iend = ibeg + function.bytecode.Length;
                    iptr = ibeg;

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
                            functionDefinitions.AppendLine($"L{labelIndex}:");
                            labelIndex++;
                        }

                        OpCode op = Read<OpCode>();
                        functionDefinitions.AppendSingleIndent();
                        functionDefinitions.Append(opCodeStr[(int)op]);
                        switch (op)
                        {
                            case OpCode.Noop:
                            case OpCode.Ret:
                                break;

                            case OpCode.Not:
                            case OpCode.Neg:
                            case OpCode.Cze:
                            case OpCode.Cnz:
                            case OpCode.Dump:
                            case OpCode.Retv:
                                functionDefinitions.Append(' ');
                                WriteArgument(functionDefinitions);
                                break;

                            case OpCode.Set:
                            case OpCode.Conv:
                            case OpCode.Mul:
                            case OpCode.Div:
                            case OpCode.Mod:
                            case OpCode.Add:
                            case OpCode.Sub:
                            case OpCode.Lsh:
                            case OpCode.Rsh:
                            case OpCode.And:
                            case OpCode.Xor:
                            case OpCode.Or:
                            case OpCode.Padd:
                            case OpCode.Psub:
                            case OpCode.Pdif:
                            case OpCode.Ceq:
                            case OpCode.Cne:
                            case OpCode.Cgt:
                            case OpCode.Cge:
                            case OpCode.Clt:
                            case OpCode.Cle:
                                functionDefinitions.Append(' ');
                                WriteArgument(functionDefinitions);
                                functionDefinitions.Append(' ');
                                WriteArgument(functionDefinitions);
                                break;

                            case OpCode.Br:
                                functionDefinitions.Append(' ');
                                WriteLabel(functionDefinitions);
                                break;

                            case OpCode.Beq:
                            case OpCode.Bne:
                            case OpCode.Bgt:
                            case OpCode.Bge:
                            case OpCode.Blt:
                            case OpCode.Ble:
                                functionDefinitions.Append(' ');
                                WriteLabel(functionDefinitions);
                                functionDefinitions.Append(' ');
                                WriteArgument(functionDefinitions);
                                functionDefinitions.Append(' ');
                                WriteArgument(functionDefinitions);
                                break;

                            case OpCode.Bze:
                            case OpCode.Bnz:
                                functionDefinitions.Append(' ');
                                WriteLabel(functionDefinitions);
                                functionDefinitions.Append(' ');
                                WriteArgument(functionDefinitions);
                                break;

                            case OpCode.Sw:
                                functionDefinitions.Append(' ');
                                WriteArgument(functionDefinitions);
                                uint labelCount = Read<uint>();
                                for (int i = 0; i < labelCount; i++)
                                {
                                    functionDefinitions.Append(' ');
                                    WriteLabel(functionDefinitions);
                                }
                                break;

                            case OpCode.Call:
                                functionDefinitions.Append(' ');
                                FunctionIndex callFunction = (FunctionIndex)function.unresolved[(int)Read<FunctionIndex>()].Index;
                                if (!functionsDeclared[(int)callFunction])
                                {
                                    DeclareFunction(intermediate.functions.Get(callFunction));
                                }
                                functionDefinitions.Append(intermediate.GetName(callFunction));
                                byte argCount = Read<byte>();
                                for (int i = 0; i < argCount; i++)
                                {
                                    functionDefinitions.Append(' ');
                                    WriteArgument(functionDefinitions);
                                }
                                break;
                            case OpCode.Callv:
                                functionDefinitions.Append(' ');
                                WriteArgument(functionDefinitions);
                                argCount = Read<byte>();
                                for (int i = 0; i < argCount; i++)
                                {
                                    functionDefinitions.Append(' ');
                                    WriteArgument(functionDefinitions);
                                }
                                break;
                        }
                        functionDefinitions.AppendLine();
                    }
                    // Labels placed after the last instruction
                    while (labelIndex < function.labels.Length)
                    {
                        if ((uint)(iptr - ibeg) != function.labels[labelIndex])
                        {
                            throw new Exception("Invalid label offset");
                        }
                        functionDefinitions.AppendLine();
                        functionDefinitions.AppendLine($"L{labelIndex}:");
                        labelIndex++;
                    }
                }
                finally
                {
                    currentFunction = null!;
                }
            }
        }
        private void DeclareFunction(IntermediateFunction function)
        {
            functionsDeclared[(int)function.index] = true;

            if (function.flags.IsExternal)
            {
                functionDeclarations.Append("import ");
            }
            var signature = intermediate.signatures.Get(function.signature);
            functionDeclarations.Append("function ");
            functionDeclarations.Append(intermediate.GetName(function));
            if (signature.returnType != TypeIndex.Void)
            {
                functionDeclarations.Append(" returns ");
                WriteTypeName(functionDeclarations, signature.returnType);
            }

            if (signature.parameters.Length > 0)
            {
                functionDeclarations.AppendLine();
                functionDeclarations.AppendSingleIndent();
                functionDeclarations.AppendLine("param");
                for (int i = 0; i < signature.parameters.Length; i++)
                {
                    functionDeclarations.AppendDoubleIndent();
                    functionDeclarations.Append(i);
                    functionDeclarations.Append(": ");
                    WriteTypeName(functionDeclarations, signature.parameters[i]);
                    functionDeclarations.AppendLine();
                }
                functionDeclarations.AppendSingleIndent();
                functionDeclarations.AppendLine("end");
            }
            else
            {
                functionDeclarations.AppendLine();
            }
        }

        private void WriteArgument(StringBuilder output, Argument argument)
        {
            switch (argument.header.Prefix)
            {
                case ArgumentPrefix.Dereference:
                    output.Append('*');
                    break;
                case ArgumentPrefix.AddressOf:
                    output.Append('&');
                    break;
                case ArgumentPrefix.SizeOf:
                    output.Append('!');
                    if (argument.header.Type == ArgumentType.Constant)
                    {
                        if (currentFunction == null)
                        {
                            output.Append(intermediate.GetName((TypeIndex)argument.header.Index));
                        }
                        else
                        {
                            output.Append(intermediate.GetName((TypeIndex)currentFunction.unresolved[(int)argument.header.ConstantType].Index));
                        }
                        return;
                    }
                    break;
            }

            switch (argument.header.Type)
            {
                case ArgumentType.Stackvar:
                    if (argument.header.Index == Constants.IndexMax)
                    {
                        output.Append("{^}");
                    }
                    else
                    {
                        output.Append('{');
                        output.Append(argument.header.Index);
                        output.Append('}');
                    }
                    break;
                case ArgumentType.Parameter:
                    output.Append('(');
                    output.Append(argument.header.Index);
                    output.Append(')');
                    break;
                case ArgumentType.Global:
                    if (currentFunction == null)
                    {
                        if (argument.header.FunctionAddressFlag)
                        {
                            FunctionIndex functionIndex = (FunctionIndex)argument.header.Index;
                            if (!functionsDeclared[(int)functionIndex])
                            {
                                DeclareFunction(intermediate.functions.Get(functionIndex));
                            }
                            output.Append(intermediate.GetName(functionIndex));
                        }
                        else
                        {
                            output.Append(intermediate.GetName((GlobalIndex)argument.header.Index));
                        }
                    }
                    else
                    {
                        UnresolvedIndex unresolved = currentFunction.unresolved[(int)argument.header.Index];
                        if (unresolved.Type == UnresolvedType.Function)
                        {
                            FunctionIndex functionIndex = (FunctionIndex)unresolved.Index;
                            if (!functionsDeclared[(int)functionIndex])
                            {
                                DeclareFunction(intermediate.functions.Get(functionIndex));
                            }
                            output.Append(intermediate.GetName(functionIndex));
                        }
                        else
                        {
                            output.Append(intermediate.GetName((GlobalIndex)unresolved.Index));
                        }
                    }
                    break;
                case ArgumentType.Constant:
                    argument.literal.ToString(argument.header.ConstantType, output);
                    break;
            }

            switch (argument.header.Modifier)
            {
                case ArgumentModifier.DirectField:
                case ArgumentModifier.IndirectField:
                    if (argument.header.Modifier == ArgumentModifier.IndirectField)
                    {
                        output.Append("->");
                    }
                    else
                    {
                        output.Append('.');
                    }
                    IntermediateOffset offset = intermediate.offsets.Get(argument.literal.offset);
                    IntermediateType currentType = intermediate.types.Get(offset.parentType);
                    IntermediateField currentField = intermediate.fields.Get(currentType.GetDefinitionSafe().fields[offset.address[0]]);
                    output.Append(intermediate.GetName(currentField.identifier));
                    for (int i = 1; i < offset.address.Length; i++)
                    {
                        currentType = intermediate.types.Get(currentField.fieldType);
                        currentField = intermediate.fields.Get(currentType.GetDefinitionSafe().fields[offset.address[i]]);
                        output.Append('.');
                        output.Append(intermediate.GetName(currentField.identifier));
                    }
                    break;
                case ArgumentModifier.Index:
                    output.Append('[');
                    output.Append(argument.literal.index);
                    output.Append(']');
                    break;
            }
        }
        private void WriteArgument(StringBuilder output)
        {
            Argument argument = new();
            argument.header = Read<PackedHeader>();
            if (argument.header.Type == ArgumentType.Constant)
            {
                switch (argument.header.ConstantType)
                {
                    case TypeIndex.Int8:
                        argument.literal.i8 = Read<Int8>();
                        break;
                    case TypeIndex.UInt8:
                        argument.literal.u8 = Read<UInt8>();
                        break;
                    case TypeIndex.Int16:
                        argument.literal.i16 = Read<Int16>();
                        break;
                    case TypeIndex.UInt16:
                        argument.literal.u16 = Read<UInt16>();
                        break;
                    case TypeIndex.Int32:
                        argument.literal.i32 = Read<Int32>();
                        break;
                    case TypeIndex.UInt32:
                        argument.literal.u32 = Read<UInt32>();
                        break;
                    case TypeIndex.Int64:
                        argument.literal.i64 = Read<Int64>();
                        break;
                    case TypeIndex.UInt64:
                        argument.literal.u64 = Read<UInt64>();
                        break;
                    case TypeIndex.Float:
                        argument.literal.f32 = Read<Single>();
                        break;
                    case TypeIndex.Double:
                        argument.literal.f64 = Read<Double>();
                        break;
                    case TypeIndex.VoidPointer:
                        argument.literal.vptr = Read<IntPtr>();
                        break;
                    default:
                        throw new Exception("Malformed constant type");
                }
            }
            else
            {
                switch (argument.header.Modifier)
                {
                    case ArgumentModifier.DirectField:
                    case ArgumentModifier.IndirectField:
                        argument.literal.offset = Read<OffsetIndex>();
                        if (currentFunction != null)
                        {
                            argument.literal.offset = (OffsetIndex)currentFunction.unresolved[(int)argument.literal.offset].Index;
                        }
                        break;
                    case ArgumentModifier.Index:
                        argument.literal.index = Read<nint>();
                        break;
                }
            }
            WriteArgument(output, argument);
        }
        private void WriteLabel(StringBuilder output)
        {
            output.Append($"L{(uint)Read<LabelIndex>()}");
        }

        public void Dispose()
        {

        }
    }
}