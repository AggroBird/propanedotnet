using PropaneDotNet.Core;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace PropaneDotNet.Toolchain
{
    using Int8 = SByte;
    using Type = Core.Type;
    using UInt8 = Byte;

    public unsafe class PropaneLinker : IValidationContext
    {
        private readonly Buffer<IndexType> globalTranslations = new();
        private readonly BinaryWriter globalData = new();
        private readonly BinaryWriter constantData = new();
        private readonly List<Global> globals = new();
        private readonly List<Initializer> initializers = new();
        private readonly BinaryBufferWriter stringData = new();
        private readonly List<StringOffset> stringDataEntries = new();
        private readonly BinaryWriter bytecodeWriter = new();

        private PropaneIntermediate intermediate = default!;
        private IdentifierIndex functionName;
        private IntermediateFunction.Definition functionDefinition = default!;
        private IntermediateSignature signature = default!;
        private byte* ibeg;
        private byte* iend;
        private byte* iptr;
        private TypeIndex lastReturnValue;
        private int labelIndex;
        private int instructionIndex;
        private OpCode instructionType;
        private bool hasReturned;


        private void SetReturnValue(TypeIndex type)
        {
            lastReturnValue = type;
        }
        private void ClearLastReturnValue()
        {
            lastReturnValue = TypeIndex.Void;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private T Read<T>() where T : unmanaged
        {
            T result = *(T*)iptr;
            iptr += sizeof(T);
            return result;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ref T Write<T>(ref byte* addr) where T : unmanaged
        {
            ref T result = ref *(T*)addr;
            addr += sizeof(T);
            return ref result;
        }

        private void WriteArgument(ValidatedArgument argument)
        {
            if (argument.header.Type == ArgumentType.Constant)
            {
                if (argument.header.Prefix == ArgumentPrefix.SizeOf)
                {
                    Header header = new(argument.header.Type, ConstantType.TypeSize, ArgumentInlineFlags.Packed);
                    bytecodeWriter.Write(header);
                    bytecodeWriter.WritePackedUnsigned(functionDefinition.unresolved[(int)argument.header.ConstantType].Index);
                    return;
                }

                ConstantType constantType = Utility.GetConstantType(argument.header.ConstantType);
                if (argument.literal.u64 == 0)
                {
                    // Zero constant
                    Header header = new(argument.header.Type, constantType, ArgumentInlineFlags.Zero);
                    bytecodeWriter.Write(header);
                }
                else
                {
                    Header header;
                    switch (constantType)
                    {
                        // No need to compress a byte, its already the smallest it can be
                        case ConstantType.Int8:
                            break;
                        case ConstantType.UInt8:
                            break;

                        case ConstantType.Int16:
                            if (argument.literal.i16 >= PackedInteger.SignedByteMin && argument.literal.i16 <= PackedInteger.SignedByteMax)
                            {
                                header = new(argument.header.Type, constantType, ArgumentInlineFlags.Packed);
                                bytecodeWriter.Write(header);
                                bytecodeWriter.WritePackedSigned(argument.literal.i16);
                                return;
                            }
                            break;
                        case ConstantType.UInt16:
                            if (argument.literal.u16 <= PackedInteger.UnsignedByteMax)
                            {
                                header = new(argument.header.Type, constantType, ArgumentInlineFlags.Packed);
                                bytecodeWriter.Write(header);
                                bytecodeWriter.WritePackedUnsigned(argument.literal.u16);
                                return;
                            }
                            break;

                        case ConstantType.Int32:
                            if (argument.literal.i32 >= PackedInteger.SignedMin && argument.literal.i32 <= PackedInteger.SignedMax)
                            {
                                header = new(argument.header.Type, constantType, ArgumentInlineFlags.Packed);
                                bytecodeWriter.Write(header);
                                bytecodeWriter.WritePackedSigned(argument.literal.i32);
                                return;
                            }
                            break;
                        case ConstantType.UInt32:
                        PtrAsUInt32:
                            if (argument.literal.u32 <= PackedInteger.UnsignedMax)
                            {
                                header = new(argument.header.Type, constantType, ArgumentInlineFlags.Packed);
                                bytecodeWriter.Write(header);
                                bytecodeWriter.WritePackedUnsigned(argument.literal.u32);
                                return;
                            }
                            break;

                        case ConstantType.Int64:
                            if (argument.literal.i64 >= PackedInteger.SignedMin && argument.literal.i64 <= PackedInteger.SignedMax)
                            {
                                header = new(argument.header.Type, constantType, ArgumentInlineFlags.Packed);
                                bytecodeWriter.Write(header);
                                bytecodeWriter.WritePackedSigned((int)argument.literal.i64);
                                return;
                            }
                            break;
                        case ConstantType.UInt64:
                        PtrAsUInt64:
                            if (argument.literal.u64 <= PackedInteger.UnsignedMax)
                            {
                                header = new(argument.header.Type, constantType, ArgumentInlineFlags.Packed);
                                bytecodeWriter.Write(header);
                                bytecodeWriter.WritePackedUnsigned((uint)argument.literal.u64);
                                return;
                            }
                            break;

                        case ConstantType.Float:
                            int asInt = (int)argument.literal.f32;
                            if (asInt == argument.literal.f32 && asInt != 0 && asInt >= PackedInteger.SignedMin && asInt <= PackedInteger.SignedMax)
                            {
                                header = new(argument.header.Type, constantType, ArgumentInlineFlags.Packed);
                                bytecodeWriter.Write(header);
                                bytecodeWriter.WritePackedSigned(asInt);
                                return;
                            }
                            break;

                        case ConstantType.Double:
                            asInt = (int)argument.literal.f64;
                            if (asInt == argument.literal.f64 && asInt != 0 && asInt >= PackedInteger.SignedMin && asInt <= PackedInteger.SignedMax)
                            {
                                header = new(argument.header.Type, constantType, ArgumentInlineFlags.Packed);
                                bytecodeWriter.Write(header);
                                bytecodeWriter.WritePackedSigned(asInt);
                                return;
                            }
                            break;

                        case ConstantType.Pointer:
                            if (BaseTypes.pointerSize == sizeof(int))
                            {
                                goto PtrAsUInt32;
                            }
                            else
                            {
                                goto PtrAsUInt64;
                            }

                        default:
                            throw new Exception("Malformed constant type");
                    }

                    header = new(argument.header.Type, constantType, ArgumentInlineFlags.None);
                    bytecodeWriter.Write(header);
                    bytecodeWriter.Write(constantType, argument.literal);
                }
            }
            else
            {
                if (argument.header.Index == Constants.IndexMax)
                {
                    // Retval
                    Header header = new(argument.header.Type, argument.header.Prefix, argument.header.Modifier, ArgumentInlineFlags.Zero);
                    bytecodeWriter.Write(header);
                }
                else
                {
                    // Regular packed index
                    Header header = new(argument.header.Type, argument.header.Prefix, argument.header.Modifier, ArgumentInlineFlags.Packed);
                    bytecodeWriter.Write(header);
                    bytecodeWriter.WritePackedUnsigned(argument.header.Index);
                }

                switch (argument.header.Modifier)
                {
                    case ArgumentModifier.DirectField:
                    case ArgumentModifier.IndirectField:
                        bytecodeWriter.WritePackedUnsigned((uint)argument.literal.offset);
                        break;
                    case ArgumentModifier.Index:
                        bytecodeWriter.Write(argument.literal.index);
                        break;
                }
            }
        }

        private Argument ReadArgument()
        {
            Argument argument = new(Read<PackedHeader>());
            if (argument.header.Type == ArgumentType.Constant)
            {
                switch (argument.header.ConstantType)
                {
                    case TypeIndex.Int8: argument.literal.i8 = Read<Int8>(); break;
                    case TypeIndex.UInt8: argument.literal.u8 = Read<UInt8>(); break;
                    case TypeIndex.Int16: argument.literal.i16 = Read<Int16>(); break;
                    case TypeIndex.UInt16: argument.literal.u16 = Read<UInt16>(); break;
                    case TypeIndex.Int32: argument.literal.i32 = Read<Int32>(); break;
                    case TypeIndex.UInt32: argument.literal.u32 = Read<UInt32>(); break;
                    case TypeIndex.Int64: argument.literal.i64 = Read<Int64>(); break;
                    case TypeIndex.UInt64: argument.literal.u64 = Read<UInt64>(); break;
                    case TypeIndex.Float: argument.literal.f32 = Read<Single>(); break;
                    case TypeIndex.Double: argument.literal.f64 = Read<Double>(); break;
                    case TypeIndex.VoidPointer: argument.literal.vptr = Read<IntPtr>(); break;
                    default: throw new Exception("Malformed constant type");
                }
            }
            else
            {
                switch (argument.header.Modifier)
                {
                    case ArgumentModifier.DirectField:
                    case ArgumentModifier.IndirectField:
                        argument.literal.offset = (OffsetIndex)functionDefinition.unresolved[(int)Read<OffsetIndex>()].Index;
                        break;
                    case ArgumentModifier.Index:
                        argument.literal.index = Read<nint>();
                        break;
                }
            }
            return argument;
        }
        private ValidatedArgument ResolveArgument(bool isAssignment)
        {
            return intermediate.ValidateArgument(this, ReadArgument(), isAssignment);
        }
        private ValidatedArgument ResolveOperand(bool isAssignment, TypeIndex destinationType)
        {
            return intermediate.ValidateOperand(this, ReadArgument(), isAssignment, destinationType);
        }


        private void ValidateBytecode(IdentifierIndex functionName, IntermediateFunction.Definition functionDefinition, IntermediateSignature signature, Span<byte> bytecode, uint[] patchedLabels)
        {
            this.functionName = functionName;
            this.functionDefinition = functionDefinition;
            this.signature = signature;
            labelIndex = 0;
            instructionIndex = 0;
            hasReturned = false;

            fixed (byte* bytecodePtr = bytecode)
            {
                iptr = bytecodePtr;
                ibeg = bytecodePtr;
                iend = bytecodePtr + bytecode.Length;

                lastReturnValue = TypeIndex.Void;

                uint writeStartPosition = (uint)bytecodeWriter.Length;

                while (true)
                {
                    if (iptr < ibeg || iptr > iend)
                    {
                        throw new Exception("Instruction pointer out of range");
                    }

                    uint readOffset = (uint)(iptr - ibeg);
                    uint writeOffset = (uint)bytecodeWriter.Length - writeStartPosition;
                    while (labelIndex < patchedLabels.Length && readOffset >= patchedLabels[labelIndex])
                    {
                        if (readOffset != patchedLabels[labelIndex])
                        {
                            throw new Exception("Invalid label offset");
                        }
                        patchedLabels[labelIndex] = writeOffset;
                        labelIndex++;
                        ClearLastReturnValue();
                        hasReturned = false;
                    }

                    if (iptr == iend)
                    {
                        if (!hasReturned)
                        {
                            if (signature.returnType != TypeIndex.Void)
                            {
                                throw new Exception($"Function expects a return value ({GetInstructionString()})");
                            }
                        }

                        break;
                    }

                    hasReturned = false;

                    instructionIndex++;

                    OpCode op = Read<OpCode>();
                    instructionType = op;
                    try
                    {
                        switch (op)
                        {
                            case OpCode.Noop:
                                bytecodeWriter.Write(op);
                                break;

                            case OpCode.Set:
                            {
                                ValidatedArgument lhs = ResolveArgument(true);
                                ValidatedArgument rhs = ResolveOperand(true, lhs.resultType);

                                intermediate.ValidateSet(lhs.resultType, rhs);

                                bytecodeWriter.Write(op);
                                WriteArgument(lhs);
                                WriteArgument(rhs);
                            }
                            break;

                            case OpCode.Conv:
                            {
                                ValidatedArgument lhs = ResolveArgument(true);
                                ValidatedArgument rhs = ResolveOperand(true, lhs.resultType);

                                if (lhs.resultType != rhs.resultType)
                                {
                                    intermediate.ValidateConv(lhs.resultType, rhs);
                                }
                                else
                                {
                                    // Change to set
                                    op = OpCode.Set;
                                }

                                bytecodeWriter.Write(op);
                                WriteArgument(lhs);
                                WriteArgument(rhs);
                            }
                            break;

                            case OpCode.Not:
                            case OpCode.Neg:
                            {
                                ValidatedArgument lhs = ResolveArgument(true);

                                intermediate.ValidateAri(op, lhs.resultType, lhs);

                                bytecodeWriter.Write(op);
                                WriteArgument(lhs);
                            }
                            break;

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
                            {
                                ValidatedArgument lhs = ResolveArgument(true);
                                ValidatedArgument rhs = ResolveOperand(false, lhs.resultType);

                                intermediate.ValidateAri(op, lhs.resultType, rhs);

                                bytecodeWriter.Write(op);
                                WriteArgument(lhs);
                                WriteArgument(rhs);
                            }
                            break;

                            case OpCode.Padd:
                            case OpCode.Psub:
                            {
                                ValidatedArgument lhs = ResolveArgument(true);
                                ValidatedArgument rhs = ResolveOperand(false, lhs.resultType);

                                intermediate.ValidatePari(lhs.resultType, rhs);

                                bytecodeWriter.Write(op);
                                WriteArgument(lhs);
                                WriteArgument(rhs);
                            }
                            break;

                            case OpCode.Pdif:
                            {
                                ValidatedArgument lhs = ResolveArgument(false);
                                ValidatedArgument rhs = ResolveOperand(false, lhs.resultType);

                                intermediate.ValidatePdif(lhs.resultType, rhs);

                                SetReturnValue(BaseTypes.offsetType);

                                bytecodeWriter.Write(op);
                                WriteArgument(lhs);
                                WriteArgument(rhs);
                            }
                            break;

                            case OpCode.Ceq:
                            case OpCode.Cne:
                            case OpCode.Cgt:
                            case OpCode.Cge:
                            case OpCode.Clt:
                            case OpCode.Cle:
                            {
                                ValidatedArgument lhs = ResolveArgument(false);
                                ValidatedArgument rhs = ResolveOperand(false, lhs.resultType);

                                intermediate.ValidateCmp(op, lhs.resultType, rhs);

                                SetReturnValue(TypeIndex.Int32);

                                bytecodeWriter.Write(op);
                                WriteArgument(lhs);
                                WriteArgument(rhs);
                            }
                            break;

                            case OpCode.Cze:
                            case OpCode.Cnz:
                            {
                                ValidatedArgument lhs = ResolveArgument(false);

                                intermediate.ValidateCmp(op, lhs.resultType, lhs);

                                SetReturnValue(TypeIndex.Int32);

                                bytecodeWriter.Write(op);
                                WriteArgument(lhs);
                            }
                            break;

                            case OpCode.Br:
                            {
                                LabelIndex label = Read<LabelIndex>();

                                ClearLastReturnValue();

                                bytecodeWriter.Write(op);
                                bytecodeWriter.Write(label);
                            }
                            break;

                            case OpCode.Beq:
                            case OpCode.Bne:
                            case OpCode.Bgt:
                            case OpCode.Bge:
                            case OpCode.Blt:
                            case OpCode.Ble:
                            {
                                LabelIndex label = Read<LabelIndex>();

                                ValidatedArgument lhs = ResolveArgument(false);
                                ValidatedArgument rhs = ResolveOperand(false, lhs.resultType);

                                intermediate.ValidateCmp(op - (OpCode.Br - (OpCode.Ceq - 1)), lhs.resultType, rhs);

                                ClearLastReturnValue();

                                bytecodeWriter.Write(op);
                                bytecodeWriter.Write(label);
                                WriteArgument(lhs);
                                WriteArgument(rhs);
                            }
                            break;

                            case OpCode.Bze:
                            case OpCode.Bnz:
                            {
                                LabelIndex label = Read<LabelIndex>();

                                ValidatedArgument lhs = ResolveArgument(false);
                                intermediate.ValidateCmp(op - (OpCode.Br - (OpCode.Ceq - 1)), lhs.resultType, lhs);

                                ClearLastReturnValue();

                                bytecodeWriter.Write(op);
                                bytecodeWriter.Write(label);
                                WriteArgument(lhs);
                            }
                            break;

                            case OpCode.Sw:
                            {
                                ValidatedArgument arg = ResolveArgument(false);
                                if (!BaseTypes.IsIntegral(arg.resultType))
                                {
                                    throw new Exception($"Non-integral type '{GetName(arg.resultType)}' is not valid for switch instruction");
                                }

                                uint labelCount = Read<uint>();

                                ClearLastReturnValue();

                                bytecodeWriter.Write(op);
                                WriteArgument(arg);
                                bytecodeWriter.WritePackedUnsigned(labelCount);
                                int labelArrayLength = sizeof(LabelIndex) * (int)labelCount;
                                bytecodeWriter.Write(new Span<byte>(iptr, labelArrayLength));
                                iptr += labelArrayLength;
                            }
                            break;

                            case OpCode.Call:
                            {
                                FunctionIndex function = Read<FunctionIndex>();
                                function = (FunctionIndex)functionDefinition.unresolved[(int)function].Index;

                                IntermediateFunction callFunction = intermediate.functions.Get(function);
                                IntermediateSignature callSignature = intermediate.signatures.Get(callFunction.signature);

                                byte argumentCount = Read<byte>();
                                if (argumentCount != callSignature.parameters.Length)
                                {
                                    throw new Exception($"Provided argument count does not match signature parameter count: {argumentCount} provided where {callSignature.parameters.Length} expected");
                                }

                                bytecodeWriter.Write(op);
                                bytecodeWriter.Write(function);
                                bytecodeWriter.Write(argumentCount);

                                for (int i = 0; i < argumentCount; i++)
                                {
                                    TypeIndex paramType = callSignature.parameters[i];

                                    ValidatedArgument arg = ResolveOperand(true, paramType);

                                    intermediate.ValidateSet(paramType, arg);

                                    WriteArgument(arg);
                                }
                                SetReturnValue(callSignature.returnType);
                            }
                            break;

                            case OpCode.Callv:
                            {
                                ValidatedArgument lhs = ResolveArgument(false);
                                TypeFlagsMask lhsType = intermediate.types.Get(lhs.resultType).flags;
                                if (!lhsType.IsSignatureType)
                                {
                                    throw new Exception($"Type '{GetName(lhs.resultType)}' is not a valid function pointer");
                                }

                                IntermediateSignature callSignature = intermediate.signatures.Get(intermediate.types.Get(lhs.resultType).GetDefinitionSafe().generatedTypeInfo.signatureInfo.signatureIndex);
                                byte argumentCount = Read<byte>();
                                if (argumentCount != callSignature.parameters.Length)
                                {
                                    throw new Exception($"Provided argument count does not match signature parameter count: {argumentCount} provided where {callSignature.parameters.Length} expected");
                                }

                                bytecodeWriter.Write(op);
                                WriteArgument(lhs);
                                bytecodeWriter.Write(argumentCount);

                                for (int i = 0; i < argumentCount; i++)
                                {
                                    TypeIndex paramType = callSignature.parameters[i];

                                    ValidatedArgument arg = ResolveOperand(true, paramType);

                                    intermediate.ValidateSet(paramType, arg);

                                    WriteArgument(arg);
                                }
                                SetReturnValue(callSignature.returnType);
                            }
                            break;

                            case OpCode.Ret:
                            {
                                if (signature.returnType != TypeIndex.Void)
                                {
                                    throw new Exception($"Function expects a return value");
                                }

                                bytecodeWriter.Write(op);

                                hasReturned = true;
                            }
                            break;

                            case OpCode.Retv:
                            {
                                if (signature.returnType == TypeIndex.Void)
                                {
                                    throw new Exception($"Function does not expect a return value");
                                }
                                hasReturned = true;

                                ValidatedArgument retval = ResolveOperand(true, TypeIndex.Void);

                                intermediate.ValidateSet(signature.returnType, retval);

                                bytecodeWriter.Write(op);
                                WriteArgument(retval);
                            }
                            break;

                            case OpCode.Dump:
                            {
                                ValidatedArgument lhs = ResolveOperand(false, TypeIndex.Void);

                                bytecodeWriter.Write(op);
                                WriteArgument(lhs);
                            }
                            break;

                            default:
                                throw new Exception($"Malformed opcode: {op}");
                        }
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"{ex.Message} ({GetInstructionString()})", ex);
                    }
                }
            }
        }

        // These validation functions apply translation of pending unresolved
        TypeIndex IValidationContext.GetStackvarType(ref PackedHeader header)
        {
            if (header.Index >= (uint)functionDefinition.stack.Length)
            {
                throw new Exception($"Stack index out of range: {header.Index}/{functionDefinition.stack.Length}");
            }

            return functionDefinition.stack[(int)header.Index];
        }
        TypeIndex IValidationContext.GetParameterType(ref PackedHeader header)
        {
            if (header.Index >= (uint)signature.parameters.Length)
            {
                throw new Exception($"Parameter index out of range: {header.Index}/{signature.parameters.Length}");
            }

            return signature.parameters[(int)header.Index];
        }
        TypeIndex IValidationContext.GetGlobalType(ref PackedHeader header)
        {
            var unresolved = functionDefinition.unresolved[(int)header.Index];
            if (unresolved.Type == UnresolvedType.Global)
            {
                IntermediateGlobal intermediateGlobal = intermediate.globals.Get((GlobalIndex)unresolved.Index);
                header.Index = (uint)globalTranslations[(int)intermediateGlobal.index];
                return intermediateGlobal.type;
            }
            else if (unresolved.Type == UnresolvedType.Function)
            {
                IntermediateFunction intermediateFunction = intermediate.functions.Get((FunctionIndex)unresolved.Index);
                TypeIndex signatureType = intermediate.EnsureSignatureTypeForFunction(intermediateFunction.index);

                if (intermediateFunction.symbolConstant == GlobalIndex.Invalid)
                {
                    intermediateFunction.symbolConstant = (GlobalIndex)globals.Count;

                    int offset = constantData.Length;
                    constantData.Write((IntPtr)intermediateFunction.index ^ unchecked((IntPtr)Constants.FunctionIndexMask));

                    globals.Add(new()
                    {
                        index = (GlobalIndex)globals.Count,
                        identifier = IdentifierIndex.Invalid,
                        type = signatureType,
                        flags = TypeFlags.IsConstant,
                        offset = (nuint)offset,
                    });
                }
                header.Index = (uint)intermediateFunction.symbolConstant;
                return signatureType;
            }
            else
            {
                throw new Exception("Malformed untranslated index type");
            }
        }
        TypeIndex IValidationContext.GetRetvalType()
        {
            return lastReturnValue;
        }
        TypeIndex IValidationContext.ApplyOffset(TypeIndex type, OffsetIndex offset)
        {
            IntermediateOffset intermediateOffset = intermediate.offsets.Get(offset);

            if (intermediateOffset.parentType != type)
            {
                throw new Exception($"Field offset root type '{GetName(intermediateOffset.parentType)}' does not match variable type '{GetName(type)}'");
            }

            IntermediateType parentType = intermediate.types.Get(type);
            if (parentType.flags.IsGeneratedType)
            {
                throw new Exception("Malformed struct type");
            }

            return intermediateOffset.fieldType;
        }
        TypeIndex IValidationContext.ApplyIndex(TypeIndex type, nint index)
        {
            IntermediateType intermediateType = intermediate.types.Get(type);

            if (!intermediateType.flags.IsPointerType && !intermediateType.flags.IsArrayType)
            {
                throw new Exception($"Malformed generated type: {GetName(type)}");
            }

            return intermediateType.GetDefinitionSafe().generatedTypeInfo.arrayInfo.underlyingType;
        }

        internal ReadOnlySpan<char> GetName(TypeIndex type) => intermediate.GetName(type);
        internal ReadOnlySpan<char> GetName(FunctionIndex function) => intermediate.GetName(function);
        internal ReadOnlySpan<char> GetName(GlobalIndex global) => intermediate.GetName(global);
        internal ReadOnlySpan<char> GetName(FieldIndex field) => intermediate.GetName(field);
        internal ReadOnlySpan<char> GetName(IdentifierIndex identifier) => intermediate.GetName(identifier);

        private string GetInstructionString()
        {
            return $"{GetName(functionName)} #{instructionIndex}: {instructionType}";
        }


        public PropaneAssembly Link(PropaneIntermediate intermediate, PropaneRuntimeLibrary? runtimeLibrary = null)
        {
            unsafe
            {
                this.intermediate = intermediate;

                globalTranslations.InitializeTranslateBuffer(intermediate.globals.Count);
                globalData.Clear(true);
                constantData.Clear(true);
                globals.Clear();
                initializers.Clear();
                stringData.Clear();
                stringDataEntries.Clear();
                bytecodeWriter.Clear();

                int totalAssemblySize = sizeof(AssemblyData);

                // Count types
                foreach (var type in intermediate.types)
                {
                    TypeSizeInfo ResolveTypeRecursive(IntermediateType type)
                    {
                        TypeFlagsMask flags = type.flags;
                        if (flags.IsResolved || BaseTypes.IsBaseType(type.index))
                        {
                            return type.sizeInfo;
                        }
                        else if (flags.IsResolving)
                        {
                            throw new Exception($"Type definition '{intermediate.GetName(type)}' is recursive");
                        }
                        else
                        {
                            TypeSizeInfo sizeInfo = default;
                            if (flags.IsPointerType || flags.IsSignatureType)
                            {
                                var pointerSize = BaseTypes.pointerSize;
                                sizeInfo = new(pointerSize);
                            }
                            else if (flags.IsArrayType)
                            {
                                IntermediateType.Definition definition = type.GetDefinitionSafe();
                                var arrayInfo = definition.generatedTypeInfo.arrayInfo;
                                IntermediateType underlyingType = intermediate.types.Get(arrayInfo.underlyingType);
                                sizeInfo = ResolveTypeRecursive(underlyingType);
                                nuint arrayTotalByteSize = sizeInfo.size * arrayInfo.arraySize;
                                if (arrayTotalByteSize / arrayInfo.arraySize != sizeInfo.size || arrayTotalByteSize == 0)
                                {
                                    throw new Exception($"Array size overflow ({sizeInfo.size} * {arrayTotalByteSize})");
                                }
                                sizeInfo.size = arrayTotalByteSize;
                            }
                            else
                            {
                                type.flags = flags | ExtendedTypeFlags.IsResolving;

                                IntermediateType srcType = intermediate.types.Get(type.index);
                                if (!srcType.TryGetDefinition(out IntermediateType.Definition? definition))
                                {
                                    throw new Exception($"Failed to find a definition for type '{intermediate.GetName(type)}'");
                                }

                                if (definition.fields.Length > 0)
                                {
                                    foreach (var field in definition.fields)
                                    {
                                        var srcField = intermediate.fields.Get(field);
                                        srcField.sizeInfo = ResolveTypeRecursive(intermediate.types.Get(srcField.fieldType));
                                        sizeInfo.pack = Math.Max(sizeInfo.pack, srcField.sizeInfo.pack);
                                    }
                                    if (definition.desiredPacking != 0)
                                    {
                                        sizeInfo.pack = Math.Min(sizeInfo.pack, definition.desiredPacking);
                                    }
                                    foreach (var field in definition.fields)
                                    {
                                        var srcField = intermediate.fields.Get(field);
                                        var minAlign = Math.Min(srcField.sizeInfo.pack, sizeInfo.pack);
                                        sizeInfo.size += (minAlign - sizeInfo.size % minAlign) % minAlign;
                                        srcField.offset = sizeInfo.size;
                                        sizeInfo.size += srcField.sizeInfo.size;
                                    }
                                    sizeInfo.size += (sizeInfo.pack - sizeInfo.size % sizeInfo.pack) % sizeInfo.pack;
                                }
                                else
                                {
                                    throw new Exception($"Type '{intermediate.GetName(type)}' cannot be empty");
                                }
                            }
                            type.flags = flags | ExtendedTypeFlags.IsResolved;
                            type.sizeInfo = sizeInfo;
                            return sizeInfo;
                        }
                    }

                    ResolveTypeRecursive(type);
                }

                // Count signatures
                foreach (var signature in intermediate.signatures)
                {
                    totalAssemblySize += sizeof(Variable) * signature.parameters.Length;
                }
                totalAssemblySize += sizeof(Signature) * intermediate.signatures.Count;

                // Count offsets
                foreach (var offset in intermediate.offsets)
                {
                    totalAssemblySize += sizeof(ushort) * offset.address.Length;
                }
                totalAssemblySize += sizeof(Offset) * intermediate.offsets.Count;

                // Build globals
                foreach (var global in intermediate.globals)
                {
                    if (!global.TryGetDefinition(out var definition))
                    {
                        throw new Exception($"Failed to find a definition for global '{intermediate.GetName(global)}'");
                    }

                    bool isConstant = global.flags.IsConstant;
                    BinaryWriter writer = isConstant ? constantData : globalData;

                    GlobalIndex newIndex = (GlobalIndex)globals.Count;
                    globalTranslations[(int)global.index] = newIndex;

                    IntermediateType globalType = intermediate.types.Get(global.type);
                    int offset = writer.Length;
                    writer.Length += (int)globalType.sizeInfo.size;

                    globals.Add(new()
                    {
                        index = newIndex,
                        identifier = global.identifier,
                        type = global.type,
                        flags = isConstant ? TypeFlags.IsConstant : TypeFlags.None,
                        offset = (nuint)offset,
                    });

                    void WriteDataRecursive(byte* globalPtr, ref byte* writeDst, IntermediateType type, ref Argument* args, ref int count)
                    {
                        TypeFlagsMask flags = type.flags;
                        if (type.IsBaseType || flags.IsPointerType)
                        {
                            Argument arg = *args++;
                            count--;

                            if (arg.header.Type == ArgumentType.Constant)
                            {
                                if (arg.header.Prefix == ArgumentPrefix.SizeOf)
                                {
                                    if (type.index != BaseTypes.sizeType)
                                    {
                                        throw new Exception("Invalid size type");
                                    }

                                    Initializer initializer = new()
                                    {
                                        offset = (nuint)(writeDst - globalPtr),
                                        global = newIndex,
                                        flags = InitializerFlags.IsSizeOf,
                                        data = new InitializerData() { sizeOf = new() { type = (TypeIndex)arg.header.Index } },
                                    };

                                    initializers.Add(initializer);

                                    Write<nuint>(ref writeDst) = 0;
                                }
                                else
                                {
                                    TypeIndex constantType = arg.header.ConstantType;
                                    if (flags.IsPointerType)
                                    {
                                        if (constantType != TypeIndex.VoidPointer)
                                        {
                                            throw new Exception("Invalid pointer value");
                                        }
                                    }
                                    else if (constantType != type.index)
                                    {
                                        throw new Exception("Invalid constant value");
                                    }

                                    switch (constantType)
                                    {
                                        case TypeIndex.Int8: Write<Int8>(ref writeDst) = arg.literal.i8; break;
                                        case TypeIndex.UInt8: Write<UInt8>(ref writeDst) = arg.literal.u8; break;
                                        case TypeIndex.Int16: Write<Int16>(ref writeDst) = arg.literal.i16; break;
                                        case TypeIndex.UInt16: Write<UInt16>(ref writeDst) = arg.literal.u16; break;
                                        case TypeIndex.Int32: Write<Int32>(ref writeDst) = arg.literal.i32; break;
                                        case TypeIndex.UInt32: Write<UInt32>(ref writeDst) = arg.literal.u32; break;
                                        case TypeIndex.Int64: Write<Int64>(ref writeDst) = arg.literal.i64; break;
                                        case TypeIndex.UInt64: Write<UInt64>(ref writeDst) = arg.literal.u64; break;
                                        case TypeIndex.Float: Write<float>(ref writeDst) = arg.literal.f32; break;
                                        case TypeIndex.Double: Write<double>(ref writeDst) = arg.literal.f64; break;
                                        case TypeIndex.VoidPointer: Write<IntPtr>(ref writeDst) = arg.literal.vptr; break;
                                        default: throw new Exception("Invalid literal type");
                                    }
                                }
                            }
                            else if (arg.header.Type == ArgumentType.Global)
                            {
                                if (!flags.IsPointerType)
                                {
                                    throw new Exception($"Cannot apply global initializer to non-pointer type '{intermediate.GetName(type)}'");
                                }
                                if (arg.header.Prefix != ArgumentPrefix.AddressOf)
                                {
                                    throw new Exception("Global address initializer value must be a pointer");
                                }

                                IntermediateGlobal targetGlobal = intermediate.globals.Get((GlobalIndex)arg.header.Index);
                                IntermediateType targetGlobalType = intermediate.types.Get(targetGlobal.type);
                                IntermediateType destinationType = intermediate.types.Get(type.GetDefinitionSafe().generatedTypeInfo.pointerInfo.underlyingType);

                                Initializer initializer = new()
                                {
                                    offset = (nuint)(writeDst - globalPtr),
                                    global = newIndex,
                                    flags = InitializerFlags.IsPointer,
                                    data = new InitializerData() { pointer = new() { target = targetGlobal.index } },
                                };
                                if (arg.header.Modifier != ArgumentModifier.None)
                                {
                                    if (arg.header.Modifier == ArgumentModifier.DirectField)
                                    {
                                        IntermediateOffset offset = intermediate.offsets.Get(arg.literal.offset);
                                        if (offset.parentType != targetGlobalType.index)
                                        {
                                            throw new Exception("Invalid offset provided");
                                        }
                                        initializer.flags |= InitializerFlags.ApplyOffset;
                                        initializer.data.pointer.modifier.offset = offset.index;
                                        targetGlobalType = intermediate.types.Get(offset.fieldType);
                                    }
                                    else if (arg.header.Modifier == ArgumentModifier.Index)
                                    {
                                        if (targetGlobalType.flags.IsArrayType)
                                        {
                                            var arrayInfo = targetGlobalType.GetDefinitionSafe().generatedTypeInfo.arrayInfo;
                                            if (arg.literal.index < 0 || (nuint)arg.literal.index >= arrayInfo.arraySize)
                                            {
                                                throw new Exception("Initializer array index out of range");
                                            }
                                            initializer.flags |= InitializerFlags.ApplyIndex;
                                            initializer.data.pointer.modifier.index = arg.literal.index;
                                            targetGlobalType = intermediate.types.Get(arrayInfo.underlyingType);
                                        }
                                        else
                                        {
                                            throw new Exception("Initializer array index must be applied to an array");
                                        }
                                    }
                                    else if (arg.header.Modifier == ArgumentModifier.IndirectField)
                                    {
                                        throw new Exception("Global initializer cannot use indirection");
                                    }
                                }

                                if (type.index != TypeIndex.VoidPointer && destinationType.index != targetGlobalType.index)
                                {
                                    throw new Exception("Invalid pointer assignment in initializer");
                                }

                                initializers.Add(initializer);

                                Write<IntPtr>(ref writeDst) = IntPtr.Zero;
                            }
                            else
                            {
                                throw new Exception("Invalid global value initializer");
                            }
                        }
                        else if (flags.IsArrayType)
                        {
                            var arrayInfo = type.GetDefinitionSafe().generatedTypeInfo.arrayInfo;
                            var underlyingType = intermediate.types.Get(arrayInfo.underlyingType);
                            for (nuint i = 0; i < arrayInfo.arraySize && count > 0; i++)
                            {
                                WriteDataRecursive(globalPtr, ref writeDst, underlyingType, ref args, ref count);
                            }
                        }
                        else if (flags.IsSignatureType)
                        {
                            Argument arg = *args++;
                            static bool IsNullConstant(in Argument argument)
                            {
                                return argument.header.Type == ArgumentType.Constant && argument.header.ConstantType == TypeIndex.VoidPointer && argument.literal.u64 == 0;
                            }
                            count--;
                            if (IsNullConstant(arg))
                            {
                                Write<IntPtr>(ref writeDst) = IntPtr.Zero;
                            }
                            else
                            {
                                if (!arg.header.FunctionAddressFlag || arg.header.Modifier != ArgumentModifier.None || arg.header.Prefix != ArgumentPrefix.None)
                                {
                                    throw new Exception($"Invalid function address initializer provided for global '{intermediate.GetName(global)}'");
                                }

                                IntermediateFunction function = intermediate.functions.Get((FunctionIndex)arg.header.Index);
                                IntermediateSignature signature = intermediate.signatures.Get(function.signature);
                                if (signature.signatureType != type.index)
                                {
                                    throw new Exception($"Incompatible initializer provided for function address for global '{intermediate.GetName(global)}'");
                                }

                                Write<IntPtr>(ref writeDst) = (IntPtr)function.index ^ unchecked((IntPtr)Constants.FunctionIndexMask);
                            }
                        }
                        else
                        {
                            byte* currentWriteAddress = writeDst;
                            FieldIndex[] fieldIndices = type.GetDefinitionSafe().fields;
                            for (int i = 0; i < fieldIndices.Length && count > 0; i++)
                            {
                                IntermediateField field = intermediate.fields.Get(fieldIndices[i]);
                                IntermediateType fieldType = intermediate.types.Get(field.fieldType);
                                writeDst = currentWriteAddress + field.offset;
                                WriteDataRecursive(globalPtr, ref writeDst, fieldType, ref args, ref count);
                            }
                            writeDst = currentWriteAddress + type.sizeInfo.size;
                        }
                    }

                    int count = definition.values.Length;
                    if (count > 0)
                    {
                        fixed (byte* writeDstPtr = writer.AsSpan(offset))
                        {
                            fixed (Argument* argsPtr = definition.values)
                            {
                                byte* writeDst = writeDstPtr;
                                Argument* args = argsPtr;
                                WriteDataRecursive(writeDst, ref writeDst, globalType, ref args, ref count);
                                if (count != 0)
                                {
                                    throw new Exception($"Too many initializer values provided for global '{intermediate.GetName(global)}'");
                                }
                            }
                        }
                    }
                }
                totalAssemblySize += globalData.Length;
                totalAssemblySize += sizeof(Initializer) * initializers.Count;

                foreach (var function in intermediate.functions)
                {
                    if (!function.flags.IsExternal)
                    {
                        if (!function.TryGetDefinition(out var definition))
                        {
                            throw new Exception($"Failed to find a definition for function '{intermediate.GetName(function)}'");
                        }
                        // Reset symbol constants
                        function.symbolConstant = GlobalIndex.Invalid;
                    }
                }

                // Resolve functions
                foreach (var function in intermediate.functions)
                {
                    IntermediateSignature signature = intermediate.signatures.Get(function.signature);

                    if (!function.flags.IsExternal)
                    {
                        IntermediateFunction.Definition definition = function.GetDefinitionSafe();

                        totalAssemblySize += sizeof(Parameter) * definition.parameters.Length;
                        totalAssemblySize += sizeof(uint) * definition.labels.Length;
                        totalAssemblySize += sizeof(Variable) * definition.stack.Length;

                        if (definition.bytecode.Length > 0)
                        {
                            function.bytecodeOffset = bytecodeWriter.Length;
                            if (function.patchedLabels.Length != definition.labels.Length)
                            {
                                function.patchedLabels = new uint[definition.labels.Length];
                            }
                            definition.labels.CopyTo(function.patchedLabels);
                            ValidateBytecode(function.identifier, definition, signature, definition.bytecode, function.patchedLabels);
                            function.bytecodeLength = bytecodeWriter.Length - function.bytecodeOffset;
                        }
                    }
                }
                totalAssemblySize += sizeof(Function) * intermediate.functions.Count;
                totalAssemblySize += bytecodeWriter.Length;

                // Count constants after compiling bytecode, since it can emit new types
                totalAssemblySize += constantData.Length;
                totalAssemblySize += sizeof(Global) * globals.Count;

                // Count types after precompiling bytecode, since it can emit types
                totalAssemblySize += sizeof(Type) * intermediate.types.Count;
                foreach (var type in intermediate.types)
                {
                    if (!type.TryGetDefinition(out var definition))
                    {
                        throw new Exception($"Failed to find a definition for type '{intermediate.GetName(type)}'");
                    }
                    totalAssemblySize += sizeof(Field) * definition.fields.Length;
                }

                // Build string data
                foreach (var entry in intermediate.database.Entries)
                {
                    uint offset = (uint)stringData.Offset;
                    Encoding.UTF8.GetBytes(intermediate.database.GetName(entry.index), stringData);
                    uint length = (uint)(stringData.Length - offset);
                    if (offset > uint.MaxValue || length > uint.MaxValue)
                    {
                        throw new Exception("String data entry length exceeds maximum");
                    }
                    stringDataEntries.Add(new(offset, length));
                }

                totalAssemblySize += sizeof(StringOffset) * stringDataEntries.Count;
                totalAssemblySize += stringData.Length;

                byte[] bytes = new byte[totalAssemblySize + sizeof(uint)];
                fixed (byte* dstBytesPtr = bytes)
                {
                    AssemblyData* assemblyData = (AssemblyData*)dstBytesPtr;
                    assemblyData->header = Constants.assemblyHeaderConstant;
                    assemblyData->version = Platform.GetVersion();
                    assemblyData->runtimeHash = runtimeLibrary == null ? 0 : runtimeLibrary.GetRuntimeHash();

                    int writePos = sizeof(AssemblyData);
                    byte* baseAddress = dstBytesPtr;
                    Span<T> GetBuffer<T>(int count, ref Block<T> block, ref int offset) where T : unmanaged
                    {
                        fixed (Block<T>* blockAddress = &block)
                        {
                            uint fieldOffset = (uint)((byte*)blockAddress - baseAddress);
                            block = new((uint)offset - fieldOffset, (uint)count);
                            int byteLength = sizeof(T) * count;
                            Span<byte> dst = bytes.AsSpan(offset, byteLength);
                            offset += byteLength;
                            return MemoryMarshal.Cast<byte, T>(dst);
                        }
                    }

                    // Types
                    Span<Type> types = GetBuffer(intermediate.types.Count, ref assemblyData->types, ref writePos);
                    for (int idx = 0; idx < intermediate.types.Count; idx++)
                    {
                        IntermediateType srcType = intermediate.types[idx];
                        var definition = srcType.GetDefinitionSafe();
                        ref Type dstType = ref types[idx];
                        dstType.identifier = srcType.identifier;
                        dstType.index = srcType.index;
                        dstType.flags = srcType.flags;
                        dstType.generatedTypeInfo = definition.generatedTypeInfo;
                        dstType.pointerType = srcType.pointerType;
                        dstType.size = srcType.sizeInfo.size;
                        dstType.flags |= (TypeFlags)(definition.desiredPacking << TypeFlagsMask.PackFlagOffset);
                        Span<Field> fields = GetBuffer(definition.fields.Length, ref dstType.fields, ref writePos);
                        for (int i = 0; i < definition.fields.Length; i++)
                        {
                            IntermediateField field = intermediate.fields.Get(definition.fields[i]);
                            fields[i] = new()
                            {
                                identifier = field.identifier,
                                type = field.fieldType,
                                offset = field.offset,
                            };
                        }
                    }

                    // Signatures
                    Span<Signature> signatures = GetBuffer(intermediate.signatures.Count, ref assemblyData->signatures, ref writePos);
                    for (int idx = 0; idx < intermediate.signatures.Count; idx++)
                    {
                        IntermediateSignature srcSignature = intermediate.signatures[idx];
                        ref Signature dstSignature = ref signatures[idx];
                        dstSignature.index = srcSignature.index;
                        dstSignature.returnType = srcSignature.returnType;
                        Span<Variable> variables = GetBuffer(srcSignature.parameters.Length, ref dstSignature.parameters, ref writePos);
                        srcSignature.parameterSize = 0;
                        for (int i = 0; i < variables.Length; i++)
                        {
                            TypeIndex parameterType = srcSignature.parameters[i];
                            variables[i] = new()
                            {
                                type = parameterType,
                                offset = srcSignature.parameterSize,
                            };
                            srcSignature.parameterSize += intermediate.types[(int)parameterType].sizeInfo.size;
                        }
                        dstSignature.parameterSize = srcSignature.parameterSize;
                    }

                    // Offsets
                    Span<Offset> offsets = GetBuffer(intermediate.offsets.Count, ref assemblyData->offsets, ref writePos);
                    for (int idx = 0; idx < intermediate.offsets.Count; idx++)
                    {
                        IntermediateOffset srcOffset = intermediate.offsets[idx];
                        ref Offset dstOffset = ref offsets[idx];
                        dstOffset.index = srcOffset.index;
                        dstOffset.parentType = srcOffset.parentType;
                        dstOffset.fieldType = srcOffset.fieldType;
                        var address = GetBuffer(srcOffset.address.Length, ref dstOffset.address, ref writePos);
                        IntermediateType currentType = intermediate.types[(int)srcOffset.parentType];
                        srcOffset.offset = 0;
                        for (int i = 0; i < address.Length; i++)
                        {
                            ushort fieldIndex = srcOffset.address[i];
                            IntermediateField currentField = intermediate.fields[(int)currentType.GetDefinitionSafe().fields[fieldIndex]];
                            srcOffset.offset += currentField.offset;
                            currentType = intermediate.types[(int)currentField.fieldType];
                            address[i] = fieldIndex;
                        }
                        dstOffset.offset = srcOffset.offset;
                    }

                    // Functions
                    Span<Function> functions = GetBuffer(intermediate.functions.Count, ref assemblyData->functions, ref writePos);
                    for (int idx = 0; idx < intermediate.functions.Count; idx++)
                    {
                        IntermediateFunction srcFunction = intermediate.functions[idx];
                        IntermediateSignature signature = intermediate.signatures[(int)srcFunction.signature];
                        ref Function dstFunction = ref functions[idx];
                        dstFunction.identifier = srcFunction.identifier;
                        dstFunction.index = srcFunction.index;
                        dstFunction.flags = srcFunction.flags;
                        dstFunction.signature = srcFunction.signature;
                        srcFunction.stackSize = signature.parameterSize;
                        if (!srcFunction.flags.IsExternal)
                        {
                            dstFunction.externalIndex = ~0u;

                            var definition = srcFunction.GetDefinitionSafe();
                            if (definition.parameters.Length > 0)
                            {
                                if (definition.parameters.Length != signature.parameters.Length)
                                {
                                    throw new Exception($"Function '{intermediate.GetName(srcFunction)}' parameter count does not match signature parameter count: {definition.parameters.Length}/{signature.parameters.Length}");
                                }
                                Span<Parameter> parameters = GetBuffer(definition.parameters.Length, ref dstFunction.parameters, ref writePos);
                                for (int i = 0; i < parameters.Length; i++)
                                {
                                    IntermediateParameter parameter = intermediate.parameters.Get(definition.parameters[i]);
                                    parameters[i] = new Parameter()
                                    {
                                        identifier = parameter.identifier,
                                    };
                                }
                            }
                            if (definition.stack.Length > 0)
                            {
                                Span<Variable> stack = GetBuffer(definition.stack.Length, ref dstFunction.stack, ref writePos);
                                for (int i = 0; i < stack.Length; i++)
                                {
                                    TypeIndex stackvarType = definition.stack[i];
                                    stack[i] = new()
                                    {
                                        type = stackvarType,
                                        offset = srcFunction.stackSize,
                                    };
                                    srcFunction.stackSize += intermediate.types[(int)stackvarType].sizeInfo.size;
                                }
                            }
                            if (srcFunction.patchedLabels.Length > 0)
                            {
                                srcFunction.patchedLabels.CopyTo(GetBuffer(srcFunction.patchedLabels.Length, ref dstFunction.labels, ref writePos));
                            }
                        }
                        else
                        {
                            string name = intermediate.GetName(srcFunction.identifier).ToString();
                            if (runtimeLibrary == null || !runtimeLibrary.FindFunction(name, out var externalFunction))
                            {
                                throw new Exception($"Failed to find external function '{name}' in runtime library");
                            }

                            bool CompareSignatures()
                            {
                                if (externalFunction.returnType != signature.returnType)
                                {
                                    return false;
                                }
                                var parameterTypes = externalFunction.ParameterTypes;
                                if (parameterTypes.Length != signature.parameters.Length)
                                {
                                    return false;
                                }
                                for (int i = 0; i < parameterTypes.Length; i++)
                                {
                                    if (parameterTypes[i] != signature.parameters[i])
                                    {
                                        return false;
                                    }
                                }
                                return true;
                            }
                            if (!CompareSignatures())
                            {
                                throw new Exception($"Signature differs between declarations for function '{intermediate.GetName(srcFunction)}'");
                            }

                            dstFunction.externalIndex = externalFunction.index;
                        }
                        dstFunction.stackSize = srcFunction.stackSize;
                    }

                    // Globals
                    globalData.AsSpan().CopyTo(GetBuffer(globalData.Length, ref assemblyData->globalData, ref writePos));
                    constantData.AsSpan().CopyTo(GetBuffer(constantData.Length, ref assemblyData->constantData, ref writePos));
                    globals.CopyTo(GetBuffer(globals.Count, ref assemblyData->globals, ref writePos));
                    initializers.CopyTo(GetBuffer(initializers.Count, ref assemblyData->initializers, ref writePos));

                    // Bytecode
                    for (int idx = 0; idx < intermediate.functions.Count; idx++)
                    {
                        IntermediateFunction srcFunction = intermediate.functions[idx];
                        if (!srcFunction.flags.IsExternal)
                        {
                            ref Function dstFunction = ref functions[idx];
                            var definition = srcFunction.GetDefinitionSafe();
                            if (definition.bytecode.Length > 0)
                            {
                                Span<byte> bytecode = GetBuffer(srcFunction.bytecodeLength, ref dstFunction.bytecode, ref writePos);
                                bytecodeWriter.AsSpan(srcFunction.bytecodeOffset, srcFunction.bytecodeLength).CopyTo(bytecode);
                            }
                        }
                    }

                    // Strings
                    stringDataEntries.CopyTo(GetBuffer(stringDataEntries.Count, ref assemblyData->stringDataEntries, ref writePos));
                    stringData.GetBytes().CopyTo(GetBuffer(stringData.Length, ref assemblyData->stringData, ref writePos));

                    if (intermediate.database.TryGetEntry("main", out var entry) && entry.value is IntermediateFunction function)
                    {
                        assemblyData->entrypoint = function.index;
                    }
                    else
                    {
                        assemblyData->entrypoint = FunctionIndex.Invalid;
                    }

                    *(uint*)(baseAddress + writePos) = Constants.footerConstant;
                    writePos += sizeof(uint);
                    if (writePos != bytes.Length)
                    {
                        throw new Exception("Failed to write data");
                    }
                }
                return new(bytes);
            }
        }
    }
}
