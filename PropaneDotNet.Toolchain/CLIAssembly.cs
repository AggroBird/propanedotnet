using PropaneDotNet.Core;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace PropaneDotNet.Toolchain
{
    using ILOpCode = System.Reflection.Emit.OpCode;
    using Int8 = SByte;
    using OpCode = Core.OpCode;
    using SystemType = System.Type;
    using Type = Core.Type;
    using UInt8 = Byte;

    public static class CLIAssembly
    {
        private struct ExtendedArgument(Header header)
        {
            public Header header = header;
            public uint index;
            public Literal literal;
            public TypeIndex argumentType = TypeIndex.Invalid;
            public TypeIndex baseType = TypeIndex.Invalid;
            public FieldInfo fieldInfo = null!;

            public override string ToString()
            {
                return new Argument(new PackedHeader(header, index), literal).ToString();
            }
        }

        private unsafe ref struct CLIFunctionExporter
        {
            public CLIFunctionExporter(CLIAssemblyExporter exporter, ref Function function, ref Signature signature, MethodBuilder methodBuilder)
            {
                this.exporter = exporter;

                generator = methodBuilder.GetILGenerator();
                this.function = ref function;
                this.signature = ref signature;

                iptr = function.bytecode.GetPointer();
                iend = iptr + function.bytecode.Length;

                labels = new Label[function.labels.Length];
                for (int i = 0; i < labels.Length; i++)
                {
                    labels[i] = generator.DefineLabel();
                }

                Export();
            }

            private readonly CLIAssemblyExporter exporter;
            private readonly ILGenerator generator;
            private ref Function function;
            private ref Signature signature;
            private uint* stackvarIndices;
            private uint lastStackIndex = 0;
            private byte* iptr;
            private readonly byte* iend;
            private TypeIndex retvalType = TypeIndex.Void;
            private uint currentRetvalStackIndex = ~0u;
            private readonly Dictionary<TypeIndex, uint> retvalStackVars = new();
            private readonly Label[] labels;
            private readonly Buffer<Label> switchLabelBuffer = new();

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
                        generator.DeclareLocal(exporter.exportTypes[(int)returnType].type);
                        retvalStackVars[returnType] = value = lastStackIndex++;
                    }
                    currentRetvalStackIndex = value;
                    WriteStackvar(value);
                }
                return currentRetvalStackIndex;
            }
            private void ClearReturnValue()
            {
                retvalType = TypeIndex.Void;
                currentRetvalStackIndex = ~0u;
            }


            private void Export()
            {
                fixed (uint* ptr = exporter.GetStackvarBuffer(function.stack.Length))
                {
                    stackvarIndices = ptr;

                    byte* ibeg = iptr;
                    int labelIndex = 0;
                    bool hasReturned = false;
                    while (iptr < iend)
                    {
                        uint instructionOffset = (uint)(iptr - ibeg);
                        while (labelIndex < function.labels.Length && instructionOffset >= function.labels[labelIndex])
                        {
                            if (instructionOffset != function.labels[labelIndex])
                            {
                                throw new Exception("Invalid label offset");
                            }
                            generator.MarkLabel(labels[labelIndex]);
                            labelIndex++;
                        }

                        OpCode op = Read<OpCode>();
                        hasReturned = false;
                        switch (op)
                        {
                            case OpCode.Noop:
                                generator.Emit(OpCodes.Nop);
                                break;

                            case OpCode.Set:
                            case OpCode.Conv:
                            {
                                ExtendedArgument lhs = ReadArgument();
                                ExtendedArgument rhs = ReadArgument();
                                LoadArgument(ref lhs, false, false);
                                LoadArgument(ref rhs, true, false);
                                WriteAssignmentConversion(lhs.argumentType, rhs.argumentType);
                                WriteDestination(lhs);
                            }
                            break;

                            case OpCode.Not: WriteOneArgumentArithmeticExpression(OpCodes.Not); break;
                            case OpCode.Neg: WriteOneArgumentArithmeticExpression(OpCodes.Neg); break;
                            case OpCode.Mul: WriteTwoArgumentArithmeticExpression(OpCodes.Mul); break;
                            case OpCode.Div: WriteTwoArgumentArithmeticExpression(OpCodes.Div, OpCodes.Div_Un); break;
                            case OpCode.Mod: WriteTwoArgumentArithmeticExpression(OpCodes.Rem, OpCodes.Rem_Un); break;
                            case OpCode.Add: WriteTwoArgumentArithmeticExpression(OpCodes.Add); break;
                            case OpCode.Sub: WriteTwoArgumentArithmeticExpression(OpCodes.Sub); break;
                            case OpCode.Lsh: WriteTwoArgumentArithmeticExpression(OpCodes.Shl, isShift: true); break;
                            case OpCode.Rsh: WriteTwoArgumentArithmeticExpression(OpCodes.Shr, OpCodes.Shr_Un, isShift: true); break;
                            case OpCode.And: WriteTwoArgumentArithmeticExpression(OpCodes.And); break;
                            case OpCode.Xor: WriteTwoArgumentArithmeticExpression(OpCodes.Xor); break;
                            case OpCode.Or: WriteTwoArgumentArithmeticExpression(OpCodes.Or); break;

                            case OpCode.Padd: WriteTwoArgumentPointerExpression(OpCodes.Add); break;
                            case OpCode.Psub: WriteTwoArgumentPointerExpression(OpCodes.Sub); break;
                            case OpCode.Pdif:
                            {
                                ExtendedArgument lhs = ReadArgument();
                                ExtendedArgument rhs = ReadArgument();
                                LoadArgument(ref lhs, true, false);
                                generator.Emit(OpCodes.Conv_I);
                                LoadArgument(ref rhs, true, false);
                                generator.Emit(OpCodes.Conv_I);
                                generator.Emit(OpCodes.Sub);
                                exporter.LoadSizeOfI(generator, exporter.assemblyData->types[(int)lhs.argumentType].generatedTypeInfo.pointerInfo.underlyingType);
                                generator.Emit(OpCodes.Div);
                                generator.Emit(BaseTypes.offsetType == TypeIndex.Int32 ? OpCodes.Conv_I4 : OpCodes.Conv_I8);
                                SetReturnValue(BaseTypes.offsetType);
                            }
                            break;

                            case OpCode.Ceq: WriteTwoArgumentComparisonExpression(OpCodes.Ceq, false); break;
                            case OpCode.Cne: WriteTwoArgumentComparisonExpression(OpCodes.Ceq, true); break;
                            case OpCode.Cgt: WriteTwoArgumentComparisonExpression(OpCodes.Cgt, OpCodes.Cgt_Un, false, false); break;
                            case OpCode.Cge: WriteTwoArgumentComparisonExpression(OpCodes.Clt, OpCodes.Clt_Un, true, true); break;
                            case OpCode.Clt: WriteTwoArgumentComparisonExpression(OpCodes.Clt, OpCodes.Clt_Un, false, false); break;
                            case OpCode.Cle: WriteTwoArgumentComparisonExpression(OpCodes.Cgt, OpCodes.Cgt_Un, true, true); break;
                            case OpCode.Cze: WriteOneArgumentComparisonExpression(false, true); break;
                            case OpCode.Cnz: WriteOneArgumentComparisonExpression(true, true); break;

                            case OpCode.Br:
                            {
                                LabelIndex label = Read<LabelIndex>();
                                generator.Emit(OpCodes.Br, labels[(int)label]);
                                ClearReturnValue();
                            }
                            break;
                            case OpCode.Beq: WriteTwoArgumentBranchExpression(OpCodes.Beq); break;
                            case OpCode.Bne: WriteTwoArgumentBranchExpression(OpCodes.Bne_Un); break;
                            case OpCode.Bgt: WriteTwoArgumentBranchExpression(OpCodes.Bgt, OpCodes.Bgt_Un); break;
                            case OpCode.Bge: WriteTwoArgumentBranchExpression(OpCodes.Bge, OpCodes.Bge_Un); break;
                            case OpCode.Blt: WriteTwoArgumentBranchExpression(OpCodes.Blt, OpCodes.Blt_Un); break;
                            case OpCode.Ble: WriteTwoArgumentBranchExpression(OpCodes.Ble, OpCodes.Ble_Un); break;
                            case OpCode.Bze: WriteOneArgumentBranchExpression(false); break;
                            case OpCode.Bnz: WriteOneArgumentBranchExpression(true); break;

                            case OpCode.Sw:
                            {
                                ExtendedArgument lhs = ReadArgument();
                                LoadArgument(ref lhs, true, false);
                                WriteAssignmentConversion(TypeIndex.UInt32, lhs.argumentType);

                                uint labelCount = PackedInteger.ReadUnsigned(ref iptr);
                                switchLabelBuffer.Length = (int)labelCount;
                                for (int i = 0; i < switchLabelBuffer.Length; i++)
                                {
                                    switchLabelBuffer[i] = labels[(int)Read<LabelIndex>()];
                                }
                                generator.Emit(OpCodes.Switch, switchLabelBuffer.AsSpan().ToArray());
                                ClearReturnValue();
                            }
                            break;

                            case OpCode.Call:
                            {
                                FunctionIndex functionIndex = Read<FunctionIndex>();
                                byte argumentCount = Read<byte>();
                                ref Function callFunction = ref exporter.assemblyData->functions[(int)functionIndex];
                                ref Signature callSignature = ref exporter.assemblyData->signatures[(int)callFunction.signature];
                                MethodInfo callFunctionInfo = exporter.ResolveFunctionRecursive(ref callFunction);
                                for (int i = 0; i < argumentCount; i++)
                                {
                                    ExtendedArgument rhs = ReadArgument();
                                    LoadArgument(ref rhs, true, false);
                                    WriteAssignmentConversion(callSignature.parameters[i].type, rhs.argumentType);
                                }
                                generator.Emit(OpCodes.Call, callFunctionInfo);
                                SetReturnValue(callSignature.returnType);
                            }
                            break;
                            case OpCode.Callv:
                            {
                                ExtendedArgument function = ReadArgument();
                                byte argumentCount = Read<byte>();
                                ref Signature callSignature = ref exporter.assemblyData->signatures[(int)exporter.assemblyData->types[(int)function.argumentType].generatedTypeInfo.signatureInfo.signatureIndex];
                                for (int i = 0; i < argumentCount; i++)
                                {
                                    ExtendedArgument rhs = ReadArgument();
                                    LoadArgument(ref rhs, true, false);
                                    WriteAssignmentConversion(callSignature.parameters[i].type, rhs.argumentType);
                                }
                                SystemType[] parameters = new SystemType[callSignature.parameters.Length];
                                for (int i = 0; i < parameters.Length; i++)
                                {
                                    parameters[i] = exporter.exportTypes[(int)callSignature.parameters[i].type].type;
                                }
                                LoadArgument(ref function, true, false);
                                generator.EmitCalli(OpCodes.Calli, CallingConventions.Standard, exporter.exportTypes[(int)callSignature.returnType].type, parameters, null);
                                SetReturnValue(callSignature.returnType);
                            }
                            break;

                            case OpCode.Ret:
                            {
                                generator.Emit(OpCodes.Ret);
                                hasReturned = true;
                            }
                            break;
                            case OpCode.Retv:
                            {
                                ExtendedArgument rhs = ReadArgument();
                                LoadArgument(ref rhs, true, false);
                                WriteAssignmentConversion(signature.returnType, rhs.argumentType);
                                generator.Emit(OpCodes.Ret);
                                hasReturned = true;
                            }
                            break;

                            case OpCode.Dump:
                            {
                                ExtendedArgument rhs = ReadArgument();
                                LoadArgument(ref rhs, true, false);
                                ref Type type = ref exporter.assemblyData->types[(int)rhs.argumentType];
                                if (type.IsPointerType || type.IsSignatureType)
                                {
                                    generator.Emit(OpCodes.Box, typeof(IntPtr));
                                }
                                else
                                {
                                    generator.Emit(OpCodes.Box, exporter.exportTypes[(int)rhs.argumentType].type);
                                }
                                generator.Emit(OpCodes.Call, exporter.consoleLogMethod);
                            }
                            break;

                            default:
                                throw new Exception($"Malformed opcode: {op}");
                        }
                    }
                    // Labels placed after the last instruction
                    while (labelIndex < function.labels.Length)
                    {
                        if ((uint)(iptr - ibeg) != function.labels[labelIndex])
                        {
                            throw new Exception("Invalid label offset");
                        }
                        generator.MarkLabel(labels[labelIndex]);
                        labelIndex++;
                        hasReturned = false;
                    }
                    if (!hasReturned)
                    {
                        generator.Emit(OpCodes.Ret);
                    }
                }
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private T Read<T>() where T : unmanaged
            {
                T result = *(T*)iptr;
                iptr += sizeof(T);
                return result;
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
                                    result.literal.i16 = (short)PackedInteger.ReadSigned(ref iptr);
                                    break;
                                case ConstantType.UInt16:
                                    result.literal.u16 = (ushort)PackedInteger.ReadUnsigned(ref iptr);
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
                                    result.baseType = result.argumentType = BaseTypes.sizeType;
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
                                result.argumentType = function.stack[(int)result.index].type;
                                ref uint translatedIndex = ref stackvarIndices[result.index];
                                if (translatedIndex == ~0u)
                                {
                                    generator.DeclareLocal(exporter.exportTypes[(int)result.argumentType].type);
                                    translatedIndex = lastStackIndex++;
                                }
                                result.index = translatedIndex;
                            }
                            break;
                        case ArgumentType.Parameter:
                            result.argumentType = signature.parameters[(int)result.index].type;
                            break;
                        case ArgumentType.Global:
                            result.argumentType = exporter.assemblyData->globals[(int)result.index].type;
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
                            result.argumentType = exporter.assemblyData->offsets[(int)result.literal.offset].fieldType;
                            break;
                        case ArgumentModifier.Index:
                            result.literal.index = Read<nint>();
                            ref Type currentType = ref exporter.assemblyData->types[(int)result.argumentType];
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
                            result.argumentType = exporter.assemblyData->types[(int)result.argumentType].generatedTypeInfo.pointerInfo.underlyingType;
                            break;
                        case ArgumentPrefix.AddressOf:
                            result.argumentType = exporter.assemblyData->types[(int)result.argumentType].pointerType;
                            break;
                        case ArgumentPrefix.SizeOf:
                            result.baseType = result.argumentType;
                            result.argumentType = BaseTypes.sizeType;
                            break;
                    }

                    return result;
                }
            }
            private void LoadArgument(ref ExtendedArgument argument, bool load, bool dup)
            {
                if (argument.header.Type == ArgumentType.Constant)
                {
                    if (argument.header.ConstantType == ConstantType.TypeSize)
                    {
                        exporter.LoadSizeOfAsVar(generator, argument.literal.type);
                    }
                    else
                    {
                        exporter.LoadConstant(generator, argument.argumentType, argument.literal);
                    }
                }
                else if (argument.header.Prefix == ArgumentPrefix.SizeOf)
                {
                    exporter.LoadSizeOfAsVar(generator, argument.baseType);
                }
                else
                {
                    bool dereference = argument.header.Prefix == ArgumentPrefix.Dereference;
                    bool addressOf = argument.header.Prefix == ArgumentPrefix.AddressOf;
                    if (argument.header.Modifier != ArgumentModifier.None)
                    {
                        if (argument.header.Modifier == ArgumentModifier.Index)
                        {
                            ref Type type = ref exporter.assemblyData->types[(int)argument.baseType];
                            bool isArray = (type.flags & TypeFlags.IsArrayType) != TypeFlags.None;
                            TypeIndex underlyingType = isArray ? type.generatedTypeInfo.arrayInfo.underlyingType : type.generatedTypeInfo.pointerInfo.underlyingType;
                            if (isArray)
                            {
                                LoadArgument(argument.header.Type, argument.index, true);
                                generator.Emit(OpCodes.Ldflda, exporter.exportTypes[(int)argument.baseType].fields[0]);
                            }
                            else
                            {
                                LoadArgument(argument.header.Type, argument.index, false);
                            }
                            exporter.LoadConstantI(generator, argument.literal.index);
                            exporter.LoadSizeOfI(generator, underlyingType);
                            generator.Emit(OpCodes.Mul);
                            generator.Emit(OpCodes.Add);
                            if (dup && !dereference)
                            {
                                generator.Emit(OpCodes.Dup);
                            }
                            if ((load && !addressOf) || dereference)
                            {
                                exporter.LoadIndirect(generator, underlyingType);
                            }
                        }
                        else
                        {
                            bool indirect = argument.header.Modifier == ArgumentModifier.IndirectField;
                            ref Offset offset = ref exporter.assemblyData->offsets[(int)argument.literal.offset];
                            LoadArgument(argument.header.Type, argument.index, !indirect);
                            if (indirect)
                            {
                                ref Type pointerType = ref exporter.assemblyData->types[(int)argument.baseType];
                                argument.baseType = pointerType.generatedTypeInfo.pointerInfo.underlyingType;
                            }
                            for (int i = 0; i < offset.address.Length - 1; i++)
                            {
                                int fieldIndex = offset.address[i];
                                argument.fieldInfo = exporter.exportTypes[(int)argument.baseType].fields[fieldIndex];
                                argument.baseType = exporter.assemblyData->types[(int)argument.baseType].fields[fieldIndex].type;
                                generator.Emit(OpCodes.Ldflda, argument.fieldInfo);
                            }
                            argument.fieldInfo = exporter.exportTypes[(int)argument.baseType].fields[offset.address[^1]];
                            argument.baseType = exporter.assemblyData->types[(int)argument.baseType].fields[offset.address[^1]].type;
                            if (dup && !dereference)
                            {
                                generator.Emit(OpCodes.Dup);
                            }
                            if (load || dereference)
                            {
                                generator.Emit(addressOf ? OpCodes.Ldflda : OpCodes.Ldfld, argument.fieldInfo);
                            }
                        }
                    }
                    else
                    {
                        if (load || dereference)
                        {
                            switch (argument.header.Type)
                            {
                                case ArgumentType.Stackvar:
                                    LoadStackvar(argument.index, addressOf);
                                    break;
                                case ArgumentType.Parameter:
                                    LoadParameter(argument.index, addressOf);
                                    break;
                                case ArgumentType.Global:
                                    LoadGlobal((GlobalIndex)argument.index, addressOf);
                                    break;
                            }
                        }
                    }

                    if (dereference)
                    {
                        if (dup)
                        {
                            generator.Emit(OpCodes.Dup);
                        }
                        if (load)
                        {
                            exporter.LoadIndirect(generator, argument.argumentType);
                        }
                    }
                }
            }
            private void LoadArgument(ArgumentType type, uint index, bool address)
            {
                switch (type)
                {
                    case ArgumentType.Stackvar:
                        LoadStackvar(index, address);
                        break;
                    case ArgumentType.Parameter:
                        LoadParameter(index, address);
                        break;
                    case ArgumentType.Global:
                        LoadGlobal((GlobalIndex)index, address);
                        break;
                }
            }
            private void WriteDestination(ExtendedArgument argument)
            {
                if (argument.header.Prefix == ArgumentPrefix.Dereference || argument.header.Modifier == ArgumentModifier.Index)
                {
                    exporter.WriteIndirect(generator, argument.argumentType);
                }
                else if (argument.header.Prefix != ArgumentPrefix.SizeOf)
                {
                    if (argument.header.Modifier != ArgumentModifier.None)
                    {
                        generator.Emit(OpCodes.Stfld, argument.fieldInfo);
                    }
                    else
                    {
                        switch (argument.header.Type)
                        {
                            case ArgumentType.Stackvar:
                                WriteStackvar(argument.index);
                                break;
                            case ArgumentType.Parameter:
                                WriteParameter(argument.index);
                                break;
                            case ArgumentType.Global:
                                generator.Emit(OpCodes.Stsfld, exporter.globals[argument.index]);
                                break;
                        }
                    }
                }
            }

            private void WriteAssignmentConversion(TypeIndex lhsType, TypeIndex rhsType)
            {
                if (lhsType < TypeIndex.Float && BaseTypes.IsFloatingPoint(rhsType))
                {
                    generator.Emit(OpCodes.Call, exporter.convertIntegerNativeMethods[rhsType == TypeIndex.Float ? 0 : 1][(int)lhsType]);
                    return;
                }

                switch (lhsType)
                {
                    case TypeIndex.Int8:
                        generator.Emit(OpCodes.Conv_I1);
                        break;
                    case TypeIndex.UInt8:
                        generator.Emit(OpCodes.Conv_U1);
                        break;
                    case TypeIndex.Int16:
                        generator.Emit(OpCodes.Conv_I2);
                        break;
                    case TypeIndex.UInt16:
                        generator.Emit(OpCodes.Conv_U2);
                        break;
                    case TypeIndex.Int32:
                    case TypeIndex.UInt32:
                        switch (rhsType)
                        {
                            case TypeIndex.Int8:
                            case TypeIndex.Int16:
                            case TypeIndex.Int64:
                                generator.Emit(OpCodes.Conv_I4);
                                break;
                            case TypeIndex.UInt8:
                            case TypeIndex.UInt16:
                            case TypeIndex.UInt64:
                                generator.Emit(OpCodes.Conv_U4);
                                break;
                            default:
                                generator.Emit(lhsType == TypeIndex.Int32 ? OpCodes.Conv_I4 : OpCodes.Conv_U4);
                                break;
                        }
                        break;
                    case TypeIndex.Int64:
                    case TypeIndex.UInt64:
                        switch (rhsType)
                        {
                            case TypeIndex.Int8:
                            case TypeIndex.Int16:
                            case TypeIndex.Int32:
                                generator.Emit(OpCodes.Conv_I8);
                                break;
                            case TypeIndex.UInt8:
                            case TypeIndex.UInt16:
                            case TypeIndex.UInt32:
                                generator.Emit(OpCodes.Conv_U8);
                                break;
                            default:
                                generator.Emit(lhsType == TypeIndex.Int64 ? OpCodes.Conv_I8 : OpCodes.Conv_U8);
                                break;
                        }
                        break;
                    case TypeIndex.Float:
                        if (rhsType != TypeIndex.Float)
                        {
                            if (BaseTypes.IsUnsigned(rhsType))
                            {
                                generator.Emit(OpCodes.Conv_R_Un);
                            }
                            generator.Emit(OpCodes.Conv_R4);
                        }
                        break;
                    case TypeIndex.Double:
                        if (rhsType != TypeIndex.Double)
                        {
                            if (BaseTypes.IsUnsigned(rhsType))
                            {
                                generator.Emit(OpCodes.Conv_R_Un);
                            }
                            generator.Emit(OpCodes.Conv_R8);
                        }
                        break;
                }
            }
            private static TypeIndex GetComparisonType(TypeIndex lhs, TypeIndex rhs)
            {
                if (lhs < TypeIndex.Int32) lhs = TypeIndex.Int32;
                if (rhs < TypeIndex.Int32) rhs = TypeIndex.Int32;

                if ((lhs == TypeIndex.Int32 && rhs == TypeIndex.UInt32) || (lhs == TypeIndex.UInt32 && rhs == TypeIndex.Int32))
                {
                    return TypeIndex.Int64;
                }

                return lhs < rhs ? rhs : lhs;
            }
            private void WriteComparisonConversion(TypeIndex comparisonType, TypeIndex argumentType)
            {
                if (comparisonType != argumentType)
                {
                    if (comparisonType == TypeIndex.Double)
                    {
                        if (argumentType > TypeIndex.Int32 && BaseTypes.IsUnsigned(argumentType))
                        {
                            generator.Emit(OpCodes.Conv_R_Un);
                        }
                        generator.Emit(OpCodes.Conv_R8);
                    }
                    else if (comparisonType == TypeIndex.Float)
                    {
                        if (argumentType > TypeIndex.Int32 && BaseTypes.IsUnsigned(argumentType))
                        {
                            generator.Emit(OpCodes.Conv_R_Un);
                        }
                        generator.Emit(OpCodes.Conv_R4);
                    }
                    else if (comparisonType == TypeIndex.Int64)
                    {
                        generator.Emit(BaseTypes.IsUnsigned(argumentType) ? OpCodes.Conv_U8 : OpCodes.Conv_I8);
                    }
                    else if (comparisonType == TypeIndex.UInt64)
                    {
                        generator.Emit(OpCodes.Conv_U8);
                    }
                }
            }

            private void WriteOneArgumentArithmeticExpression(ILOpCode op)
            {
                ExtendedArgument lhs = ReadArgument();
                LoadArgument(ref lhs, true, true);
                generator.Emit(op);
                if (lhs.argumentType < TypeIndex.Int32)
                {
                    WriteAssignmentConversion(lhs.argumentType, TypeIndex.Int32);
                }
                WriteDestination(lhs);
            }
            private void WriteTwoArgumentArithmeticExpression(ILOpCode op, bool isShift = false)
            {
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                LoadArgument(ref lhs, true, true);
                if (isShift)
                {
                    LoadShiftArgument(ref rhs/*, lhs.argumentType >= TypeIndex.Int64 ? 63 : 31*/);
                }
                else
                {
                    LoadArgument(ref rhs, true, false);
                    WriteAssignmentConversion(lhs.argumentType, rhs.argumentType);
                }
                generator.Emit(op);
                WriteDestination(lhs);
            }
            private void WriteTwoArgumentArithmeticExpression(ILOpCode op, ILOpCode un, bool isShift = false)
            {
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                LoadArgument(ref lhs, true, true);
                if (isShift)
                {
                    LoadShiftArgument(ref rhs/*, lhs.argumentType >= TypeIndex.Int64 ? 63 : 31*/);
                }
                else
                {
                    LoadArgument(ref rhs, true, false);
                    WriteAssignmentConversion(lhs.argumentType, rhs.argumentType);
                }
                generator.Emit(BaseTypes.IsUnsigned(lhs.argumentType) ? un : op);
                WriteDestination(lhs);
            }
            private uint WriteOneArgumentComparisonExpression(bool invert, bool storeResult)
            {
                ExtendedArgument lhs = ReadArgument();
                LoadArgument(ref lhs, true, false);
                ref Type type = ref exporter.assemblyData->types[(int)lhs.argumentType];
                if (type.IsPointerType || type.IsSignatureType)
                {
                    exporter.LoadConstantI(generator, 0);
                }
                else
                {
                    exporter.LoadZero(generator, lhs.argumentType);
                }
                if (BaseTypes.IsIntegral(lhs.argumentType))
                {
                    if (invert)
                    {
                        generator.Emit(OpCodes.Cgt_Un);
                    }
                    else
                    {
                        generator.Emit(OpCodes.Ceq);
                    }
                }
                else
                {
                    generator.Emit(OpCodes.Ceq);
                    if (invert)
                    {
                        generator.Emit(OpCodes.Ldc_I4_0);
                        generator.Emit(OpCodes.Ceq);
                    }
                }
                return storeResult ? SetReturnValue(TypeIndex.Int32) : ~0u;
            }
            private uint WriteTwoArgumentComparisonExpression(ILOpCode op, bool invert)
            {
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                TypeIndex comparisonType = GetComparisonType(lhs.argumentType, rhs.argumentType);
                LoadArgument(ref lhs, true, false);
                WriteComparisonConversion(comparisonType, lhs.argumentType);
                LoadArgument(ref rhs, true, false);
                WriteComparisonConversion(comparisonType, rhs.argumentType);
                generator.Emit(op);
                if (invert)
                {
                    generator.Emit(OpCodes.Ldc_I4_0);
                    generator.Emit(OpCodes.Ceq);
                }
                return SetReturnValue(TypeIndex.Int32);
            }
            private uint WriteTwoArgumentComparisonExpression(ILOpCode op, ILOpCode un, bool invert, bool useUnordered)
            {
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                TypeIndex comparisonType = GetComparisonType(lhs.argumentType, rhs.argumentType);
                LoadArgument(ref lhs, true, false);
                WriteComparisonConversion(comparisonType, lhs.argumentType);
                LoadArgument(ref rhs, true, false);
                WriteComparisonConversion(comparisonType, rhs.argumentType);
                generator.Emit((useUnordered && BaseTypes.IsFloatingPoint(comparisonType)) || BaseTypes.IsUnsigned(comparisonType) ? un : op);
                if (invert)
                {
                    generator.Emit(OpCodes.Ldc_I4_0);
                    generator.Emit(OpCodes.Ceq);
                }
                return SetReturnValue(TypeIndex.Int32);
            }
            private void WriteOneArgumentBranchExpression(bool invert)
            {
                LabelIndex label = Read<LabelIndex>();
                ExtendedArgument lhs = ReadArgument();
                LoadArgument(ref lhs, true, false);
                exporter.LoadZero(generator, lhs.argumentType);
                generator.Emit(invert ? OpCodes.Bne_Un : OpCodes.Beq, labels[(int)label]);
                ClearReturnValue();
            }
            private void WriteTwoArgumentBranchExpression(ILOpCode op)
            {
                LabelIndex label = Read<LabelIndex>();
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                TypeIndex comparisonType = GetComparisonType(lhs.argumentType, rhs.argumentType);
                LoadArgument(ref lhs, true, false);
                WriteComparisonConversion(comparisonType, lhs.argumentType);
                LoadArgument(ref rhs, true, false);
                WriteComparisonConversion(comparisonType, rhs.argumentType);
                generator.Emit(op, labels[(int)label]);
                ClearReturnValue();
            }
            private void WriteTwoArgumentBranchExpression(ILOpCode op, ILOpCode un)
            {
                LabelIndex label = Read<LabelIndex>();
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                TypeIndex comparisonType = GetComparisonType(lhs.argumentType, rhs.argumentType);
                LoadArgument(ref lhs, true, false);
                WriteComparisonConversion(comparisonType, lhs.argumentType);
                LoadArgument(ref rhs, true, false);
                WriteComparisonConversion(comparisonType, rhs.argumentType);
                generator.Emit(BaseTypes.IsUnsigned(comparisonType) ? un : op, labels[(int)label]);
                ClearReturnValue();
            }
            private void WriteTwoArgumentPointerExpression(ILOpCode op)
            {
                ExtendedArgument lhs = ReadArgument();
                ExtendedArgument rhs = ReadArgument();
                LoadArgument(ref lhs, true, true);
                LoadArgument(ref rhs, true, false);
                generator.Emit(OpCodes.Conv_I);
                exporter.LoadSizeOfI(generator, exporter.assemblyData->types[(int)lhs.argumentType].generatedTypeInfo.pointerInfo.underlyingType);
                generator.Emit(OpCodes.Mul);
                generator.Emit(op);
                WriteDestination(lhs);
            }

            private void LoadStackvar(uint index, bool address)
            {
                if (address)
                {
                    if (index <= 255)
                    {
                        generator.Emit(OpCodes.Ldloca_S, (byte)index);
                    }
                    else
                    {
                        generator.Emit(OpCodes.Ldloca, (int)index);
                    }
                }
                else
                {
                    switch (index)
                    {
                        case 0: generator.Emit(OpCodes.Ldloc_0); break;
                        case 1: generator.Emit(OpCodes.Ldloc_1); break;
                        case 2: generator.Emit(OpCodes.Ldloc_2); break;
                        case 3: generator.Emit(OpCodes.Ldloc_3); break;
                        default:
                        {
                            if (index <= 255)
                            {
                                generator.Emit(OpCodes.Ldloc_S, (byte)index);
                            }
                            else
                            {
                                generator.Emit(OpCodes.Ldloc, (int)index);
                            }
                        }
                        break;
                    }
                }
            }
            private void LoadParameter(uint index, bool address)
            {
                if (address)
                {
                    if (index <= 255)
                    {
                        generator.Emit(OpCodes.Ldarga_S, (byte)index);
                    }
                    else
                    {
                        generator.Emit(OpCodes.Ldarga, (int)index);
                    }
                }
                else
                {
                    switch (index)
                    {
                        case 0: generator.Emit(OpCodes.Ldarg_0); break;
                        case 1: generator.Emit(OpCodes.Ldarg_1); break;
                        case 2: generator.Emit(OpCodes.Ldarg_2); break;
                        case 3: generator.Emit(OpCodes.Ldarg_3); break;
                        default:
                        {
                            if (index <= 255)
                            {
                                generator.Emit(OpCodes.Ldarg_S, (byte)index);
                            }
                            else
                            {
                                generator.Emit(OpCodes.Ldarg, (int)index);
                            }
                        }
                        break;
                    }
                }
            }
            private void WriteStackvar(uint index)
            {
                switch (index)
                {
                    case 0: generator.Emit(OpCodes.Stloc_0); break;
                    case 1: generator.Emit(OpCodes.Stloc_1); break;
                    case 2: generator.Emit(OpCodes.Stloc_2); break;
                    case 3: generator.Emit(OpCodes.Stloc_3); break;
                    default:
                    {
                        if (index <= 255)
                        {
                            generator.Emit(OpCodes.Stloc_S, (byte)index);
                        }
                        else
                        {
                            generator.Emit(OpCodes.Stloc, (int)index);
                        }
                    }
                    break;
                }
            }
            private void WriteParameter(uint index)
            {
                if (index <= 255)
                {
                    generator.Emit(OpCodes.Starg_S, (byte)index);
                }
                else
                {
                    generator.Emit(OpCodes.Starg, (int)index);
                }
            }
            private void LoadGlobal(GlobalIndex global, bool address)
            {
                generator.Emit(address ? OpCodes.Ldsflda : OpCodes.Ldsfld, exporter.globals[(int)global]);
            }
            private void LoadShiftArgument(ref ExtendedArgument arg/*, int mask*/)
            {
                if (arg.header.Type == ArgumentType.Constant)
                {
                    int shift = 0;
                    switch (arg.header.ConstantType)
                    {
                        case ConstantType.Int8: shift = arg.literal.i8; break;
                        case ConstantType.UInt8: shift = arg.literal.u8; break;
                        case ConstantType.Int16: shift = arg.literal.i16; break;
                        case ConstantType.UInt16: shift = arg.literal.u16; break;
                        case ConstantType.Int32: shift = arg.literal.i32; break;
                        case ConstantType.UInt32: shift = (int)arg.literal.u32; break;
                        case ConstantType.Int64: shift = (int)arg.literal.i64; break;
                        case ConstantType.UInt64: shift = (int)arg.literal.u64; break;
                    }
                    exporter.LoadConstantI4(generator, shift/* & mask*/);
                }
                else
                {
                    LoadArgument(ref arg, true, false);
                    if (arg.argumentType >= TypeIndex.Int64)
                    {
                        generator.Emit(OpCodes.Conv_I4);
                    }
                    //exporter.LoadConstantI4(generator, mask);
                    //generator.Emit(OpCodes.And);
                }
            }
        }

        private unsafe sealed class CLIAssemblyExporter
        {
            public CLIAssemblyExporter(ReadOnlySpan<byte> assemblyDataBytes, ModuleBuilder moduleBuilder, PropaneRuntimeLibrary? runtimeLibrary)
            {
                fixed (byte* ptr = assemblyDataBytes)
                {
                    assemblyData = (AssemblyData*)ptr;
                    this.runtimeLibrary = runtimeLibrary;
                    this.moduleBuilder = moduleBuilder;

                    fixedAddressValueTypeAttributeConstructor = typeof(FixedAddressValueTypeAttribute).GetConstructor([])
                        ?? throw new Exception($"Failed to find {nameof(FixedAddressValueTypeAttribute)} contructor");
                    inlineArrayAttributeConstructor = typeof(InlineArrayAttribute).GetConstructor([typeof(int)])
                        ?? throw new Exception($"Failed to find {nameof(InlineArrayAttribute)} contructor");
                    structLayoutAttributeConstructor = typeof(StructLayoutAttribute).GetConstructor([typeof(LayoutKind)])
                        ?? throw new Exception($"Failed to find {nameof(StructLayoutAttribute)} contructor");

                    exportTypes = new TypeInfo[assemblyData->types.Length];
                    generatedTypeNames = new string[assemblyData->types.Length];
                    exportFunctions = new MethodInfo[assemblyData->functions.Length];
                    globals = new FieldInfo[assemblyData->globals.Length];
                    for (int i = 0; i < BaseTypes.BaseTypeCount; i++)
                    {
                        exportTypes[i] = new(BaseTypes.GetBaseTypeInfo((TypeIndex)i).systemType);
                    }

                    consoleLogMethod = typeof(Console).GetMethod("WriteLine", [typeof(object)])!;

                    convertIntegerNativeMethods = new MethodInfo[2][];
                    convertIntegerNativeMethods[0] = new MethodInfo[8];
                    convertIntegerNativeMethods[1] = new MethodInfo[8];
                    MethodInfo floatConvertIntegerNative = typeof(float).GetMethod("ConvertToIntegerNative")!;
                    MethodInfo doubleConvertIntegerNative = typeof(double).GetMethod("ConvertToIntegerNative")!;
                    for (int i = 0; i < 8; i++)
                    {
                        var intType = BaseTypes.GetBaseTypeInfo((TypeIndex)i).systemType;
                        convertIntegerNativeMethods[0][i] = floatConvertIntegerNative.MakeGenericMethod(intType);
                        convertIntegerNativeMethods[1][i] = doubleConvertIntegerNative.MakeGenericMethod(intType);
                    }

                    Export();
                }
            }

            public sealed class TypeInfo
            {
                public TypeInfo(SystemType type)
                {
                    this.type = type;
                    fields = [];
                }
                public TypeInfo(SystemType type, FieldInfo[] fields)
                {
                    this.type = type;
                    this.fields = fields;
                }

                public SystemType type;
                public FieldInfo[] fields;
            }

            public readonly AssemblyData* assemblyData;
            public readonly ModuleBuilder moduleBuilder;
            public readonly PropaneRuntimeLibrary? runtimeLibrary;
            public readonly ConstructorInfo fixedAddressValueTypeAttributeConstructor;
            public readonly ConstructorInfo inlineArrayAttributeConstructor;
            public readonly ConstructorInfo structLayoutAttributeConstructor;
            public readonly TypeInfo[] exportTypes;
            private readonly string?[] generatedTypeNames;
            public readonly MethodInfo[] exportFunctions;
            public readonly FieldInfo[] globals;
            public readonly MethodInfo consoleLogMethod;
            public readonly MethodInfo[][] convertIntegerNativeMethods;
            private uint[] stackvarBuffer = null!;

            private enum LoadType
            {
                StaticField,
                Field,
                None,
            }
            private enum StoreType
            {
                StaticField,
                Field,
                Indirect,
            }

            private void Export()
            {
                for (int i = BaseTypes.BaseTypeCount; i < assemblyData->types.Length; i++)
                {
                    ref Type type = ref assemblyData->types[i];
                    ResolveTypeRecursive(ref type);
                }

                Initializer* initializers = assemblyData->initializers.GetPointer();
                int remainingInitializerCount = assemblyData->initializers.Length;

                TypeBuilder? globalData = null;
                ILGenerator globalConstructor = null!;
                TypeBuilder? constantData = null;
                ILGenerator constantConstructor = null!;
                const TypeAttributes StaticTypeAttributes = TypeAttributes.NotPublic | TypeAttributes.Class | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit;
                const MethodAttributes StaticConstructorAttributes = MethodAttributes.HideBySig | MethodAttributes.Private | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName | MethodAttributes.Static;
                for (int i = 0; i < assemblyData->globals.Length; i++)
                {
                    ref Global global = ref assemblyData->globals[i];
                    TypeBuilder builder;
                    ILGenerator constructor;
                    FieldAttributes attributes;
                    if (global.IsConstant)
                    {
                        if (constantData == null)
                        {
                            constantData = moduleBuilder.DefineType($"<ConstantData>", StaticTypeAttributes);
                            constantConstructor = constantData.DefineMethod(".cctor", StaticConstructorAttributes).GetILGenerator();
                        }
                        builder = constantData;
                        constructor = constantConstructor;
                        attributes = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.InitOnly;
                    }
                    else
                    {
                        if (globalData == null)
                        {
                            globalData = moduleBuilder.DefineType($"<GlobalData>", StaticTypeAttributes);
                            globalConstructor = globalData.DefineMethod(".cctor", StaticConstructorAttributes).GetILGenerator();
                        }
                        builder = globalData;
                        constructor = globalConstructor;
                        attributes = FieldAttributes.Public | FieldAttributes.Static;
                    }

                    ref Type globalType = ref assemblyData->types[(int)global.type];
                    TypeInfo globalTypeInfo = exportTypes[(int)global.type];
                    byte* globalAddress = (global.IsConstant ? assemblyData->constantData.GetPointer() : assemblyData->globalData.GetPointer()) + global.offset;
                    FieldBuilder fieldBuilder;
                    if (global.identifier == IdentifierIndex.Invalid)
                    {
                        IntPtr functionAddress = *(IntPtr*)globalAddress;
                        FunctionIndex functionIndex = assemblyData->DecodeFunctionAddress(functionAddress);
                        ref Function function = ref assemblyData->functions[(int)functionIndex];
                        globals[i] = fieldBuilder = builder.DefineField($"<{assemblyData->GetString(function.identifier)}>", globalTypeInfo.type, attributes);
                        MethodInfo targetFunction = ResolveFunctionRecursive(ref function);
                        constructor.Emit(OpCodes.Ldftn, targetFunction);
                        constructor.Emit(OpCodes.Stsfld, globals[i]);
                    }
                    else
                    {
                        void WriteLoad(LoadType loadType, FieldInfo field)
                        {
                            switch (loadType)
                            {
                                case LoadType.Field:
                                    constructor.Emit(OpCodes.Ldflda, field);
                                    break;
                                case LoadType.StaticField:
                                    constructor.Emit(OpCodes.Ldsflda, field);
                                    break;
                            }
                        }
                        void WriteStore(StoreType storeType, TypeIndex typeIndex, FieldInfo field)
                        {
                            switch (storeType)
                            {
                                case StoreType.StaticField:
                                    constructor.Emit(OpCodes.Stsfld, field);
                                    break;
                                case StoreType.Field:
                                    constructor.Emit(OpCodes.Stfld, field);
                                    break;
                                default:
                                    WriteIndirect(constructor, typeIndex);
                                    break;
                            }
                        }

                        GlobalIndex globalIndex = global.index;
                        globals[i] = fieldBuilder = builder.DefineField(assemblyData->GetString(global.identifier), globalTypeInfo.type, attributes);
                        void InitializeRecursive(ref byte* readPtr, ref Type type, LoadType loadType, StoreType storeType, FieldInfo field)
                        {
                            if (!type.IsBaseType && !type.IsGeneratedType)
                            {
                                if (type.fields.Length > 0)
                                {
                                    WriteLoad(loadType, field);
                                    TypeInfo typeInfo = exportTypes[(int)type.index];
                                    int f = 0;
                                    byte* currentReadAddress = readPtr;
                                    Field fieldInfo;
                                    for (; f < type.fields.Length - 1; f++)
                                    {
                                        fieldInfo = type.fields[f];
                                        constructor.Emit(OpCodes.Dup);
                                        readPtr = currentReadAddress + fieldInfo.offset;
                                        InitializeRecursive(ref readPtr, ref assemblyData->types[(int)fieldInfo.type], LoadType.Field, StoreType.Field, typeInfo.fields[f]);
                                    }
                                    fieldInfo = type.fields[f];
                                    readPtr = currentReadAddress + fieldInfo.offset;
                                    InitializeRecursive(ref readPtr, ref assemblyData->types[(int)fieldInfo.type], LoadType.Field, StoreType.Field, typeInfo.fields[f]);
                                    readPtr = currentReadAddress + type.size;
                                }
                            }
                            else if (type.IsArrayType)
                            {
                                WriteLoad(loadType, field);
                                ref Type underlyingType = ref assemblyData->types[(int)type.generatedTypeInfo.arrayInfo.underlyingType];
                                for (nuint f = 0; f < type.generatedTypeInfo.arrayInfo.arraySize - 1; f++)
                                {
                                    constructor.Emit(OpCodes.Dup);
                                    InitializeRecursive(ref readPtr, ref underlyingType, LoadType.None, StoreType.Indirect, null!);
                                    LoadSizeOfI(constructor, underlyingType.index);
                                    constructor.Emit(OpCodes.Add);
                                }
                                InitializeRecursive(ref readPtr, ref underlyingType, LoadType.None, StoreType.Indirect, null!);
                            }
                            else if (type.IsSignatureType)
                            {
                                IntPtr functionAddress = *(IntPtr*)readPtr;
                                if (functionAddress == IntPtr.Zero)
                                {
                                    LoadConstantI(constructor, 0);
                                }
                                else
                                {
                                    FunctionIndex functionIndex = assemblyData->DecodeFunctionAddress(functionAddress);
                                    ref Function function = ref assemblyData->functions[(int)functionIndex];
                                    MethodInfo targetFunction = ResolveFunctionRecursive(ref function);
                                    constructor.Emit(OpCodes.Ldftn, targetFunction);
                                }
                                WriteStore(storeType, type.index, field);
                                readPtr += BaseTypes.pointerSize;
                            }
                            else
                            {
                                if (remainingInitializerCount > 0 && initializers->global == globalIndex && (nuint)(readPtr - globalAddress) == initializers->offset)
                                {
                                    ref Initializer init = ref *initializers;
                                    if (init.IsPointerInitializer)
                                    {
                                        constructor.Emit(OpCodes.Ldsflda, globals[(int)init.data.pointer.target]);
                                        ref Global targetGlobal = ref assemblyData->globals[(int)init.data.pointer.target];
                                        switch (init.flags & InitializerFlags.Modifier)
                                        {
                                            case InitializerFlags.ApplyOffset:
                                            {
                                                TypeIndex baseType = targetGlobal.type;
                                                ref Offset offset = ref assemblyData->offsets[(int)init.data.pointer.modifier.offset];
                                                for (int i = 0; i < offset.address.Length; i++)
                                                {
                                                    int fieldIndex = offset.address[i];
                                                    var fieldInfo = exportTypes[(int)baseType].fields[fieldIndex];
                                                    baseType = assemblyData->types[(int)baseType].fields[fieldIndex].type;
                                                    constructor.Emit(OpCodes.Ldflda, fieldInfo);
                                                }
                                            }
                                            break;
                                            case InitializerFlags.ApplyIndex:
                                            {
                                                if (init.data.pointer.modifier.index > 0)
                                                {
                                                    TypeIndex baseType = targetGlobal.type;
                                                    TypeIndex underlyingType = assemblyData->types[(int)baseType].generatedTypeInfo.arrayInfo.underlyingType;
                                                    LoadSizeOfI(constructor, underlyingType);
                                                    if (init.data.pointer.modifier.index > 1)
                                                    {
                                                        LoadConstantI(constructor, init.data.pointer.modifier.index);
                                                        constructor.Emit(OpCodes.Mul);
                                                    }
                                                    constructor.Emit(OpCodes.Add);
                                                }
                                            }
                                            break;
                                        }
                                    }
                                    else if (init.IsSizeOfInitializer)
                                    {
                                        LoadSizeOfAsVar(constructor, init.data.sizeOf.type);
                                    }
                                    remainingInitializerCount--;
                                    initializers++;
                                    readPtr += BaseTypes.pointerSize;
                                }
                                else
                                {
                                    LoadConstant(constructor, type.index, readPtr);
                                    readPtr += type.size;
                                }
                                WriteStore(storeType, type.index, field);
                            }
                        }
                        byte* readPtr = globalAddress;
                        InitializeRecursive(ref readPtr, ref globalType, LoadType.StaticField, StoreType.StaticField, globals[i]);
                    }
                    fieldBuilder.SetCustomAttribute(new CustomAttributeBuilder(fixedAddressValueTypeAttributeConstructor, []));
                }
                if (remainingInitializerCount > 0)
                {
                    throw new Exception($"{remainingInitializerCount} remaining unused initializers");
                }

                for (int i = 0; i < assemblyData->functions.Length; i++)
                {
                    ref Function function = ref assemblyData->functions[i];

                    exportFunctions[i] = ResolveFunctionRecursive(ref function);
                }

                globalConstructor?.Emit(OpCodes.Ret);
                constantConstructor?.Emit(OpCodes.Ret);
                globalData?.CreateType();
                constantData?.CreateType();
            }

            private string GetTypeName(TypeIndex typeIndex)
            {
                int index = (int)typeIndex;
                ref string? name = ref generatedTypeNames[index];
                if (name == null)
                {
                    ref Type type = ref assemblyData->types[index];
                    if (type.IsPointerType)
                    {
                        StringBuilder stringBuilder = new();
                        stringBuilder.Append(GetTypeName(type.generatedTypeInfo.pointerInfo.underlyingType));
                        stringBuilder.Append('*');
                        name = stringBuilder.ToString();
                    }
                    else if (type.IsArrayType)
                    {
                        StringBuilder stringBuilder = new();
                        stringBuilder.Append(GetTypeName(type.generatedTypeInfo.arrayInfo.underlyingType));
                        stringBuilder.Append('[');
                        stringBuilder.Append(type.generatedTypeInfo.arrayInfo.arraySize);
                        stringBuilder.Append(']');
                        name = stringBuilder.ToString();
                    }
                    else if (type.IsSignatureType)
                    {
                        StringBuilder stringBuilder = new();
                        ref Signature signature = ref assemblyData->signatures[(int)type.generatedTypeInfo.signatureInfo.signatureIndex];
                        stringBuilder.Append(GetTypeName(signature.returnType));
                        if (signature.parameters.Length == 0)
                        {
                            stringBuilder.Append("()*");
                        }
                        else
                        {
                            stringBuilder.Append('(');
                            stringBuilder.Append(GetTypeName(signature.parameters[0].type));
                            for (int i = 1; i < signature.parameters.Length; i++)
                            {
                                stringBuilder.Append(", ");
                                stringBuilder.Append(GetTypeName(signature.parameters[i].type));
                            }
                            stringBuilder.Append(')');
                            stringBuilder.Append('*');
                        }
                        name = stringBuilder.ToString();
                    }
                    else
                    {
                        name = assemblyData->GetString(type.identifier);
                    }
                }
                return name;
            }
            public TypeInfo ResolveTypeRecursive(ref Type type)
            {
                ref TypeInfo exportType = ref exportTypes[(int)type.index];
                if (exportType != null)
                {
                    return exportType;
                }

                TypeFlagsMask flags = type.flags;
                if (flags.IsGeneratedType)
                {
                    if (flags.IsPointerType)
                    {
                        exportType = new(ResolveTypeRecursive(ref assemblyData->types[(int)type.generatedTypeInfo.pointerInfo.underlyingType]).type.MakePointerType());
                    }
                    else if (flags.IsArrayType)
                    {
                        GeneratedTypeInfo.ArrayInfo arrayInfo = type.generatedTypeInfo.arrayInfo;
                        TypeAttributes typeAttributes = TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout | TypeAttributes.BeforeFieldInit;
                        TypeBuilder typeBuilder = moduleBuilder.DefineType(GetTypeName(type.index), typeAttributes, typeof(ValueType));
                        typeBuilder.SetCustomAttribute(new CustomAttributeBuilder(inlineArrayAttributeConstructor, [(int)arrayInfo.arraySize]));
                        exportType = new(typeBuilder, new FieldInfo[1]);
                        exportType.fields[0] = typeBuilder.DefineField("value", ResolveTypeRecursive(ref assemblyData->types[(int)arrayInfo.underlyingType]).type, FieldAttributes.Public);
                        exportType.type = typeBuilder.CreateType();
                    }
                    else
                    {
                        ref Signature signature = ref assemblyData->signatures[(int)type.generatedTypeInfo.signatureInfo.signatureIndex];
                        SystemType returnType = ResolveTypeRecursive(ref assemblyData->types[(int)signature.returnType]).type;
                        SystemType[] parameterTypes = new SystemType[signature.parameters.Length];
                        for (int i = 0; i < parameterTypes.Length; i++)
                        {
                            parameterTypes[i] = ResolveTypeRecursive(ref assemblyData->types[(int)signature.parameters[i].type]).type;
                        }
                        exportType = new(SystemType.MakeFunctionPointerSignatureType(returnType, parameterTypes));
                    }
                }
                else
                {
                    // TODO: Replace with sequential layout check when fixed in .NET 12
                    // https://github.com/dotnet/runtime/pull/138471
#if true
                    TypeAttributes typeAttributes = TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.ExplicitLayout | TypeAttributes.BeforeFieldInit;
                    PackingSize packingSize = type.Packing switch
                    {
                        1 => PackingSize.Size1,
                        2 => PackingSize.Size2,
                        4 => PackingSize.Size4,
                        8 => PackingSize.Size8,
                        _ => PackingSize.Unspecified,
                    };
                    TypeBuilder typeBuilder = moduleBuilder.DefineType(assemblyData->GetString(type.identifier), typeAttributes, typeof(ValueType), packingSize, (int)type.size);
                    exportType = new(typeBuilder, type.fields.Length > 0 ? new FieldInfo[type.fields.Length] : Array.Empty<FieldInfo>());
                    for (int i = 0; i < type.fields.Length; i++)
                    {
                        ref Field field = ref type.fields[i];
                        var fieldBuilder = typeBuilder.DefineField(assemblyData->GetString(field.identifier), ResolveTypeRecursive(ref assemblyData->types[(int)field.type]).type, FieldAttributes.Public);
                        fieldBuilder.SetOffset((int)field.offset);
                        exportType.fields[i] = fieldBuilder;
                    }
                    exportType.type = typeBuilder.CreateType();
#else
                    TypeAttributes typeAttributes = TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout | TypeAttributes.BeforeFieldInit;
                    PackingSize packingSize = type.Packing switch
                    {
                        1 => PackingSize.Size1,
                        2 => PackingSize.Size2,
                        4 => PackingSize.Size4,
                        8 => PackingSize.Size8,
                        _ => PackingSize.Unspecified,
                    };
                    TypeBuilder typeBuilder = moduleBuilder.DefineType(assemblyData->GetString(type.identifier), typeAttributes, typeof(ValueType), packingSize, 0);
                    exportType = new(typeBuilder, type.fields.Length > 0 ? new FieldInfo[type.fields.Length] : Array.Empty<FieldInfo>());
                    for (int i = 0; i < type.fields.Length; i++)
                    {
                        ref Field field = ref type.fields[i];
                        exportType.fields[i] = typeBuilder.DefineField(assemblyData->GetString(field.identifier), ResolveTypeRecursive(ref assemblyData->types[(int)field.type]).type, FieldAttributes.Public);
                    }
                    exportType.type = typeBuilder.CreateType();
#endif
                }
                return exportType;
            }
            public MethodInfo ResolveFunctionRecursive(ref Function function)
            {
                ref MethodInfo exportFunction = ref exportFunctions[(int)function.index];
                if (exportFunction != null)
                {
                    return exportFunction;
                }

                string functionName = assemblyData->GetString(function.identifier);

                if ((function.flags & TypeFlags.IsExternal) == TypeFlags.None)
                {
                    ref Signature signature = ref assemblyData->signatures[(int)function.signature];
                    SystemType returnType = exportTypes[(int)signature.returnType].type;
                    SystemType[] parameterTypes = new SystemType[signature.parameters.Length];
                    for (int i = 0; i < parameterTypes.Length; i++)
                    {
                        parameterTypes[i] = exportTypes[(int)signature.parameters[i].type].type;
                    }
                    MethodBuilder methodBuilder = moduleBuilder.DefineGlobalMethod(functionName, MethodAttributes.Public | MethodAttributes.Static, returnType, parameterTypes);
                    for (int i = 0; i < parameterTypes.Length; i++)
                    {
                        ref Parameter parameter = ref function.parameters[i];
                        string parameterName = parameter.identifier == IdentifierIndex.Invalid ? $"arg{i}" : assemblyData->GetString(function.parameters[i].identifier);
                        methodBuilder.DefineParameter(i + 1, ParameterAttributes.None, parameterName);
                    }
                    exportFunction = methodBuilder;
                    _ = new CLIFunctionExporter(this, ref function, ref signature, methodBuilder);
                    return exportFunction;
                }
                else
                {
                    if (runtimeLibrary == null || !runtimeLibrary.FindFunction(functionName, out LibraryFunctionInfo functionInfo))
                    {
                        throw new Exception("Failed to find external function");
                    }

                    exportFunction = functionInfo.function;
                    return exportFunction;
                }
            }

            public void LoadZero(ILGenerator generator, TypeIndex typeIndex)
            {
                switch (typeIndex)
                {
                    case TypeIndex.Int8:
                    case TypeIndex.UInt8:
                    case TypeIndex.Int16:
                    case TypeIndex.UInt16:
                    case TypeIndex.Int32:
                    case TypeIndex.UInt32:
                        generator.Emit(OpCodes.Ldc_I4_0);
                        break;
                    case TypeIndex.Int64:
                    case TypeIndex.UInt64:
                        generator.Emit(OpCodes.Ldc_I4_0);
                        generator.Emit(OpCodes.Conv_I8);
                        break;
                    case TypeIndex.Float:
                        generator.Emit(OpCodes.Ldc_R4, 0.0f);
                        break;
                    case TypeIndex.Double:
                        generator.Emit(OpCodes.Ldc_R8, 0.0);
                        break;
                    default:
                        generator.Emit(OpCodes.Ldc_I4_0);
                        generator.Emit(OpCodes.Conv_I);
                        break;
                }
            }
            public void LoadSizeOfI4(ILGenerator generator, TypeIndex typeIndex)
            {
                if (BaseTypes.IsBaseType(typeIndex))
                {
                    LoadConstantI4(generator, (int)BaseTypes.GetBaseTypeInfo(typeIndex).size);
                }
                else
                {
                    generator.Emit(OpCodes.Sizeof, exportTypes[(int)typeIndex].type);
                }
            }
            public void LoadSizeOfAsVar(ILGenerator generator, TypeIndex typeIndex)
            {
                LoadSizeOfI4(generator, typeIndex);
                if (BaseTypes.pointerSize == 8)
                {
                    generator.Emit(OpCodes.Conv_U8);
                }
            }
            public void LoadSizeOfI(ILGenerator generator, TypeIndex typeIndex)
            {
                LoadSizeOfI4(generator, typeIndex);
                generator.Emit(OpCodes.Conv_I);
            }
            public void LoadConstant(ILGenerator generator, TypeIndex typeIndex, byte* addr)
            {
                switch (typeIndex)
                {
                    case TypeIndex.Int8: LoadConstantI4(generator, *(sbyte*)addr); break;
                    case TypeIndex.UInt8: LoadConstantI4(generator, *(byte*)addr); break;
                    case TypeIndex.Int16: LoadConstantI4(generator, *(short*)addr); break;
                    case TypeIndex.UInt16: LoadConstantI4(generator, *(ushort*)addr); break;
                    case TypeIndex.Int32: LoadConstantI4(generator, *(int*)addr); break;
                    case TypeIndex.UInt32: LoadConstantI4(generator, *(int*)addr); break;
                    case TypeIndex.Int64: generator.Emit(OpCodes.Ldc_I8, *(long*)addr); break;
                    case TypeIndex.UInt64: generator.Emit(OpCodes.Ldc_I8, *(long*)addr); break;
                    case TypeIndex.Float: generator.Emit(OpCodes.Ldc_R4, *(float*)addr); break;
                    case TypeIndex.Double: generator.Emit(OpCodes.Ldc_R8, *(double*)addr); break;
                    default:
                    {
                        if (BaseTypes.pointerSize == 4)
                        {
                            LoadConstantI4(generator, *(int*)addr);
                        }
                        else
                        {
                            generator.Emit(OpCodes.Ldc_I8, *(long*)addr);
                        }
                        generator.Emit(OpCodes.Conv_I);
                    }
                    break;
                }
            }
            public void LoadConstant(ILGenerator generator, TypeIndex typeIndex, Literal literal)
            {
                LoadConstant(generator, typeIndex, (byte*)&literal.u64);
            }
            public void LoadConstantI4(ILGenerator generator, int value)
            {
                switch (value)
                {
                    case -1: generator.Emit(OpCodes.Ldc_I4_M1); break;
                    case 0: generator.Emit(OpCodes.Ldc_I4_0); break;
                    case 1: generator.Emit(OpCodes.Ldc_I4_1); break;
                    case 2: generator.Emit(OpCodes.Ldc_I4_2); break;
                    case 3: generator.Emit(OpCodes.Ldc_I4_3); break;
                    case 4: generator.Emit(OpCodes.Ldc_I4_4); break;
                    case 5: generator.Emit(OpCodes.Ldc_I4_5); break;
                    case 6: generator.Emit(OpCodes.Ldc_I4_6); break;
                    case 7: generator.Emit(OpCodes.Ldc_I4_7); break;
                    case 8: generator.Emit(OpCodes.Ldc_I4_8); break;
                    default:
                    {
                        if (value >= -128 && value <= 127)
                        {
                            generator.Emit(OpCodes.Ldc_I4_S, (sbyte)value);
                        }
                        else
                        {
                            generator.Emit(OpCodes.Ldc_I4, value);
                        }
                    }
                    break;
                }
            }
            public void LoadConstantI(ILGenerator generator, nint value)
            {
                if (BaseTypes.pointerSize == 4 || (value >= -128 && value <= 127))
                {
                    LoadConstantI4(generator, (int)value);
                }
                else
                {
                    generator.Emit(OpCodes.Ldc_I8, (long)value);
                }
                generator.Emit(OpCodes.Conv_I);
            }
            public void LoadIndirect(ILGenerator generator, TypeIndex typeIndex)
            {
                switch (typeIndex)
                {
                    case TypeIndex.Int8:
                        generator.Emit(OpCodes.Ldind_I1);
                        break;
                    case TypeIndex.UInt8:
                        generator.Emit(OpCodes.Ldind_U1);
                        break;
                    case TypeIndex.Int16:
                        generator.Emit(OpCodes.Ldind_I2);
                        break;
                    case TypeIndex.UInt16:
                        generator.Emit(OpCodes.Ldind_U2);
                        break;
                    case TypeIndex.Int32:
                        generator.Emit(OpCodes.Ldind_I4);
                        break;
                    case TypeIndex.UInt32:
                        generator.Emit(OpCodes.Ldind_U4);
                        break;
                    case TypeIndex.Int64:
                    case TypeIndex.UInt64:
                        generator.Emit(OpCodes.Ldind_I8);
                        break;
                    case TypeIndex.Float:
                        generator.Emit(OpCodes.Ldind_R4);
                        break;
                    case TypeIndex.Double:
                        generator.Emit(OpCodes.Ldind_R8);
                        break;
                    default:
                        ref Type type = ref assemblyData->types[(int)typeIndex];
                        if (type.IsPointerType || type.IsSignatureType)
                        {
                            generator.Emit(OpCodes.Ldind_I);
                        }
                        else
                        {
                            generator.Emit(OpCodes.Ldobj, exportTypes[(int)typeIndex].type);
                        }
                        break;
                }
            }

            public void WriteIndirect(ILGenerator generator, TypeIndex typeIndex)
            {
                switch (typeIndex)
                {
                    case TypeIndex.Int8:
                    case TypeIndex.UInt8:
                        generator.Emit(OpCodes.Stind_I1);
                        break;
                    case TypeIndex.Int16:
                    case TypeIndex.UInt16:
                        generator.Emit(OpCodes.Stind_I2);
                        break;
                    case TypeIndex.Int32:
                    case TypeIndex.UInt32:
                        generator.Emit(OpCodes.Stind_I4);
                        break;
                    case TypeIndex.Int64:
                    case TypeIndex.UInt64:
                        generator.Emit(OpCodes.Stind_I8);
                        break;
                    case TypeIndex.Float:
                        generator.Emit(OpCodes.Stind_R4);
                        break;
                    case TypeIndex.Double:
                        generator.Emit(OpCodes.Stind_R8);
                        break;
                    default:
                        ref Type type = ref assemblyData->types[(int)typeIndex];
                        if (type.IsPointerType || type.IsSignatureType)
                        {
                            generator.Emit(OpCodes.Stind_I);
                        }
                        else
                        {
                            generator.Emit(OpCodes.Stobj, exportTypes[(int)typeIndex].type);
                        }
                        break;
                }
            }

            public uint[] GetStackvarBuffer(int length)
            {
                if (stackvarBuffer == null || length > stackvarBuffer.Length)
                {
                    stackvarBuffer = new uint[length];
                }
                stackvarBuffer.AsSpan().Fill(~0u);
                return stackvarBuffer;
            }

        }

        public static void Export(PropaneAssembly assembly, ModuleBuilder moduleBuilder, PropaneRuntimeLibrary? runtimeLibrary = null)
        {
            ReadOnlySpan<byte> assemblyData = assembly.GetData();

            AssemblyData.ValidateData(assemblyData, runtimeLibrary);

            _ = new CLIAssemblyExporter(assemblyData, moduleBuilder, runtimeLibrary);
        }
    }
}