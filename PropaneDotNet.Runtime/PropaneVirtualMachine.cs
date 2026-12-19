using PropaneDotNet.Core;
using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PropaneDotNet.Runtime
{
    using Int8 = SByte;
    using Type = Core.Type;
    using UInt8 = Byte;

    public class PropaneVirtualMachineException(string? message) : PropaneException(message)
    {

    }

    public static class PropaneVirtualMachine
    {
        private unsafe ref struct VM
        {
            [StructLayout(LayoutKind.Sequential, Pack = 4)]
            private struct StackFrame(byte* sptr, byte* send, byte* iptr, Function* function)
            {
                public byte* sptr = sptr;
                public byte* send = send;
                public byte* iptr = iptr;
                public Function* function = function;
            }

            public VM(ReadOnlySpan<byte> assemblyDataBytes, PropaneRuntimeLibrary? runtimeLibrary, HostAllocator? allocator)
            {
                hostAllocator = allocator ?? HostAllocator.GetPlatformDefault();
                try
                {
                    // Validate assembly data
                    this.runtimeLibrary = runtimeLibrary!;

                    // Copy assembly data
                    assemblyMemory = hostAllocator.Allocate((nuint)assemblyDataBytes.Length);
                    assemblyDataBytes.CopyTo(assemblyMemory.AsSpan());
                    assemblyData = (AssemblyData*)assemblyMemory.address;
                    if (assemblyData->entrypoint == FunctionIndex.Invalid)
                    {
                        throw new PropaneVirtualMachineException("Assembly has no entry point");
                    }
                    ref Function entrypointFunction = ref assemblyData->functions[(int)assemblyData->entrypoint];
                    ref Signature entrypointSignature = ref assemblyData->signatures[(int)entrypointFunction.signature];
                    if (entrypointSignature.parameters.Length != 0 || entrypointSignature.returnType != TypeIndex.Int32)
                    {
                        throw new PropaneVirtualMachineException("Entry point has an invalid signature");
                    }
                    constantsData = assemblyData->constantData.GetPointer();

                    // Allocate stack
                    totalStackSize = 0x100000;
                    stackData = (byte*)NativeMemory.Alloc(totalStackSize);
                    if (stackData == null)
                    {
                        throw new PropaneVirtualMachineException("Failed to allocate stack memory");
                    }
                    NativeMemory.Fill(stackData, totalStackSize, 0xCD);
                    // Leave space for temporary variables
                    totalStackSize -= (nuint)sizeof(ulong) * 2;
                    byte* sptr = stackData;

                    // Move globals to begin of stack to allow modification
                    int globalDataSize = assemblyData->globalData.Length;
                    if (globalDataSize > 0)
                    {
                        if ((nuint)globalDataSize > totalStackSize)
                        {
                            throw new PropaneVirtualMachineException("Not enough memory available for global data");
                        }
                        assemblyData->globalData.AsSpan().CopyTo(new Span<byte>(stackData, globalDataSize));
                        sptr += globalDataSize;
                    }
                    globalsData = stackData;

                    // Initialize globals
                    foreach (var initializer in assemblyData->initializers.AsSpan())
                    {
                        ref Global destinationGlobal = ref assemblyData->globals[(int)initializer.global];
                        byte* dstTable = destinationGlobal.IsConstant ? constantsData : globalsData;
                        if (initializer.IsPointerInitializer)
                        {
                            ref Global targetGlobal = ref assemblyData->globals[(int)initializer.data.pointer.target];
                            byte* srcTable = targetGlobal.IsConstant ? constantsData : globalsData;
                            byte* addr = srcTable + targetGlobal.offset;
                            switch (initializer.flags & InitializerFlags.Modifier)
                            {
                                case InitializerFlags.ApplyOffset:
                                    addr += assemblyData->offsets[(int)initializer.data.pointer.modifier.offset].offset;
                                    break;
                                case InitializerFlags.ApplyIndex:
                                    nint underlyingTypeSize = (nint)assemblyData->types[(int)assemblyData->types[(int)targetGlobal.type].generatedTypeInfo.arrayInfo.underlyingType].size;
                                    addr += initializer.data.pointer.modifier.index * underlyingTypeSize;
                                    break;
                            }
                            Write<IntPtr>(dstTable + destinationGlobal.offset + initializer.offset) = (IntPtr)addr;
                        }
                        else if (initializer.IsSizeOfInitializer)
                        {
                            Write<nuint>(dstTable + destinationGlobal.offset + initializer.offset) = assemblyData->types[(int)initializer.data.sizeOf.type].size;
                        }
                    }

                    // Mark assembly memory protected
                    hostAllocator.Protect(assemblyMemory);

                    sf = new(sptr, sptr, null, null);
                    retvalSize = 0;
                    PushStackFrame(ref assemblyData->functions[(int)assemblyData->entrypoint], 0);

                    retvalType = TypeIndex.Void;

                    Result = Execute();
                }
                finally
                {
                    if (stackData != null) NativeMemory.Free(stackData);
                    if (assemblyMemory) hostAllocator.Free(assemblyMemory);
                }
            }


            // Host memory
            private readonly HostAllocator hostAllocator;
            private readonly HostMemory assemblyMemory;
            private readonly PropaneRuntimeLibrary runtimeLibrary;
            // Runtime addresses
            private readonly AssemblyData* assemblyData;
            private readonly byte* globalsData;
            private readonly byte* constantsData;
            private readonly byte* stackData;
            private readonly nuint totalStackSize;
            // Runtime data
            private StackFrame sf;
            private byte* ibeg;
            private byte* iend;
            private uint callstackDepth;
            private TypeIndex retvalType;
            private nuint retvalSize;
            private uint tmpi;
            // Result
            public int Result { get; private set; }


            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static T Read<T>(byte* addr) where T : unmanaged
            {
                return *(T*)addr;
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static ref T Write<T>(byte* addr) where T : unmanaged
            {
                return ref (*(T*)addr);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static T Read<T>(ref byte* addr) where T : unmanaged
            {
                T result = *(T*)addr;
                addr += sizeof(T);
                return result;
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static ref T Write<T>(ref byte* addr) where T : unmanaged
            {
                ref T result = ref (*(T*)addr);
                addr += sizeof(T);
                return ref result;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private T Read<T>() where T : unmanaged
            {
                T result = *(T*)sf.iptr;
                sf.iptr += sizeof(T);
                return result;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void Jump(uint branchLocation)
            {
                sf.iptr = ibeg + branchLocation;

                ClearReturnValue();
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private byte* Dereference(byte* addr)
            {
                return *(byte**)addr;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private byte* SetReturnValue(TypeIndex returnType)
            {
                retvalType = returnType;
                retvalSize = assemblyData->types[(int)returnType].size;
                nuint currentStackSize = (nuint)(sf.send - stackData);
                nuint newStackSize = currentStackSize + retvalSize;
                if (newStackSize > totalStackSize)
                {
                    throw new PropaneVirtualMachineException("Stack overflow");
                }
                return sf.send;
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void ClearReturnValue()
            {
                retvalType = TypeIndex.Void;
                retvalSize = 0;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void ConvertPointerToSizeType(ref TypeIndex typeIndex)
            {
                if (typeIndex >= TypeIndex.VoidPointer && (assemblyData->types[(int)typeIndex].flags & (TypeFlags.IsPointerType | TypeFlags.IsSignatureType)) != 0)
                {
                    typeIndex = BaseTypes.sizeType;
                }
            }


            public int Execute()
            {
                while (true)
                {
                    while (sf.iptr < iend)
                    {
                        OpCode op = Read<OpCode>();
                        switch (op)
                        {
                            case OpCode.Noop: break;

                            case OpCode.Set:
                            {
                                byte* lhs = ReadArgument(out TypeIndex destinationType);
                                byte* rhs = ReadArgument(out TypeIndex operandType);
                                Set(lhs, destinationType, rhs, operandType);
                            }
                            break;

                            case OpCode.Conv:
                            {
                                byte* lhs = ReadArgument(out TypeIndex destinationType);
                                byte* rhs = ReadArgument(out TypeIndex operandType);
                                Conv(lhs, destinationType, rhs, operandType);
                            }
                            break;

                            case OpCode.Not: Not(); break;
                            case OpCode.Neg: Neg(); break;
                            case OpCode.Mul: Mul(); break;
                            case OpCode.Div: Div(); break;
                            case OpCode.Mod: Mod(); break;
                            case OpCode.Add: Add(); break;
                            case OpCode.Sub: Sub(); break;
                            case OpCode.Lsh: Lsh(); break;
                            case OpCode.Rsh: Rsh(); break;
                            case OpCode.And: And(); break;
                            case OpCode.Xor: Xor(); break;
                            case OpCode.Or: Or(); break;

                            case OpCode.Padd: Padd(); break;
                            case OpCode.Psub: Psub(); break;
                            case OpCode.Pdif: Pdif(); break;

                            case OpCode.Ceq: { bool b = Ceq(); Write<int>(SetReturnValue(TypeIndex.Int32)) = b ? 1 : 0; break; }
                            case OpCode.Cne: { bool b = Cne(); Write<int>(SetReturnValue(TypeIndex.Int32)) = b ? 1 : 0; break; }
                            case OpCode.Cgt: { bool b = Cgt(); Write<int>(SetReturnValue(TypeIndex.Int32)) = b ? 1 : 0; break; }
                            case OpCode.Cge: { bool b = Cge(); Write<int>(SetReturnValue(TypeIndex.Int32)) = b ? 1 : 0; break; }
                            case OpCode.Clt: { bool b = Clt(); Write<int>(SetReturnValue(TypeIndex.Int32)) = b ? 1 : 0; break; }
                            case OpCode.Cle: { bool b = Cle(); Write<int>(SetReturnValue(TypeIndex.Int32)) = b ? 1 : 0; break; }
                            case OpCode.Cze: { bool b = Cze(); Write<int>(SetReturnValue(TypeIndex.Int32)) = b ? 1 : 0; break; }
                            case OpCode.Cnz: { bool b = Cnz(); Write<int>(SetReturnValue(TypeIndex.Int32)) = b ? 1 : 0; break; }

                            case OpCode.Br:
                            {
                                LabelIndex label = Read<LabelIndex>();

                                Jump(sf.function->labels[(int)label]);
                            }
                            break;

                            case OpCode.Beq: { LabelIndex label = Read<LabelIndex>(); if (Ceq()) { Jump(sf.function->labels[(int)label]); } break; }
                            case OpCode.Bne: { LabelIndex label = Read<LabelIndex>(); if (Cne()) { Jump(sf.function->labels[(int)label]); } break; }
                            case OpCode.Bgt: { LabelIndex label = Read<LabelIndex>(); if (Cgt()) { Jump(sf.function->labels[(int)label]); } break; }
                            case OpCode.Bge: { LabelIndex label = Read<LabelIndex>(); if (Cge()) { Jump(sf.function->labels[(int)label]); } break; }
                            case OpCode.Blt: { LabelIndex label = Read<LabelIndex>(); if (Clt()) { Jump(sf.function->labels[(int)label]); } break; }
                            case OpCode.Ble: { LabelIndex label = Read<LabelIndex>(); if (Cle()) { Jump(sf.function->labels[(int)label]); } break; }
                            case OpCode.Bze: { LabelIndex label = Read<LabelIndex>(); if (Cze()) { Jump(sf.function->labels[(int)label]); } break; }
                            case OpCode.Bnz: { LabelIndex label = Read<LabelIndex>(); if (Cnz()) { Jump(sf.function->labels[(int)label]); } break; }

                            case OpCode.Sw:
                            {
                                byte* arg = ReadArgument(out TypeIndex argumentType);

                                uint idx = 0;
                                switch (argumentType)
                                {
                                    case TypeIndex.Int8: idx = (uint)Read<sbyte>(arg); break;
                                    case TypeIndex.UInt8: idx = (uint)Read<byte>(arg); break;
                                    case TypeIndex.Int16: idx = (uint)Read<short>(arg); break;
                                    case TypeIndex.UInt16: idx = (uint)Read<ushort>(arg); break;
                                    case TypeIndex.Int32: idx = (uint)Read<int>(arg); break;
                                    case TypeIndex.UInt32: idx = (uint)Read<uint>(arg); break;
                                    case TypeIndex.Int64: idx = (uint)Read<long>(arg); break;
                                    case TypeIndex.UInt64: idx = (uint)Read<ulong>(arg); break;
                                }

                                uint labelCount = PackedInteger.ReadUnsigned(ref sf.iptr);
                                if (idx < labelCount)
                                {
                                    LabelIndex* labels = (LabelIndex*)sf.iptr;
                                    Jump(sf.function->labels[(int)labels[idx]]);
                                }
                                else
                                {
                                    sf.iptr += sizeof(LabelIndex) * labelCount;
                                }
                            }
                            break;

                            case OpCode.Call:
                            {
                                FunctionIndex functionIndex = Read<FunctionIndex>();
                                if ((int)functionIndex >= assemblyData->functions.Length)
                                {
                                    throw new PropaneVirtualMachineException("Attempted to invoke an invalid function");
                                }
                                byte argumentCount = Read<byte>();
                                ref Function function = ref assemblyData->functions[(int)functionIndex];
                                PushStackFrame(ref function, argumentCount);
                            }
                            break;

                            case OpCode.Callv:
                            {
                                byte* lhs = ReadArgument(out _);
                                IntPtr value = Read<IntPtr>(lhs);
                                if (value == 0)
                                {
                                    throw new PropaneVirtualMachineException("Attempted to invoke a null function pointer");
                                }
                                FunctionIndex functionIndex = assemblyData->DecodeFunctionAddress(value);
                                if ((uint)functionIndex >= assemblyData->functions.Length)
                                {
                                    throw new PropaneVirtualMachineException("Attempted to invoke an invalid function pointer");
                                }
                                byte argumentCount = Read<byte>();
                                ref Function function = ref assemblyData->functions[(int)functionIndex];
                                PushStackFrame(ref function, argumentCount);
                            }
                            break;


                            case OpCode.Ret:
                            {
                                if (PopStackFrame())
                                {
                                    return Exit();
                                }
                            }
                            break;
                            case OpCode.Retv:
                            {
                                TypeIndex returnType = assemblyData->signatures[(int)sf.function->signature].returnType;

                                // Read return value
                                byte* retval = ReadArgument(out TypeIndex argumentType);

                                bool exit = PopStackFrame();

                                // Write return value
                                byte* rptr = SetReturnValue(returnType);
                                Set(rptr, returnType, retval, argumentType);

                                if (exit)
                                {
                                    return Exit();
                                }
                            }
                            break;

                            case OpCode.Dump:
                                Dump();
                                break;

                            default: throw new PropaneVirtualMachineException($"Malformed opcode: {op}");
                        }
                    }

                    // End of function
                    if (PopStackFrame())
                    {
                        return Exit();
                    }
                }
            }
            private int Exit()
            {
                nuint globalDataSize = (nuint)assemblyData->globalData.Length;
                nuint remainingStackSize = (nuint)(sf.sptr - stackData);
                if (remainingStackSize != globalDataSize)
                {
                    throw new PropaneVirtualMachineException("Invalid stack size");
                }
                if (callstackDepth != 0)
                {
                    throw new PropaneVirtualMachineException("Invalid callstack depth");
                }
                if (retvalType != TypeIndex.Int32 || retvalSize != sizeof(int))
                {
                    throw new PropaneVirtualMachineException("Missing return code");
                }
                return Read<int>(stackData + globalDataSize);
            }

            private void PushStackFrame(ref Function callingFunction, byte argumentCount)
            {
                nuint currentStackSize = (nuint)(sf.send - stackData);

                ref Signature callSignature = ref assemblyData->signatures[(int)callingFunction.signature];
                nuint returnTypeSize = assemblyData->types[(int)callSignature.returnType].size;

                // Create space for the return value
                if (returnTypeSize > retvalSize)
                {
                    retvalSize = returnTypeSize;
                }

                byte* sfPtr = sf.send + retvalSize;
                if ((callingFunction.flags & TypeFlags.IsExternal) == TypeFlags.None)
                {
                    nuint newStackSize = currentStackSize + retvalSize + (nuint)sizeof(StackFrame) + callingFunction.stackSize;
                    if (newStackSize > totalStackSize)
                    {
                        throw new PropaneVirtualMachineException("Stack overflow");
                    }

                    // Note that temporary variables will live inside the stackframe area during parameter assignment
                    byte* nextSptr = sfPtr + sizeof(StackFrame);
                    byte* nextSend = nextSptr + callingFunction.stackSize;

                    // Push parameters
                    if (callSignature.parameters.Length != argumentCount)
                    {
                        throw new PropaneVirtualMachineException("Invalid argument count");
                    }
                    if (callSignature.parameters.Length > 0)
                    {
                        for (int i = 0; i < argumentCount; i++)
                        {
                            byte* arg = ReadArgument(out TypeIndex argumentType);
                            ref Variable param = ref callSignature.parameters[i];
                            Set(nextSptr + param.offset, param.type, arg, argumentType);
                        }
                    }

                    // Store stack frame
                    Write<StackFrame>(sfPtr) = sf;

                    // Set ranges and move stack pointer
                    fixed (Function* functionPtr = &callingFunction)
                    {
                        byte* iptr = callingFunction.bytecode.GetPointer();
                        sf = new(nextSptr, nextSend, iptr, functionPtr);
                        ibeg = iptr;
                        iend = ibeg + callingFunction.bytecode.Length;
                    }

                    ClearReturnValue();

                    callstackDepth++;
                }
                else
                {
                    ExternalFunctionBinding binding = runtimeLibrary.GetBinding(callingFunction.externalIndex);

                    nuint newStackSize = currentStackSize + retvalSize + callSignature.parameterSize;
                    if (newStackSize > totalStackSize)
                    {
                        throw new PropaneVirtualMachineException("Stack overflow");
                    }

                    // Leave room for temporary stackvars
                    byte* nextSptr = sfPtr + sizeof(ulong) * 2;

                    // Push parameters
                    if (callSignature.parameters.Length != argumentCount)
                    {
                        throw new PropaneVirtualMachineException("Invalid argument count");
                    }
                    if (callSignature.parameters.Length > 0)
                    {
                        for (int i = 0; i < argumentCount; i++)
                        {
                            ref Variable param = ref callSignature.parameters[i];
                            byte* arg = ReadArgument(out TypeIndex argumentType);
                            Set(nextSptr + param.offset, param.type, arg, argumentType);
                        }
                    }

                    binding((IntPtr)sf.send, (IntPtr)nextSptr);

                    SetReturnValue(callSignature.returnType);
                }
            }
            private bool PopStackFrame()
            {
                if (callstackDepth == 0)
                {
                    throw new PropaneVirtualMachineException("Stack frame pop overflow");
                }
                callstackDepth--;

                // Restore stack frame
                sf = Read<StackFrame>(sf.sptr - sizeof(StackFrame));

                // End of program
                if (sf.function == null)
                {
                    return true;
                }

                ClearReturnValue();

                // Restore instruction ranges
                ibeg = sf.function->bytecode.GetPointer();
                iend = ibeg + sf.function->bytecode.Length;

                return false;
            }


            private byte* ReadArgument(out TypeIndex argumentType)
            {
                byte* resultAddr = null;
                argumentType = TypeIndex.Invalid;

                Header header = Read<Header>();
                if (header.Type == ArgumentType.Constant)
                {
                    ConstantType constantType = header.GetConstantType(out argumentType);
                    if ((header.InlineFlags & ArgumentInlineFlags.Zero) != ArgumentInlineFlags.None)
                    {
                        resultAddr = GetTemporaryStackvar();
                        Write<ulong>(resultAddr) = 0;
                    }
                    else if ((header.InlineFlags & ArgumentInlineFlags.Packed) != ArgumentInlineFlags.None)
                    {
                        resultAddr = GetTemporaryStackvar();
                        switch (constantType)
                        {
                            case ConstantType.Int16:
                                Write<Int16>(resultAddr) = (Int16)PackedInteger.ReadSigned(ref sf.iptr);
                                break;
                            case ConstantType.UInt16:
                                Write<UInt16>(resultAddr) = (UInt16)PackedInteger.ReadUnsigned(ref sf.iptr);
                                break;

                            case ConstantType.Int32:
                                Write<int>(resultAddr) = PackedInteger.ReadSigned(ref sf.iptr);
                                break;
                            case ConstantType.UInt32:
                                Write<uint>(resultAddr) = PackedInteger.ReadUnsigned(ref sf.iptr);
                                break;

                            case ConstantType.Int64:
                                Write<long>(resultAddr) = PackedInteger.ReadSigned(ref sf.iptr);
                                break;
                            case ConstantType.UInt64:
                                Write<ulong>(resultAddr) = PackedInteger.ReadUnsigned(ref sf.iptr);
                                break;

                            case ConstantType.Float:
                                Write<float>(resultAddr) = PackedInteger.ReadSigned(ref sf.iptr);
                                break;
                            case ConstantType.Double:
                                Write<double>(resultAddr) = PackedInteger.ReadSigned(ref sf.iptr);
                                break;

                            case ConstantType.Pointer:
                                Write<nuint>(resultAddr) = PackedInteger.ReadUnsigned(ref sf.iptr);
                                break;

                            case ConstantType.TypeSize:
                                resultAddr = GetTemporaryStackvar();
                                Write<nuint>(resultAddr) = assemblyData->types[(int)PackedInteger.ReadUnsigned(ref sf.iptr)].size;
                                argumentType = BaseTypes.sizeType;
                                break;
                        }
                    }
                    else
                    {
                        resultAddr = sf.iptr;
                        sf.iptr += assemblyData->types[(int)argumentType].size;
                    }
                    return resultAddr;
                }
                else
                {
                    uint index;
                    if ((header.InlineFlags & ArgumentInlineFlags.Zero) != ArgumentInlineFlags.None)
                    {
                        index = Constants.IndexMax;
                    }
                    else
                    {
                        index = PackedInteger.ReadUnsigned(ref sf.iptr);
                    }

                    switch (header.Type)
                    {
                        case ArgumentType.Stackvar:
                        {
                            if (index == Constants.IndexMax)
                            {
                                resultAddr = sf.send;
                                argumentType = retvalType;
                            }
                            else
                            {
                                ref Variable stackvar = ref sf.function->stack[(int)index];
                                resultAddr = sf.sptr + stackvar.offset;
                                argumentType = stackvar.type;
                            }
                        }
                        break;

                        case ArgumentType.Parameter:
                        {
                            ref Variable stackvar = ref assemblyData->signatures[(int)sf.function->signature].parameters[(int)index];
                            resultAddr = sf.sptr + stackvar.offset;
                            argumentType = stackvar.type;
                        }
                        break;

                        case ArgumentType.Global:
                        {
                            GlobalIndex globalIndex = (GlobalIndex)index;
                            ref Global global = ref assemblyData->globals[(int)globalIndex];
                            resultAddr = (global.IsConstant ? constantsData : globalsData) + global.offset;
                            argumentType = global.type;
                        }
                        break;
                    }

                    switch (header.Modifier)
                    {
                        case ArgumentModifier.None:
                            break;

                        case ArgumentModifier.DirectField:
                        {
                            OffsetIndex offsetIndex = (OffsetIndex)PackedInteger.ReadUnsigned(ref sf.iptr);

                            ref Offset offset = ref assemblyData->offsets[(int)offsetIndex];
                            resultAddr += offset.offset;
                            argumentType = offset.fieldType;
                        }
                        break;

                        case ArgumentModifier.IndirectField:
                        {
                            OffsetIndex offsetIndex = (OffsetIndex)PackedInteger.ReadUnsigned(ref sf.iptr);

                            ref Offset offset = ref assemblyData->offsets[(int)offsetIndex];
                            resultAddr = Dereference(resultAddr) + offset.offset;
                            argumentType = offset.fieldType;
                        }
                        break;

                        case ArgumentModifier.Index:
                        {
                            nint offset = Read<nint>();

                            ref Type currentType = ref assemblyData->types[(int)argumentType];
                            TypeFlagsMask flags = currentType.flags;
                            if (flags.IsPointerType)
                            {
                                resultAddr = Dereference(resultAddr) + (nint)assemblyData->types[(int)currentType.generatedTypeInfo.pointerInfo.underlyingType].size * offset;
                                argumentType = currentType.generatedTypeInfo.pointerInfo.underlyingType;
                            }
                            else if (flags.IsArrayType)
                            {
                                ref Type underlyingType = ref assemblyData->types[(int)currentType.generatedTypeInfo.arrayInfo.underlyingType];
                                resultAddr = resultAddr + (nint)underlyingType.size * offset;
                                argumentType = currentType.generatedTypeInfo.arrayInfo.underlyingType;
                            }
                        }
                        break;
                    }

                    switch (header.Prefix)
                    {
                        case ArgumentPrefix.None:
                            break;

                        case ArgumentPrefix.Dereference:
                        {
                            ref Type currentType = ref assemblyData->types[(int)argumentType];
                            resultAddr = Dereference(resultAddr);
                            argumentType = currentType.generatedTypeInfo.pointerInfo.underlyingType;
                        }
                        break;

                        case ArgumentPrefix.AddressOf:
                        {
                            byte* addr = resultAddr;
                            resultAddr = GetTemporaryStackvar();
                            Write<nuint>(resultAddr) = (nuint)addr;
                            argumentType = assemblyData->types[(int)argumentType].pointerType;
                        }
                        break;

                        case ArgumentPrefix.SizeOf:
                        {
                            resultAddr = GetTemporaryStackvar();
                            Write<nuint>(resultAddr) = assemblyData->types[(int)argumentType].size;
                            argumentType = BaseTypes.sizeType;
                        }
                        break;
                    }
                    return resultAddr;
                }
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private byte* GetTemporaryStackvar()
            {
                byte* result = (sf.send + retvalSize) + sizeof(ulong) * tmpi;
                tmpi ^= 1;
                return result;
            }

            private void Set(byte* lhs, TypeIndex destinationType, byte* rhs, TypeIndex operandType)
            {
                ConvertPointerToSizeType(ref destinationType);
                ConvertPointerToSizeType(ref operandType);

                if (BaseTypes.IsArithmetic(destinationType))
                {
                    switch (((int)destinationType << 4) | ((int)operandType))
                    {
                        case 0: Write<Int8>(lhs) = Read<Int8>(rhs); break;
                        case 17: Write<UInt8>(lhs) = Read<UInt8>(rhs); break;
                        case 32: Write<Int16>(lhs) = Read<Int8>(rhs); break;
                        case 33: Write<Int16>(lhs) = Read<UInt8>(rhs); break;
                        case 34: Write<Int16>(lhs) = Read<Int16>(rhs); break;
                        case 49: Write<UInt16>(lhs) = Read<UInt8>(rhs); break;
                        case 51: Write<UInt16>(lhs) = Read<UInt16>(rhs); break;
                        case 64: Write<Int32>(lhs) = Read<Int8>(rhs); break;
                        case 65: Write<Int32>(lhs) = Read<UInt8>(rhs); break;
                        case 66: Write<Int32>(lhs) = Read<Int16>(rhs); break;
                        case 67: Write<Int32>(lhs) = Read<UInt16>(rhs); break;
                        case 68: Write<Int32>(lhs) = Read<Int32>(rhs); break;
                        case 81: Write<UInt32>(lhs) = Read<UInt8>(rhs); break;
                        case 83: Write<UInt32>(lhs) = Read<UInt16>(rhs); break;
                        case 85: Write<UInt32>(lhs) = Read<UInt32>(rhs); break;
                        case 96: Write<Int64>(lhs) = Read<Int8>(rhs); break;
                        case 97: Write<Int64>(lhs) = Read<UInt8>(rhs); break;
                        case 98: Write<Int64>(lhs) = Read<Int16>(rhs); break;
                        case 99: Write<Int64>(lhs) = Read<UInt16>(rhs); break;
                        case 100: Write<Int64>(lhs) = Read<Int32>(rhs); break;
                        case 101: Write<Int64>(lhs) = Read<UInt32>(rhs); break;
                        case 102: Write<Int64>(lhs) = Read<Int64>(rhs); break;
                        case 113: Write<UInt64>(lhs) = Read<UInt8>(rhs); break;
                        case 115: Write<UInt64>(lhs) = Read<UInt16>(rhs); break;
                        case 117: Write<UInt64>(lhs) = Read<UInt32>(rhs); break;
                        case 119: Write<UInt64>(lhs) = Read<UInt64>(rhs); break;
                        case 128: Write<Single>(lhs) = Read<Int8>(rhs); break;
                        case 129: Write<Single>(lhs) = Read<UInt8>(rhs); break;
                        case 130: Write<Single>(lhs) = Read<Int16>(rhs); break;
                        case 131: Write<Single>(lhs) = Read<UInt16>(rhs); break;
                        case 132: Write<Single>(lhs) = Read<Int32>(rhs); break;
                        case 133: Write<Single>(lhs) = Read<UInt32>(rhs); break;
                        case 134: Write<Single>(lhs) = Read<Int64>(rhs); break;
                        case 135: Write<Single>(lhs) = Read<UInt64>(rhs); break;
                        case 136: Write<Single>(lhs) = Read<Single>(rhs); break;
                        case 144: Write<Double>(lhs) = Read<Int8>(rhs); break;
                        case 145: Write<Double>(lhs) = Read<UInt8>(rhs); break;
                        case 146: Write<Double>(lhs) = Read<Int16>(rhs); break;
                        case 147: Write<Double>(lhs) = Read<UInt16>(rhs); break;
                        case 148: Write<Double>(lhs) = Read<Int32>(rhs); break;
                        case 149: Write<Double>(lhs) = Read<UInt32>(rhs); break;
                        case 150: Write<Double>(lhs) = Read<Int64>(rhs); break;
                        case 151: Write<Double>(lhs) = Read<UInt64>(rhs); break;
                        case 152: Write<Double>(lhs) = Read<Single>(rhs); break;
                        case 153: Write<Double>(lhs) = Read<Double>(rhs); break;
                    }
                }
                else
                {
                    nuint size = assemblyData->types[(int)destinationType].size;
                    Buffer.MemoryCopy(rhs, lhs, size, size);
                }
            }
            private void Conv(byte* lhs, TypeIndex destinationType, byte* rhs, TypeIndex operandType)
            {
                ConvertPointerToSizeType(ref destinationType);
                ConvertPointerToSizeType(ref operandType);

                if (BaseTypes.IsArithmetic(destinationType))
                {
                    switch (((int)destinationType << 4) | ((int)operandType))
                    {
                        case 0: Write<Int8>(lhs) = (Int8)Read<Int8>(rhs); break;
                        case 1: Write<Int8>(lhs) = (Int8)Read<UInt8>(rhs); break;
                        case 2: Write<Int8>(lhs) = (Int8)Read<Int16>(rhs); break;
                        case 3: Write<Int8>(lhs) = (Int8)Read<UInt16>(rhs); break;
                        case 4: Write<Int8>(lhs) = (Int8)Read<Int32>(rhs); break;
                        case 5: Write<Int8>(lhs) = (Int8)Read<UInt32>(rhs); break;
                        case 6: Write<Int8>(lhs) = (Int8)Read<Int64>(rhs); break;
                        case 7: Write<Int8>(lhs) = (Int8)Read<UInt64>(rhs); break;
                        case 8: Write<Int8>(lhs) = Single.ConvertToIntegerNative<Int8>(Read<Single>(rhs)); break;
                        case 9: Write<Int8>(lhs) = Double.ConvertToIntegerNative<Int8>(Read<Double>(rhs)); break;
                        case 16: Write<UInt8>(lhs) = (UInt8)Read<Int8>(rhs); break;
                        case 17: Write<UInt8>(lhs) = (UInt8)Read<UInt8>(rhs); break;
                        case 18: Write<UInt8>(lhs) = (UInt8)Read<Int16>(rhs); break;
                        case 19: Write<UInt8>(lhs) = (UInt8)Read<UInt16>(rhs); break;
                        case 20: Write<UInt8>(lhs) = (UInt8)Read<Int32>(rhs); break;
                        case 21: Write<UInt8>(lhs) = (UInt8)Read<UInt32>(rhs); break;
                        case 22: Write<UInt8>(lhs) = (UInt8)Read<Int64>(rhs); break;
                        case 23: Write<UInt8>(lhs) = (UInt8)Read<UInt64>(rhs); break;
                        case 24: Write<UInt8>(lhs) = Single.ConvertToIntegerNative<UInt8>(Read<Single>(rhs)); break;
                        case 25: Write<UInt8>(lhs) = Double.ConvertToIntegerNative<UInt8>(Read<Double>(rhs)); break;
                        case 32: Write<Int16>(lhs) = (Int16)Read<Int8>(rhs); break;
                        case 33: Write<Int16>(lhs) = (Int16)Read<UInt8>(rhs); break;
                        case 34: Write<Int16>(lhs) = (Int16)Read<Int16>(rhs); break;
                        case 35: Write<Int16>(lhs) = (Int16)Read<UInt16>(rhs); break;
                        case 36: Write<Int16>(lhs) = (Int16)Read<Int32>(rhs); break;
                        case 37: Write<Int16>(lhs) = (Int16)Read<UInt32>(rhs); break;
                        case 38: Write<Int16>(lhs) = (Int16)Read<Int64>(rhs); break;
                        case 39: Write<Int16>(lhs) = (Int16)Read<UInt64>(rhs); break;
                        case 40: Write<Int16>(lhs) = Single.ConvertToIntegerNative<Int16>(Read<Single>(rhs)); break;
                        case 41: Write<Int16>(lhs) = Double.ConvertToIntegerNative<Int16>(Read<Double>(rhs)); break;
                        case 48: Write<UInt16>(lhs) = (UInt16)Read<Int8>(rhs); break;
                        case 49: Write<UInt16>(lhs) = (UInt16)Read<UInt8>(rhs); break;
                        case 50: Write<UInt16>(lhs) = (UInt16)Read<Int16>(rhs); break;
                        case 51: Write<UInt16>(lhs) = (UInt16)Read<UInt16>(rhs); break;
                        case 52: Write<UInt16>(lhs) = (UInt16)Read<Int32>(rhs); break;
                        case 53: Write<UInt16>(lhs) = (UInt16)Read<UInt32>(rhs); break;
                        case 54: Write<UInt16>(lhs) = (UInt16)Read<Int64>(rhs); break;
                        case 55: Write<UInt16>(lhs) = (UInt16)Read<UInt64>(rhs); break;
                        case 56: Write<UInt16>(lhs) = Single.ConvertToIntegerNative<UInt16>(Read<Single>(rhs)); break;
                        case 57: Write<UInt16>(lhs) = Double.ConvertToIntegerNative<UInt16>(Read<Double>(rhs)); break;
                        case 64: Write<Int32>(lhs) = (Int32)Read<Int8>(rhs); break;
                        case 65: Write<Int32>(lhs) = (Int32)Read<UInt8>(rhs); break;
                        case 66: Write<Int32>(lhs) = (Int32)Read<Int16>(rhs); break;
                        case 67: Write<Int32>(lhs) = (Int32)Read<UInt16>(rhs); break;
                        case 68: Write<Int32>(lhs) = (Int32)Read<Int32>(rhs); break;
                        case 69: Write<Int32>(lhs) = (Int32)Read<UInt32>(rhs); break;
                        case 70: Write<Int32>(lhs) = (Int32)Read<Int64>(rhs); break;
                        case 71: Write<Int32>(lhs) = (Int32)Read<UInt64>(rhs); break;
                        case 72: Write<Int32>(lhs) = Single.ConvertToIntegerNative<Int32>(Read<Single>(rhs)); break;
                        case 73: Write<Int32>(lhs) = Double.ConvertToIntegerNative<Int32>(Read<Double>(rhs)); break;
                        case 80: Write<UInt32>(lhs) = (UInt32)Read<Int8>(rhs); break;
                        case 81: Write<UInt32>(lhs) = (UInt32)Read<UInt8>(rhs); break;
                        case 82: Write<UInt32>(lhs) = (UInt32)Read<Int16>(rhs); break;
                        case 83: Write<UInt32>(lhs) = (UInt32)Read<UInt16>(rhs); break;
                        case 84: Write<UInt32>(lhs) = (UInt32)Read<Int32>(rhs); break;
                        case 85: Write<UInt32>(lhs) = (UInt32)Read<UInt32>(rhs); break;
                        case 86: Write<UInt32>(lhs) = (UInt32)Read<Int64>(rhs); break;
                        case 87: Write<UInt32>(lhs) = (UInt32)Read<UInt64>(rhs); break;
                        case 88: Write<UInt32>(lhs) = Single.ConvertToIntegerNative<UInt32>(Read<Single>(rhs)); break;
                        case 89: Write<UInt32>(lhs) = Double.ConvertToIntegerNative<UInt32>(Read<Double>(rhs)); break;
                        case 96: Write<Int64>(lhs) = (Int64)Read<Int8>(rhs); break;
                        case 97: Write<Int64>(lhs) = (Int64)Read<UInt8>(rhs); break;
                        case 98: Write<Int64>(lhs) = (Int64)Read<Int16>(rhs); break;
                        case 99: Write<Int64>(lhs) = (Int64)Read<UInt16>(rhs); break;
                        case 100: Write<Int64>(lhs) = (Int64)Read<Int32>(rhs); break;
                        case 101: Write<Int64>(lhs) = (Int64)Read<UInt32>(rhs); break;
                        case 102: Write<Int64>(lhs) = (Int64)Read<Int64>(rhs); break;
                        case 103: Write<Int64>(lhs) = (Int64)Read<UInt64>(rhs); break;
                        case 104: Write<Int64>(lhs) = Single.ConvertToIntegerNative<Int64>(Read<Single>(rhs)); break;
                        case 105: Write<Int64>(lhs) = Double.ConvertToIntegerNative<Int64>(Read<Double>(rhs)); break;
                        case 112: Write<UInt64>(lhs) = (UInt64)Read<Int8>(rhs); break;
                        case 113: Write<UInt64>(lhs) = (UInt64)Read<UInt8>(rhs); break;
                        case 114: Write<UInt64>(lhs) = (UInt64)Read<Int16>(rhs); break;
                        case 115: Write<UInt64>(lhs) = (UInt64)Read<UInt16>(rhs); break;
                        case 116: Write<UInt64>(lhs) = (UInt64)Read<Int32>(rhs); break;
                        case 117: Write<UInt64>(lhs) = (UInt64)Read<UInt32>(rhs); break;
                        case 118: Write<UInt64>(lhs) = (UInt64)Read<Int64>(rhs); break;
                        case 119: Write<UInt64>(lhs) = (UInt64)Read<UInt64>(rhs); break;
                        case 120: Write<UInt64>(lhs) = Single.ConvertToIntegerNative<UInt64>(Read<Single>(rhs)); break;
                        case 121: Write<UInt64>(lhs) = Double.ConvertToIntegerNative<UInt64>(Read<Double>(rhs)); break;
                        case 128: Write<Single>(lhs) = (Single)Read<Int8>(rhs); break;
                        case 129: Write<Single>(lhs) = (Single)Read<UInt8>(rhs); break;
                        case 130: Write<Single>(lhs) = (Single)Read<Int16>(rhs); break;
                        case 131: Write<Single>(lhs) = (Single)Read<UInt16>(rhs); break;
                        case 132: Write<Single>(lhs) = (Single)Read<Int32>(rhs); break;
                        case 133: Write<Single>(lhs) = (Single)Read<UInt32>(rhs); break;
                        case 134: Write<Single>(lhs) = (Single)Read<Int64>(rhs); break;
                        case 135: Write<Single>(lhs) = (Single)Read<UInt64>(rhs); break;
                        case 136: Write<Single>(lhs) = (Single)Read<Single>(rhs); break;
                        case 137: Write<Single>(lhs) = (Single)Read<Double>(rhs); break;
                        case 144: Write<Double>(lhs) = (Double)Read<Int8>(rhs); break;
                        case 145: Write<Double>(lhs) = (Double)Read<UInt8>(rhs); break;
                        case 146: Write<Double>(lhs) = (Double)Read<Int16>(rhs); break;
                        case 147: Write<Double>(lhs) = (Double)Read<UInt16>(rhs); break;
                        case 148: Write<Double>(lhs) = (Double)Read<Int32>(rhs); break;
                        case 149: Write<Double>(lhs) = (Double)Read<UInt32>(rhs); break;
                        case 150: Write<Double>(lhs) = (Double)Read<Int64>(rhs); break;
                        case 151: Write<Double>(lhs) = (Double)Read<UInt64>(rhs); break;
                        case 152: Write<Double>(lhs) = (Double)Read<Single>(rhs); break;
                        case 153: Write<Double>(lhs) = (Double)Read<Double>(rhs); break;
                    }
                }
            }

            private void Not()
            {
                byte* lhs = ReadArgument(out TypeIndex argumentType);

                switch ((int)argumentType)
                {
                    case 0: Write<Int8>(lhs) = (Int8)~Read<Int8>(lhs); return;
                    case 1: Write<UInt8>(lhs) = (UInt8)~Read<UInt8>(lhs); return;
                    case 2: Write<Int16>(lhs) = (Int16)~Read<Int16>(lhs); return;
                    case 3: Write<UInt16>(lhs) = (UInt16)~Read<UInt16>(lhs); return;
                    case 4: Write<Int32>(lhs) = ~Read<Int32>(lhs); return;
                    case 5: Write<UInt32>(lhs) = ~Read<UInt32>(lhs); return;
                    case 6: Write<Int64>(lhs) = ~Read<Int64>(lhs); return;
                    case 7: Write<UInt64>(lhs) = ~Read<UInt64>(lhs); return;
                }
            }
            private void Neg()
            {
                byte* lhs = ReadArgument(out TypeIndex argumentType);

                switch ((int)argumentType)
                {
                    case 0: Write<Int8>(lhs) = (Int8)(-Read<Int8>(lhs)); return;
                    case 2: Write<Int16>(lhs) = (Int16)(-Read<Int16>(lhs)); return;
                    case 4: Write<Int32>(lhs) = -Read<Int32>(lhs); return;
                    case 6: Write<Int64>(lhs) = -Read<Int64>(lhs); return;
                    case 8: Write<Single>(lhs) = -Read<Single>(lhs); return;
                    case 9: Write<Double>(lhs) = -Read<Double>(lhs); return;
                }
            }
            private void Mul()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: Write<Int8>(lhs) *= (Int8)Read<Int8>(rhs); break;
                    case 17: Write<UInt8>(lhs) *= (UInt8)Read<UInt8>(rhs); break;
                    case 32: Write<Int16>(lhs) *= (Int16)Read<Int8>(rhs); break;
                    case 33: Write<Int16>(lhs) *= (Int16)Read<UInt8>(rhs); break;
                    case 34: Write<Int16>(lhs) *= (Int16)Read<Int16>(rhs); break;
                    case 49: Write<UInt16>(lhs) *= (UInt16)Read<UInt8>(rhs); break;
                    case 51: Write<UInt16>(lhs) *= (UInt16)Read<UInt16>(rhs); break;
                    case 64: Write<Int32>(lhs) *= (Int32)Read<Int8>(rhs); break;
                    case 65: Write<Int32>(lhs) *= (Int32)Read<UInt8>(rhs); break;
                    case 66: Write<Int32>(lhs) *= (Int32)Read<Int16>(rhs); break;
                    case 67: Write<Int32>(lhs) *= (Int32)Read<UInt16>(rhs); break;
                    case 68: Write<Int32>(lhs) *= (Int32)Read<Int32>(rhs); break;
                    case 81: Write<UInt32>(lhs) *= (UInt32)Read<UInt8>(rhs); break;
                    case 83: Write<UInt32>(lhs) *= (UInt32)Read<UInt16>(rhs); break;
                    case 85: Write<UInt32>(lhs) *= (UInt32)Read<UInt32>(rhs); break;
                    case 96: Write<Int64>(lhs) *= (Int64)Read<Int8>(rhs); break;
                    case 97: Write<Int64>(lhs) *= (Int64)Read<UInt8>(rhs); break;
                    case 98: Write<Int64>(lhs) *= (Int64)Read<Int16>(rhs); break;
                    case 99: Write<Int64>(lhs) *= (Int64)Read<UInt16>(rhs); break;
                    case 100: Write<Int64>(lhs) *= (Int64)Read<Int32>(rhs); break;
                    case 101: Write<Int64>(lhs) *= (Int64)Read<UInt32>(rhs); break;
                    case 102: Write<Int64>(lhs) *= (Int64)Read<Int64>(rhs); break;
                    case 113: Write<UInt64>(lhs) *= (UInt64)Read<UInt8>(rhs); break;
                    case 115: Write<UInt64>(lhs) *= (UInt64)Read<UInt16>(rhs); break;
                    case 117: Write<UInt64>(lhs) *= (UInt64)Read<UInt32>(rhs); break;
                    case 119: Write<UInt64>(lhs) *= (UInt64)Read<UInt64>(rhs); break;
                    case 128: Write<Single>(lhs) *= (Single)Read<Int8>(rhs); break;
                    case 129: Write<Single>(lhs) *= (Single)Read<UInt8>(rhs); break;
                    case 130: Write<Single>(lhs) *= (Single)Read<Int16>(rhs); break;
                    case 131: Write<Single>(lhs) *= (Single)Read<UInt16>(rhs); break;
                    case 132: Write<Single>(lhs) *= (Single)Read<Int32>(rhs); break;
                    case 133: Write<Single>(lhs) *= (Single)Read<UInt32>(rhs); break;
                    case 134: Write<Single>(lhs) *= (Single)Read<Int64>(rhs); break;
                    case 135: Write<Single>(lhs) *= (Single)Read<UInt64>(rhs); break;
                    case 136: Write<Single>(lhs) *= (Single)Read<Single>(rhs); break;
                    case 144: Write<Double>(lhs) *= (Double)Read<Int8>(rhs); break;
                    case 145: Write<Double>(lhs) *= (Double)Read<UInt8>(rhs); break;
                    case 146: Write<Double>(lhs) *= (Double)Read<Int16>(rhs); break;
                    case 147: Write<Double>(lhs) *= (Double)Read<UInt16>(rhs); break;
                    case 148: Write<Double>(lhs) *= (Double)Read<Int32>(rhs); break;
                    case 149: Write<Double>(lhs) *= (Double)Read<UInt32>(rhs); break;
                    case 150: Write<Double>(lhs) *= (Double)Read<Int64>(rhs); break;
                    case 151: Write<Double>(lhs) *= (Double)Read<UInt64>(rhs); break;
                    case 152: Write<Double>(lhs) *= (Double)Read<Single>(rhs); break;
                    case 153: Write<Double>(lhs) *= (Double)Read<Double>(rhs); break;
                }
            }
            private void Div()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: Write<Int8>(lhs) /= (Int8)Read<Int8>(rhs); break;
                    case 17: Write<UInt8>(lhs) /= (UInt8)Read<UInt8>(rhs); break;
                    case 32: Write<Int16>(lhs) /= (Int16)Read<Int8>(rhs); break;
                    case 33: Write<Int16>(lhs) /= (Int16)Read<UInt8>(rhs); break;
                    case 34: Write<Int16>(lhs) /= (Int16)Read<Int16>(rhs); break;
                    case 49: Write<UInt16>(lhs) /= (UInt16)Read<UInt8>(rhs); break;
                    case 51: Write<UInt16>(lhs) /= (UInt16)Read<UInt16>(rhs); break;
                    case 64: Write<Int32>(lhs) /= (Int32)Read<Int8>(rhs); break;
                    case 65: Write<Int32>(lhs) /= (Int32)Read<UInt8>(rhs); break;
                    case 66: Write<Int32>(lhs) /= (Int32)Read<Int16>(rhs); break;
                    case 67: Write<Int32>(lhs) /= (Int32)Read<UInt16>(rhs); break;
                    case 68: Write<Int32>(lhs) /= (Int32)Read<Int32>(rhs); break;
                    case 81: Write<UInt32>(lhs) /= (UInt32)Read<UInt8>(rhs); break;
                    case 83: Write<UInt32>(lhs) /= (UInt32)Read<UInt16>(rhs); break;
                    case 85: Write<UInt32>(lhs) /= (UInt32)Read<UInt32>(rhs); break;
                    case 96: Write<Int64>(lhs) /= (Int64)Read<Int8>(rhs); break;
                    case 97: Write<Int64>(lhs) /= (Int64)Read<UInt8>(rhs); break;
                    case 98: Write<Int64>(lhs) /= (Int64)Read<Int16>(rhs); break;
                    case 99: Write<Int64>(lhs) /= (Int64)Read<UInt16>(rhs); break;
                    case 100: Write<Int64>(lhs) /= (Int64)Read<Int32>(rhs); break;
                    case 101: Write<Int64>(lhs) /= (Int64)Read<UInt32>(rhs); break;
                    case 102: Write<Int64>(lhs) /= (Int64)Read<Int64>(rhs); break;
                    case 113: Write<UInt64>(lhs) /= (UInt64)Read<UInt8>(rhs); break;
                    case 115: Write<UInt64>(lhs) /= (UInt64)Read<UInt16>(rhs); break;
                    case 117: Write<UInt64>(lhs) /= (UInt64)Read<UInt32>(rhs); break;
                    case 119: Write<UInt64>(lhs) /= (UInt64)Read<UInt64>(rhs); break;
                    case 128: Write<Single>(lhs) /= (Single)Read<Int8>(rhs); break;
                    case 129: Write<Single>(lhs) /= (Single)Read<UInt8>(rhs); break;
                    case 130: Write<Single>(lhs) /= (Single)Read<Int16>(rhs); break;
                    case 131: Write<Single>(lhs) /= (Single)Read<UInt16>(rhs); break;
                    case 132: Write<Single>(lhs) /= (Single)Read<Int32>(rhs); break;
                    case 133: Write<Single>(lhs) /= (Single)Read<UInt32>(rhs); break;
                    case 134: Write<Single>(lhs) /= (Single)Read<Int64>(rhs); break;
                    case 135: Write<Single>(lhs) /= (Single)Read<UInt64>(rhs); break;
                    case 136: Write<Single>(lhs) /= (Single)Read<Single>(rhs); break;
                    case 144: Write<Double>(lhs) /= (Double)Read<Int8>(rhs); break;
                    case 145: Write<Double>(lhs) /= (Double)Read<UInt8>(rhs); break;
                    case 146: Write<Double>(lhs) /= (Double)Read<Int16>(rhs); break;
                    case 147: Write<Double>(lhs) /= (Double)Read<UInt16>(rhs); break;
                    case 148: Write<Double>(lhs) /= (Double)Read<Int32>(rhs); break;
                    case 149: Write<Double>(lhs) /= (Double)Read<UInt32>(rhs); break;
                    case 150: Write<Double>(lhs) /= (Double)Read<Int64>(rhs); break;
                    case 151: Write<Double>(lhs) /= (Double)Read<UInt64>(rhs); break;
                    case 152: Write<Double>(lhs) /= (Double)Read<Single>(rhs); break;
                    case 153: Write<Double>(lhs) /= (Double)Read<Double>(rhs); break;
                }
            }
            private void Mod()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: Write<Int8>(lhs) %= (Int8)Read<Int8>(rhs); break;
                    case 17: Write<UInt8>(lhs) %= (UInt8)Read<UInt8>(rhs); break;
                    case 32: Write<Int16>(lhs) %= (Int16)Read<Int8>(rhs); break;
                    case 33: Write<Int16>(lhs) %= (Int16)Read<UInt8>(rhs); break;
                    case 34: Write<Int16>(lhs) %= (Int16)Read<Int16>(rhs); break;
                    case 49: Write<UInt16>(lhs) %= (UInt16)Read<UInt8>(rhs); break;
                    case 51: Write<UInt16>(lhs) %= (UInt16)Read<UInt16>(rhs); break;
                    case 64: Write<Int32>(lhs) %= (Int32)Read<Int8>(rhs); break;
                    case 65: Write<Int32>(lhs) %= (Int32)Read<UInt8>(rhs); break;
                    case 66: Write<Int32>(lhs) %= (Int32)Read<Int16>(rhs); break;
                    case 67: Write<Int32>(lhs) %= (Int32)Read<UInt16>(rhs); break;
                    case 68: Write<Int32>(lhs) %= (Int32)Read<Int32>(rhs); break;
                    case 81: Write<UInt32>(lhs) %= (UInt32)Read<UInt8>(rhs); break;
                    case 83: Write<UInt32>(lhs) %= (UInt32)Read<UInt16>(rhs); break;
                    case 85: Write<UInt32>(lhs) %= (UInt32)Read<UInt32>(rhs); break;
                    case 96: Write<Int64>(lhs) %= (Int64)Read<Int8>(rhs); break;
                    case 97: Write<Int64>(lhs) %= (Int64)Read<UInt8>(rhs); break;
                    case 98: Write<Int64>(lhs) %= (Int64)Read<Int16>(rhs); break;
                    case 99: Write<Int64>(lhs) %= (Int64)Read<UInt16>(rhs); break;
                    case 100: Write<Int64>(lhs) %= (Int64)Read<Int32>(rhs); break;
                    case 101: Write<Int64>(lhs) %= (Int64)Read<UInt32>(rhs); break;
                    case 102: Write<Int64>(lhs) %= (Int64)Read<Int64>(rhs); break;
                    case 113: Write<UInt64>(lhs) %= (UInt64)Read<UInt8>(rhs); break;
                    case 115: Write<UInt64>(lhs) %= (UInt64)Read<UInt16>(rhs); break;
                    case 117: Write<UInt64>(lhs) %= (UInt64)Read<UInt32>(rhs); break;
                    case 119: Write<UInt64>(lhs) %= (UInt64)Read<UInt64>(rhs); break;
                    case 128: Write<Single>(lhs) %= (Single)Read<Int8>(rhs); break;
                    case 129: Write<Single>(lhs) %= (Single)Read<UInt8>(rhs); break;
                    case 130: Write<Single>(lhs) %= (Single)Read<Int16>(rhs); break;
                    case 131: Write<Single>(lhs) %= (Single)Read<UInt16>(rhs); break;
                    case 132: Write<Single>(lhs) %= (Single)Read<Int32>(rhs); break;
                    case 133: Write<Single>(lhs) %= (Single)Read<UInt32>(rhs); break;
                    case 134: Write<Single>(lhs) %= (Single)Read<Int64>(rhs); break;
                    case 135: Write<Single>(lhs) %= (Single)Read<UInt64>(rhs); break;
                    case 136: Write<Single>(lhs) %= (Single)Read<Single>(rhs); break;
                    case 144: Write<Double>(lhs) %= (Double)Read<Int8>(rhs); break;
                    case 145: Write<Double>(lhs) %= (Double)Read<UInt8>(rhs); break;
                    case 146: Write<Double>(lhs) %= (Double)Read<Int16>(rhs); break;
                    case 147: Write<Double>(lhs) %= (Double)Read<UInt16>(rhs); break;
                    case 148: Write<Double>(lhs) %= (Double)Read<Int32>(rhs); break;
                    case 149: Write<Double>(lhs) %= (Double)Read<UInt32>(rhs); break;
                    case 150: Write<Double>(lhs) %= (Double)Read<Int64>(rhs); break;
                    case 151: Write<Double>(lhs) %= (Double)Read<UInt64>(rhs); break;
                    case 152: Write<Double>(lhs) %= (Double)Read<Single>(rhs); break;
                    case 153: Write<Double>(lhs) %= (Double)Read<Double>(rhs); break;
                }
            }
            private void Add()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: Write<Int8>(lhs) += (Int8)Read<Int8>(rhs); break;
                    case 17: Write<UInt8>(lhs) += (UInt8)Read<UInt8>(rhs); break;
                    case 32: Write<Int16>(lhs) += (Int16)Read<Int8>(rhs); break;
                    case 33: Write<Int16>(lhs) += (Int16)Read<UInt8>(rhs); break;
                    case 34: Write<Int16>(lhs) += (Int16)Read<Int16>(rhs); break;
                    case 49: Write<UInt16>(lhs) += (UInt16)Read<UInt8>(rhs); break;
                    case 51: Write<UInt16>(lhs) += (UInt16)Read<UInt16>(rhs); break;
                    case 64: Write<Int32>(lhs) += (Int32)Read<Int8>(rhs); break;
                    case 65: Write<Int32>(lhs) += (Int32)Read<UInt8>(rhs); break;
                    case 66: Write<Int32>(lhs) += (Int32)Read<Int16>(rhs); break;
                    case 67: Write<Int32>(lhs) += (Int32)Read<UInt16>(rhs); break;
                    case 68: Write<Int32>(lhs) += (Int32)Read<Int32>(rhs); break;
                    case 81: Write<UInt32>(lhs) += (UInt32)Read<UInt8>(rhs); break;
                    case 83: Write<UInt32>(lhs) += (UInt32)Read<UInt16>(rhs); break;
                    case 85: Write<UInt32>(lhs) += (UInt32)Read<UInt32>(rhs); break;
                    case 96: Write<Int64>(lhs) += (Int64)Read<Int8>(rhs); break;
                    case 97: Write<Int64>(lhs) += (Int64)Read<UInt8>(rhs); break;
                    case 98: Write<Int64>(lhs) += (Int64)Read<Int16>(rhs); break;
                    case 99: Write<Int64>(lhs) += (Int64)Read<UInt16>(rhs); break;
                    case 100: Write<Int64>(lhs) += (Int64)Read<Int32>(rhs); break;
                    case 101: Write<Int64>(lhs) += (Int64)Read<UInt32>(rhs); break;
                    case 102: Write<Int64>(lhs) += (Int64)Read<Int64>(rhs); break;
                    case 113: Write<UInt64>(lhs) += (UInt64)Read<UInt8>(rhs); break;
                    case 115: Write<UInt64>(lhs) += (UInt64)Read<UInt16>(rhs); break;
                    case 117: Write<UInt64>(lhs) += (UInt64)Read<UInt32>(rhs); break;
                    case 119: Write<UInt64>(lhs) += (UInt64)Read<UInt64>(rhs); break;
                    case 128: Write<Single>(lhs) += (Single)Read<Int8>(rhs); break;
                    case 129: Write<Single>(lhs) += (Single)Read<UInt8>(rhs); break;
                    case 130: Write<Single>(lhs) += (Single)Read<Int16>(rhs); break;
                    case 131: Write<Single>(lhs) += (Single)Read<UInt16>(rhs); break;
                    case 132: Write<Single>(lhs) += (Single)Read<Int32>(rhs); break;
                    case 133: Write<Single>(lhs) += (Single)Read<UInt32>(rhs); break;
                    case 134: Write<Single>(lhs) += (Single)Read<Int64>(rhs); break;
                    case 135: Write<Single>(lhs) += (Single)Read<UInt64>(rhs); break;
                    case 136: Write<Single>(lhs) += (Single)Read<Single>(rhs); break;
                    case 144: Write<Double>(lhs) += (Double)Read<Int8>(rhs); break;
                    case 145: Write<Double>(lhs) += (Double)Read<UInt8>(rhs); break;
                    case 146: Write<Double>(lhs) += (Double)Read<Int16>(rhs); break;
                    case 147: Write<Double>(lhs) += (Double)Read<UInt16>(rhs); break;
                    case 148: Write<Double>(lhs) += (Double)Read<Int32>(rhs); break;
                    case 149: Write<Double>(lhs) += (Double)Read<UInt32>(rhs); break;
                    case 150: Write<Double>(lhs) += (Double)Read<Int64>(rhs); break;
                    case 151: Write<Double>(lhs) += (Double)Read<UInt64>(rhs); break;
                    case 152: Write<Double>(lhs) += (Double)Read<Single>(rhs); break;
                    case 153: Write<Double>(lhs) += (Double)Read<Double>(rhs); break;
                }
            }
            private void Sub()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: Write<Int8>(lhs) -= (Int8)Read<Int8>(rhs); break;
                    case 17: Write<UInt8>(lhs) -= (UInt8)Read<UInt8>(rhs); break;
                    case 32: Write<Int16>(lhs) -= (Int16)Read<Int8>(rhs); break;
                    case 33: Write<Int16>(lhs) -= (Int16)Read<UInt8>(rhs); break;
                    case 34: Write<Int16>(lhs) -= (Int16)Read<Int16>(rhs); break;
                    case 49: Write<UInt16>(lhs) -= (UInt16)Read<UInt8>(rhs); break;
                    case 51: Write<UInt16>(lhs) -= (UInt16)Read<UInt16>(rhs); break;
                    case 64: Write<Int32>(lhs) -= (Int32)Read<Int8>(rhs); break;
                    case 65: Write<Int32>(lhs) -= (Int32)Read<UInt8>(rhs); break;
                    case 66: Write<Int32>(lhs) -= (Int32)Read<Int16>(rhs); break;
                    case 67: Write<Int32>(lhs) -= (Int32)Read<UInt16>(rhs); break;
                    case 68: Write<Int32>(lhs) -= (Int32)Read<Int32>(rhs); break;
                    case 81: Write<UInt32>(lhs) -= (UInt32)Read<UInt8>(rhs); break;
                    case 83: Write<UInt32>(lhs) -= (UInt32)Read<UInt16>(rhs); break;
                    case 85: Write<UInt32>(lhs) -= (UInt32)Read<UInt32>(rhs); break;
                    case 96: Write<Int64>(lhs) -= (Int64)Read<Int8>(rhs); break;
                    case 97: Write<Int64>(lhs) -= (Int64)Read<UInt8>(rhs); break;
                    case 98: Write<Int64>(lhs) -= (Int64)Read<Int16>(rhs); break;
                    case 99: Write<Int64>(lhs) -= (Int64)Read<UInt16>(rhs); break;
                    case 100: Write<Int64>(lhs) -= (Int64)Read<Int32>(rhs); break;
                    case 101: Write<Int64>(lhs) -= (Int64)Read<UInt32>(rhs); break;
                    case 102: Write<Int64>(lhs) -= (Int64)Read<Int64>(rhs); break;
                    case 113: Write<UInt64>(lhs) -= (UInt64)Read<UInt8>(rhs); break;
                    case 115: Write<UInt64>(lhs) -= (UInt64)Read<UInt16>(rhs); break;
                    case 117: Write<UInt64>(lhs) -= (UInt64)Read<UInt32>(rhs); break;
                    case 119: Write<UInt64>(lhs) -= (UInt64)Read<UInt64>(rhs); break;
                    case 128: Write<Single>(lhs) -= (Single)Read<Int8>(rhs); break;
                    case 129: Write<Single>(lhs) -= (Single)Read<UInt8>(rhs); break;
                    case 130: Write<Single>(lhs) -= (Single)Read<Int16>(rhs); break;
                    case 131: Write<Single>(lhs) -= (Single)Read<UInt16>(rhs); break;
                    case 132: Write<Single>(lhs) -= (Single)Read<Int32>(rhs); break;
                    case 133: Write<Single>(lhs) -= (Single)Read<UInt32>(rhs); break;
                    case 134: Write<Single>(lhs) -= (Single)Read<Int64>(rhs); break;
                    case 135: Write<Single>(lhs) -= (Single)Read<UInt64>(rhs); break;
                    case 136: Write<Single>(lhs) -= (Single)Read<Single>(rhs); break;
                    case 144: Write<Double>(lhs) -= (Double)Read<Int8>(rhs); break;
                    case 145: Write<Double>(lhs) -= (Double)Read<UInt8>(rhs); break;
                    case 146: Write<Double>(lhs) -= (Double)Read<Int16>(rhs); break;
                    case 147: Write<Double>(lhs) -= (Double)Read<UInt16>(rhs); break;
                    case 148: Write<Double>(lhs) -= (Double)Read<Int32>(rhs); break;
                    case 149: Write<Double>(lhs) -= (Double)Read<UInt32>(rhs); break;
                    case 150: Write<Double>(lhs) -= (Double)Read<Int64>(rhs); break;
                    case 151: Write<Double>(lhs) -= (Double)Read<UInt64>(rhs); break;
                    case 152: Write<Double>(lhs) -= (Double)Read<Single>(rhs); break;
                    case 153: Write<Double>(lhs) -= (Double)Read<Double>(rhs); break;
                }
            }
            private void Lsh()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                int shift = 0;
                switch ((int)operandType)
                {
                    case 0: shift = Read<Int8>(rhs); break;
                    case 1: shift = Read<UInt8>(rhs); break;
                    case 2: shift = Read<Int16>(rhs); break;
                    case 3: shift = Read<UInt16>(rhs); break;
                    case 4: shift = Read<Int32>(rhs); break;
                    case 5: shift = (Int32)Read<UInt32>(rhs); break;
                    case 6: shift = (Int32)Read<Int64>(rhs); break;
                    case 7: shift = (Int32)Read<UInt64>(rhs); break;
                }

                switch ((int)destinationType)
                {
                    case 0: Write<Int8>(lhs) <<= shift; break;
                    case 1: Write<UInt8>(lhs) <<= shift; break;
                    case 2: Write<Int16>(lhs) <<= shift; break;
                    case 3: Write<UInt16>(lhs) <<= shift; break;
                    case 4: Write<Int32>(lhs) <<= shift; break;
                    case 5: Write<UInt32>(lhs) <<= shift; break;
                    case 6: Write<Int64>(lhs) <<= shift; break;
                    case 7: Write<UInt64>(lhs) <<= shift; break;
                }
            }
            private void Rsh()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                int shift = 0;
                switch ((int)operandType)
                {
                    case 0: shift = Read<Int8>(rhs); break;
                    case 1: shift = Read<UInt8>(rhs); break;
                    case 2: shift = Read<Int16>(rhs); break;
                    case 3: shift = Read<UInt16>(rhs); break;
                    case 4: shift = Read<Int32>(rhs); break;
                    case 5: shift = (Int32)Read<UInt32>(rhs); break;
                    case 6: shift = (Int32)Read<Int64>(rhs); break;
                    case 7: shift = (Int32)Read<UInt64>(rhs); break;
                }

                switch ((int)destinationType)
                {
                    case 0: Write<Int8>(lhs) >>= shift; break;
                    case 1: Write<UInt8>(lhs) >>= shift; break;
                    case 2: Write<Int16>(lhs) >>= shift; break;
                    case 3: Write<UInt16>(lhs) >>= shift; break;
                    case 4: Write<Int32>(lhs) >>= shift; break;
                    case 5: Write<UInt32>(lhs) >>= shift; break;
                    case 6: Write<Int64>(lhs) >>= shift; break;
                    case 7: Write<UInt64>(lhs) >>= shift; break;
                }
            }
            private void And()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: Write<Int8>(lhs) &= (Int8)Read<Int8>(rhs); break;
                    case 17: Write<UInt8>(lhs) &= (UInt8)Read<UInt8>(rhs); break;
                    case 32: Write<Int16>(lhs) &= (Int16)Read<Int8>(rhs); break;
                    case 33: Write<Int16>(lhs) &= (Int16)Read<UInt8>(rhs); break;
                    case 34: Write<Int16>(lhs) &= (Int16)Read<Int16>(rhs); break;
                    case 49: Write<UInt16>(lhs) &= (UInt16)Read<UInt8>(rhs); break;
                    case 51: Write<UInt16>(lhs) &= (UInt16)Read<UInt16>(rhs); break;
                    case 64: Write<Int32>(lhs) &= (Int32)Read<Int8>(rhs); break;
                    case 65: Write<Int32>(lhs) &= (Int32)Read<UInt8>(rhs); break;
                    case 66: Write<Int32>(lhs) &= (Int32)Read<Int16>(rhs); break;
                    case 67: Write<Int32>(lhs) &= (Int32)Read<UInt16>(rhs); break;
                    case 68: Write<Int32>(lhs) &= (Int32)Read<Int32>(rhs); break;
                    case 81: Write<UInt32>(lhs) &= (UInt32)Read<UInt8>(rhs); break;
                    case 83: Write<UInt32>(lhs) &= (UInt32)Read<UInt16>(rhs); break;
                    case 85: Write<UInt32>(lhs) &= (UInt32)Read<UInt32>(rhs); break;
                    case 96: Write<Int64>(lhs) &= (Int64)Read<Int8>(rhs); break;
                    case 97: Write<Int64>(lhs) &= (Int64)Read<UInt8>(rhs); break;
                    case 98: Write<Int64>(lhs) &= (Int64)Read<Int16>(rhs); break;
                    case 99: Write<Int64>(lhs) &= (Int64)Read<UInt16>(rhs); break;
                    case 100: Write<Int64>(lhs) &= (Int64)Read<Int32>(rhs); break;
                    case 101: Write<Int64>(lhs) &= (Int64)Read<UInt32>(rhs); break;
                    case 102: Write<Int64>(lhs) &= (Int64)Read<Int64>(rhs); break;
                    case 113: Write<UInt64>(lhs) &= (UInt64)Read<UInt8>(rhs); break;
                    case 115: Write<UInt64>(lhs) &= (UInt64)Read<UInt16>(rhs); break;
                    case 117: Write<UInt64>(lhs) &= (UInt64)Read<UInt32>(rhs); break;
                    case 119: Write<UInt64>(lhs) &= (UInt64)Read<UInt64>(rhs); break;
                }
            }
            private void Xor()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: Write<Int8>(lhs) ^= (Int8)Read<Int8>(rhs); break;
                    case 17: Write<UInt8>(lhs) ^= (UInt8)Read<UInt8>(rhs); break;
                    case 32: Write<Int16>(lhs) ^= (Int16)Read<Int8>(rhs); break;
                    case 33: Write<Int16>(lhs) ^= (Int16)Read<UInt8>(rhs); break;
                    case 34: Write<Int16>(lhs) ^= (Int16)Read<Int16>(rhs); break;
                    case 49: Write<UInt16>(lhs) ^= (UInt16)Read<UInt8>(rhs); break;
                    case 51: Write<UInt16>(lhs) ^= (UInt16)Read<UInt16>(rhs); break;
                    case 64: Write<Int32>(lhs) ^= (Int32)Read<Int8>(rhs); break;
                    case 65: Write<Int32>(lhs) ^= (Int32)Read<UInt8>(rhs); break;
                    case 66: Write<Int32>(lhs) ^= (Int32)Read<Int16>(rhs); break;
                    case 67: Write<Int32>(lhs) ^= (Int32)Read<UInt16>(rhs); break;
                    case 68: Write<Int32>(lhs) ^= (Int32)Read<Int32>(rhs); break;
                    case 81: Write<UInt32>(lhs) ^= (UInt32)Read<UInt8>(rhs); break;
                    case 83: Write<UInt32>(lhs) ^= (UInt32)Read<UInt16>(rhs); break;
                    case 85: Write<UInt32>(lhs) ^= (UInt32)Read<UInt32>(rhs); break;
                    case 96: Write<Int64>(lhs) ^= (Int64)Read<Int8>(rhs); break;
                    case 97: Write<Int64>(lhs) ^= (Int64)Read<UInt8>(rhs); break;
                    case 98: Write<Int64>(lhs) ^= (Int64)Read<Int16>(rhs); break;
                    case 99: Write<Int64>(lhs) ^= (Int64)Read<UInt16>(rhs); break;
                    case 100: Write<Int64>(lhs) ^= (Int64)Read<Int32>(rhs); break;
                    case 101: Write<Int64>(lhs) ^= (Int64)Read<UInt32>(rhs); break;
                    case 102: Write<Int64>(lhs) ^= (Int64)Read<Int64>(rhs); break;
                    case 113: Write<UInt64>(lhs) ^= (UInt64)Read<UInt8>(rhs); break;
                    case 115: Write<UInt64>(lhs) ^= (UInt64)Read<UInt16>(rhs); break;
                    case 117: Write<UInt64>(lhs) ^= (UInt64)Read<UInt32>(rhs); break;
                    case 119: Write<UInt64>(lhs) ^= (UInt64)Read<UInt64>(rhs); break;
                }
            }
            private void Or()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: Write<Int8>(lhs) |= (Int8)Read<Int8>(rhs); break;
                    case 17: Write<UInt8>(lhs) |= (UInt8)Read<UInt8>(rhs); break;
                    case 32: Write<Int16>(lhs) |= (Int16)Read<Int8>(rhs); break;
                    case 33: Write<Int16>(lhs) |= (Int16)Read<UInt8>(rhs); break;
                    case 34: Write<Int16>(lhs) |= (Int16)Read<Int16>(rhs); break;
                    case 49: Write<UInt16>(lhs) |= (UInt16)Read<UInt8>(rhs); break;
                    case 51: Write<UInt16>(lhs) |= (UInt16)Read<UInt16>(rhs); break;
                    case 64: Write<Int32>(lhs) |= (Int32)Read<Int8>(rhs); break;
                    case 65: Write<Int32>(lhs) |= (Int32)Read<UInt8>(rhs); break;
                    case 66: Write<Int32>(lhs) |= (Int32)Read<Int16>(rhs); break;
                    case 67: Write<Int32>(lhs) |= (Int32)Read<UInt16>(rhs); break;
                    case 68: Write<Int32>(lhs) |= (Int32)Read<Int32>(rhs); break;
                    case 81: Write<UInt32>(lhs) |= (UInt32)Read<UInt8>(rhs); break;
                    case 83: Write<UInt32>(lhs) |= (UInt32)Read<UInt16>(rhs); break;
                    case 85: Write<UInt32>(lhs) |= (UInt32)Read<UInt32>(rhs); break;
                    case 96: Write<Int64>(lhs) |= (Int64)Read<Int8>(rhs); break;
                    case 97: Write<Int64>(lhs) |= (Int64)Read<UInt8>(rhs); break;
                    case 98: Write<Int64>(lhs) |= (Int64)Read<Int16>(rhs); break;
                    case 99: Write<Int64>(lhs) |= (Int64)Read<UInt16>(rhs); break;
                    case 100: Write<Int64>(lhs) |= (Int64)Read<Int32>(rhs); break;
                    case 101: Write<Int64>(lhs) |= (Int64)Read<UInt32>(rhs); break;
                    case 102: Write<Int64>(lhs) |= (Int64)Read<Int64>(rhs); break;
                    case 113: Write<UInt64>(lhs) |= (UInt64)Read<UInt8>(rhs); break;
                    case 115: Write<UInt64>(lhs) |= (UInt64)Read<UInt16>(rhs); break;
                    case 117: Write<UInt64>(lhs) |= (UInt64)Read<UInt32>(rhs); break;
                    case 119: Write<UInt64>(lhs) |= (UInt64)Read<UInt64>(rhs); break;
                }
            }

            private void Padd()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                nuint underlyingSize = assemblyData->types[(int)assemblyData->types[(int)destinationType].generatedTypeInfo.pointerInfo.underlyingType].size;
                switch ((int)operandType)
                {
                    case 0: Write<nuint>(lhs) += (underlyingSize * (nuint)Read<Int8>(rhs)); return;
                    case 1: Write<nuint>(lhs) += (underlyingSize * (nuint)Read<UInt8>(rhs)); return;
                    case 2: Write<nuint>(lhs) += (underlyingSize * (nuint)Read<Int16>(rhs)); return;
                    case 3: Write<nuint>(lhs) += (underlyingSize * (nuint)Read<UInt16>(rhs)); return;
                    case 4: Write<nuint>(lhs) += (underlyingSize * (nuint)Read<Int32>(rhs)); return;
                    case 5: Write<nuint>(lhs) += (underlyingSize * (nuint)Read<UInt32>(rhs)); return;
                    case 6: Write<nuint>(lhs) += (underlyingSize * (nuint)Read<Int64>(rhs)); return;
                    case 7: Write<nuint>(lhs) += (underlyingSize * (nuint)Read<UInt64>(rhs)); return;
                }
            }
            private void Psub()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                nuint underlyingSize = assemblyData->types[(int)assemblyData->types[(int)destinationType].generatedTypeInfo.arrayInfo.underlyingType].size;
                switch ((int)operandType)
                {
                    case 0: Write<nuint>(lhs) -= (underlyingSize * (nuint)Read<Int8>(rhs)); return;
                    case 1: Write<nuint>(lhs) -= (underlyingSize * (nuint)Read<UInt8>(rhs)); return;
                    case 2: Write<nuint>(lhs) -= (underlyingSize * (nuint)Read<Int16>(rhs)); return;
                    case 3: Write<nuint>(lhs) -= (underlyingSize * (nuint)Read<UInt16>(rhs)); return;
                    case 4: Write<nuint>(lhs) -= (underlyingSize * (nuint)Read<Int32>(rhs)); return;
                    case 5: Write<nuint>(lhs) -= (underlyingSize * (nuint)Read<UInt32>(rhs)); return;
                    case 6: Write<nuint>(lhs) -= (underlyingSize * (nuint)Read<Int64>(rhs)); return;
                    case 7: Write<nuint>(lhs) -= (underlyingSize * (nuint)Read<UInt64>(rhs)); return;
                }
            }
            private void Pdif()
            {
                byte* lhs = ReadArgument(out TypeIndex operandType);
                byte* rhs = ReadArgument(out _);

                nint underlyingSize = (nint)assemblyData->types[(int)assemblyData->types[(int)operandType].generatedTypeInfo.pointerInfo.underlyingType].size;
                nint lhsAddr = (nint)Dereference(lhs);
                nint rhsAddr = (nint)Dereference(rhs);
                Write<nint>(SetReturnValue(BaseTypes.offsetType)) = (lhsAddr - rhsAddr) / underlyingSize;
            }

            private bool Ceq()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                ConvertPointerToSizeType(ref destinationType);
                ConvertPointerToSizeType(ref operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: return (Int32)Read<Int8>(lhs) == (Int32)Read<Int8>(rhs);
                    case 1: return (Int32)Read<Int8>(lhs) == (Int32)Read<UInt8>(rhs);
                    case 2: return (Int32)Read<Int8>(lhs) == (Int32)Read<Int16>(rhs);
                    case 3: return (Int32)Read<Int8>(lhs) == (Int32)Read<UInt16>(rhs);
                    case 4: return (Int32)Read<Int8>(lhs) == (Int32)Read<Int32>(rhs);
                    case 5: return (Int64)Read<Int8>(lhs) == (Int64)Read<UInt32>(rhs);
                    case 6: return (Int64)Read<Int8>(lhs) == (Int64)Read<Int64>(rhs);
                    case 8: return (Single)Read<Int8>(lhs) == (Single)Read<Single>(rhs);
                    case 9: return (Double)Read<Int8>(lhs) == (Double)Read<Double>(rhs);
                    case 16: return (Int32)Read<UInt8>(lhs) == (Int32)Read<Int8>(rhs);
                    case 17: return (Int32)Read<UInt8>(lhs) == (Int32)Read<UInt8>(rhs);
                    case 18: return (Int32)Read<UInt8>(lhs) == (Int32)Read<Int16>(rhs);
                    case 19: return (Int32)Read<UInt8>(lhs) == (Int32)Read<UInt16>(rhs);
                    case 20: return (Int32)Read<UInt8>(lhs) == (Int32)Read<Int32>(rhs);
                    case 21: return (UInt32)Read<UInt8>(lhs) == (UInt32)Read<UInt32>(rhs);
                    case 22: return (Int64)Read<UInt8>(lhs) == (Int64)Read<Int64>(rhs);
                    case 23: return (UInt64)Read<UInt8>(lhs) == (UInt64)Read<UInt64>(rhs);
                    case 24: return (Single)Read<UInt8>(lhs) == (Single)Read<Single>(rhs);
                    case 25: return (Double)Read<UInt8>(lhs) == (Double)Read<Double>(rhs);
                    case 32: return (Int32)Read<Int16>(lhs) == (Int32)Read<Int8>(rhs);
                    case 33: return (Int32)Read<Int16>(lhs) == (Int32)Read<UInt8>(rhs);
                    case 34: return (Int32)Read<Int16>(lhs) == (Int32)Read<Int16>(rhs);
                    case 35: return (Int32)Read<Int16>(lhs) == (Int32)Read<UInt16>(rhs);
                    case 36: return (Int32)Read<Int16>(lhs) == (Int32)Read<Int32>(rhs);
                    case 37: return (Int64)Read<Int16>(lhs) == (Int64)Read<UInt32>(rhs);
                    case 38: return (Int64)Read<Int16>(lhs) == (Int64)Read<Int64>(rhs);
                    case 40: return (Single)Read<Int16>(lhs) == (Single)Read<Single>(rhs);
                    case 41: return (Double)Read<Int16>(lhs) == (Double)Read<Double>(rhs);
                    case 48: return (Int32)Read<UInt16>(lhs) == (Int32)Read<Int8>(rhs);
                    case 49: return (Int32)Read<UInt16>(lhs) == (Int32)Read<UInt8>(rhs);
                    case 50: return (Int32)Read<UInt16>(lhs) == (Int32)Read<Int16>(rhs);
                    case 51: return (Int32)Read<UInt16>(lhs) == (Int32)Read<UInt16>(rhs);
                    case 52: return (Int32)Read<UInt16>(lhs) == (Int32)Read<Int32>(rhs);
                    case 53: return (UInt32)Read<UInt16>(lhs) == (UInt32)Read<UInt32>(rhs);
                    case 54: return (Int64)Read<UInt16>(lhs) == (Int64)Read<Int64>(rhs);
                    case 55: return (UInt64)Read<UInt16>(lhs) == (UInt64)Read<UInt64>(rhs);
                    case 56: return (Single)Read<UInt16>(lhs) == (Single)Read<Single>(rhs);
                    case 57: return (Double)Read<UInt16>(lhs) == (Double)Read<Double>(rhs);
                    case 64: return (Int32)Read<Int32>(lhs) == (Int32)Read<Int8>(rhs);
                    case 65: return (Int32)Read<Int32>(lhs) == (Int32)Read<UInt8>(rhs);
                    case 66: return (Int32)Read<Int32>(lhs) == (Int32)Read<Int16>(rhs);
                    case 67: return (Int32)Read<Int32>(lhs) == (Int32)Read<UInt16>(rhs);
                    case 68: return (Int32)Read<Int32>(lhs) == (Int32)Read<Int32>(rhs);
                    case 69: return (Int64)Read<Int32>(lhs) == (Int64)Read<UInt32>(rhs);
                    case 70: return (Int64)Read<Int32>(lhs) == (Int64)Read<Int64>(rhs);
                    case 72: return (Single)Read<Int32>(lhs) == (Single)Read<Single>(rhs);
                    case 73: return (Double)Read<Int32>(lhs) == (Double)Read<Double>(rhs);
                    case 80: return (Int64)Read<UInt32>(lhs) == (Int64)Read<Int8>(rhs);
                    case 81: return (UInt32)Read<UInt32>(lhs) == (UInt32)Read<UInt8>(rhs);
                    case 82: return (Int64)Read<UInt32>(lhs) == (Int64)Read<Int16>(rhs);
                    case 83: return (UInt32)Read<UInt32>(lhs) == (UInt32)Read<UInt16>(rhs);
                    case 84: return (Int64)Read<UInt32>(lhs) == (Int64)Read<Int32>(rhs);
                    case 85: return (UInt32)Read<UInt32>(lhs) == (UInt32)Read<UInt32>(rhs);
                    case 86: return (Int64)Read<UInt32>(lhs) == (Int64)Read<Int64>(rhs);
                    case 87: return (UInt64)Read<UInt32>(lhs) == (UInt64)Read<UInt64>(rhs);
                    case 88: return (Single)Read<UInt32>(lhs) == (Single)Read<Single>(rhs);
                    case 89: return (Double)Read<UInt32>(lhs) == (Double)Read<Double>(rhs);
                    case 96: return (Int64)Read<Int64>(lhs) == (Int64)Read<Int8>(rhs);
                    case 97: return (Int64)Read<Int64>(lhs) == (Int64)Read<UInt8>(rhs);
                    case 98: return (Int64)Read<Int64>(lhs) == (Int64)Read<Int16>(rhs);
                    case 99: return (Int64)Read<Int64>(lhs) == (Int64)Read<UInt16>(rhs);
                    case 100: return (Int64)Read<Int64>(lhs) == (Int64)Read<Int32>(rhs);
                    case 101: return (Int64)Read<Int64>(lhs) == (Int64)Read<UInt32>(rhs);
                    case 102: return (Int64)Read<Int64>(lhs) == (Int64)Read<Int64>(rhs);
                    case 104: return (Single)Read<Int64>(lhs) == (Single)Read<Single>(rhs);
                    case 105: return (Double)Read<Int64>(lhs) == (Double)Read<Double>(rhs);
                    case 113: return (UInt64)Read<UInt64>(lhs) == (UInt64)Read<UInt8>(rhs);
                    case 115: return (UInt64)Read<UInt64>(lhs) == (UInt64)Read<UInt16>(rhs);
                    case 117: return (UInt64)Read<UInt64>(lhs) == (UInt64)Read<UInt32>(rhs);
                    case 119: return (UInt64)Read<UInt64>(lhs) == (UInt64)Read<UInt64>(rhs);
                    case 120: return (Single)Read<UInt64>(lhs) == (Single)Read<Single>(rhs);
                    case 121: return (Double)Read<UInt64>(lhs) == (Double)Read<Double>(rhs);
                    case 128: return (Single)Read<Single>(lhs) == (Single)Read<Int8>(rhs);
                    case 129: return (Single)Read<Single>(lhs) == (Single)Read<UInt8>(rhs);
                    case 130: return (Single)Read<Single>(lhs) == (Single)Read<Int16>(rhs);
                    case 131: return (Single)Read<Single>(lhs) == (Single)Read<UInt16>(rhs);
                    case 132: return (Single)Read<Single>(lhs) == (Single)Read<Int32>(rhs);
                    case 133: return (Single)Read<Single>(lhs) == (Single)Read<UInt32>(rhs);
                    case 134: return (Single)Read<Single>(lhs) == (Single)Read<Int64>(rhs);
                    case 135: return (Single)Read<Single>(lhs) == (Single)Read<UInt64>(rhs);
                    case 136: return (Single)Read<Single>(lhs) == (Single)Read<Single>(rhs);
                    case 137: return (Double)Read<Single>(lhs) == (Double)Read<Double>(rhs);
                    case 144: return (Double)Read<Double>(lhs) == (Double)Read<Int8>(rhs);
                    case 145: return (Double)Read<Double>(lhs) == (Double)Read<UInt8>(rhs);
                    case 146: return (Double)Read<Double>(lhs) == (Double)Read<Int16>(rhs);
                    case 147: return (Double)Read<Double>(lhs) == (Double)Read<UInt16>(rhs);
                    case 148: return (Double)Read<Double>(lhs) == (Double)Read<Int32>(rhs);
                    case 149: return (Double)Read<Double>(lhs) == (Double)Read<UInt32>(rhs);
                    case 150: return (Double)Read<Double>(lhs) == (Double)Read<Int64>(rhs);
                    case 151: return (Double)Read<Double>(lhs) == (Double)Read<UInt64>(rhs);
                    case 152: return (Double)Read<Double>(lhs) == (Double)Read<Single>(rhs);
                    case 153: return (Double)Read<Double>(lhs) == (Double)Read<Double>(rhs);
                }
                return default;
            }
            private bool Cne()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                ConvertPointerToSizeType(ref destinationType);
                ConvertPointerToSizeType(ref operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: return (Int32)Read<Int8>(lhs) != (Int32)Read<Int8>(rhs);
                    case 1: return (Int32)Read<Int8>(lhs) != (Int32)Read<UInt8>(rhs);
                    case 2: return (Int32)Read<Int8>(lhs) != (Int32)Read<Int16>(rhs);
                    case 3: return (Int32)Read<Int8>(lhs) != (Int32)Read<UInt16>(rhs);
                    case 4: return (Int32)Read<Int8>(lhs) != (Int32)Read<Int32>(rhs);
                    case 5: return (Int64)Read<Int8>(lhs) != (Int64)Read<UInt32>(rhs);
                    case 6: return (Int64)Read<Int8>(lhs) != (Int64)Read<Int64>(rhs);
                    case 8: return (Single)Read<Int8>(lhs) != (Single)Read<Single>(rhs);
                    case 9: return (Double)Read<Int8>(lhs) != (Double)Read<Double>(rhs);
                    case 16: return (Int32)Read<UInt8>(lhs) != (Int32)Read<Int8>(rhs);
                    case 17: return (Int32)Read<UInt8>(lhs) != (Int32)Read<UInt8>(rhs);
                    case 18: return (Int32)Read<UInt8>(lhs) != (Int32)Read<Int16>(rhs);
                    case 19: return (Int32)Read<UInt8>(lhs) != (Int32)Read<UInt16>(rhs);
                    case 20: return (Int32)Read<UInt8>(lhs) != (Int32)Read<Int32>(rhs);
                    case 21: return (UInt32)Read<UInt8>(lhs) != (UInt32)Read<UInt32>(rhs);
                    case 22: return (Int64)Read<UInt8>(lhs) != (Int64)Read<Int64>(rhs);
                    case 23: return (UInt64)Read<UInt8>(lhs) != (UInt64)Read<UInt64>(rhs);
                    case 24: return (Single)Read<UInt8>(lhs) != (Single)Read<Single>(rhs);
                    case 25: return (Double)Read<UInt8>(lhs) != (Double)Read<Double>(rhs);
                    case 32: return (Int32)Read<Int16>(lhs) != (Int32)Read<Int8>(rhs);
                    case 33: return (Int32)Read<Int16>(lhs) != (Int32)Read<UInt8>(rhs);
                    case 34: return (Int32)Read<Int16>(lhs) != (Int32)Read<Int16>(rhs);
                    case 35: return (Int32)Read<Int16>(lhs) != (Int32)Read<UInt16>(rhs);
                    case 36: return (Int32)Read<Int16>(lhs) != (Int32)Read<Int32>(rhs);
                    case 37: return (Int64)Read<Int16>(lhs) != (Int64)Read<UInt32>(rhs);
                    case 38: return (Int64)Read<Int16>(lhs) != (Int64)Read<Int64>(rhs);
                    case 40: return (Single)Read<Int16>(lhs) != (Single)Read<Single>(rhs);
                    case 41: return (Double)Read<Int16>(lhs) != (Double)Read<Double>(rhs);
                    case 48: return (Int32)Read<UInt16>(lhs) != (Int32)Read<Int8>(rhs);
                    case 49: return (Int32)Read<UInt16>(lhs) != (Int32)Read<UInt8>(rhs);
                    case 50: return (Int32)Read<UInt16>(lhs) != (Int32)Read<Int16>(rhs);
                    case 51: return (Int32)Read<UInt16>(lhs) != (Int32)Read<UInt16>(rhs);
                    case 52: return (Int32)Read<UInt16>(lhs) != (Int32)Read<Int32>(rhs);
                    case 53: return (UInt32)Read<UInt16>(lhs) != (UInt32)Read<UInt32>(rhs);
                    case 54: return (Int64)Read<UInt16>(lhs) != (Int64)Read<Int64>(rhs);
                    case 55: return (UInt64)Read<UInt16>(lhs) != (UInt64)Read<UInt64>(rhs);
                    case 56: return (Single)Read<UInt16>(lhs) != (Single)Read<Single>(rhs);
                    case 57: return (Double)Read<UInt16>(lhs) != (Double)Read<Double>(rhs);
                    case 64: return (Int32)Read<Int32>(lhs) != (Int32)Read<Int8>(rhs);
                    case 65: return (Int32)Read<Int32>(lhs) != (Int32)Read<UInt8>(rhs);
                    case 66: return (Int32)Read<Int32>(lhs) != (Int32)Read<Int16>(rhs);
                    case 67: return (Int32)Read<Int32>(lhs) != (Int32)Read<UInt16>(rhs);
                    case 68: return (Int32)Read<Int32>(lhs) != (Int32)Read<Int32>(rhs);
                    case 69: return (Int64)Read<Int32>(lhs) != (Int64)Read<UInt32>(rhs);
                    case 70: return (Int64)Read<Int32>(lhs) != (Int64)Read<Int64>(rhs);
                    case 72: return (Single)Read<Int32>(lhs) != (Single)Read<Single>(rhs);
                    case 73: return (Double)Read<Int32>(lhs) != (Double)Read<Double>(rhs);
                    case 80: return (Int64)Read<UInt32>(lhs) != (Int64)Read<Int8>(rhs);
                    case 81: return (UInt32)Read<UInt32>(lhs) != (UInt32)Read<UInt8>(rhs);
                    case 82: return (Int64)Read<UInt32>(lhs) != (Int64)Read<Int16>(rhs);
                    case 83: return (UInt32)Read<UInt32>(lhs) != (UInt32)Read<UInt16>(rhs);
                    case 84: return (Int64)Read<UInt32>(lhs) != (Int64)Read<Int32>(rhs);
                    case 85: return (UInt32)Read<UInt32>(lhs) != (UInt32)Read<UInt32>(rhs);
                    case 86: return (Int64)Read<UInt32>(lhs) != (Int64)Read<Int64>(rhs);
                    case 87: return (UInt64)Read<UInt32>(lhs) != (UInt64)Read<UInt64>(rhs);
                    case 88: return (Single)Read<UInt32>(lhs) != (Single)Read<Single>(rhs);
                    case 89: return (Double)Read<UInt32>(lhs) != (Double)Read<Double>(rhs);
                    case 96: return (Int64)Read<Int64>(lhs) != (Int64)Read<Int8>(rhs);
                    case 97: return (Int64)Read<Int64>(lhs) != (Int64)Read<UInt8>(rhs);
                    case 98: return (Int64)Read<Int64>(lhs) != (Int64)Read<Int16>(rhs);
                    case 99: return (Int64)Read<Int64>(lhs) != (Int64)Read<UInt16>(rhs);
                    case 100: return (Int64)Read<Int64>(lhs) != (Int64)Read<Int32>(rhs);
                    case 101: return (Int64)Read<Int64>(lhs) != (Int64)Read<UInt32>(rhs);
                    case 102: return (Int64)Read<Int64>(lhs) != (Int64)Read<Int64>(rhs);
                    case 104: return (Single)Read<Int64>(lhs) != (Single)Read<Single>(rhs);
                    case 105: return (Double)Read<Int64>(lhs) != (Double)Read<Double>(rhs);
                    case 113: return (UInt64)Read<UInt64>(lhs) != (UInt64)Read<UInt8>(rhs);
                    case 115: return (UInt64)Read<UInt64>(lhs) != (UInt64)Read<UInt16>(rhs);
                    case 117: return (UInt64)Read<UInt64>(lhs) != (UInt64)Read<UInt32>(rhs);
                    case 119: return (UInt64)Read<UInt64>(lhs) != (UInt64)Read<UInt64>(rhs);
                    case 120: return (Single)Read<UInt64>(lhs) != (Single)Read<Single>(rhs);
                    case 121: return (Double)Read<UInt64>(lhs) != (Double)Read<Double>(rhs);
                    case 128: return (Single)Read<Single>(lhs) != (Single)Read<Int8>(rhs);
                    case 129: return (Single)Read<Single>(lhs) != (Single)Read<UInt8>(rhs);
                    case 130: return (Single)Read<Single>(lhs) != (Single)Read<Int16>(rhs);
                    case 131: return (Single)Read<Single>(lhs) != (Single)Read<UInt16>(rhs);
                    case 132: return (Single)Read<Single>(lhs) != (Single)Read<Int32>(rhs);
                    case 133: return (Single)Read<Single>(lhs) != (Single)Read<UInt32>(rhs);
                    case 134: return (Single)Read<Single>(lhs) != (Single)Read<Int64>(rhs);
                    case 135: return (Single)Read<Single>(lhs) != (Single)Read<UInt64>(rhs);
                    case 136: return (Single)Read<Single>(lhs) != (Single)Read<Single>(rhs);
                    case 137: return (Double)Read<Single>(lhs) != (Double)Read<Double>(rhs);
                    case 144: return (Double)Read<Double>(lhs) != (Double)Read<Int8>(rhs);
                    case 145: return (Double)Read<Double>(lhs) != (Double)Read<UInt8>(rhs);
                    case 146: return (Double)Read<Double>(lhs) != (Double)Read<Int16>(rhs);
                    case 147: return (Double)Read<Double>(lhs) != (Double)Read<UInt16>(rhs);
                    case 148: return (Double)Read<Double>(lhs) != (Double)Read<Int32>(rhs);
                    case 149: return (Double)Read<Double>(lhs) != (Double)Read<UInt32>(rhs);
                    case 150: return (Double)Read<Double>(lhs) != (Double)Read<Int64>(rhs);
                    case 151: return (Double)Read<Double>(lhs) != (Double)Read<UInt64>(rhs);
                    case 152: return (Double)Read<Double>(lhs) != (Double)Read<Single>(rhs);
                    case 153: return (Double)Read<Double>(lhs) != (Double)Read<Double>(rhs);
                }
                return default;
            }
            private bool Cgt()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                ConvertPointerToSizeType(ref destinationType);
                ConvertPointerToSizeType(ref operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: return (Int32)Read<Int8>(lhs) > (Int32)Read<Int8>(rhs);
                    case 1: return (Int32)Read<Int8>(lhs) > (Int32)Read<UInt8>(rhs);
                    case 2: return (Int32)Read<Int8>(lhs) > (Int32)Read<Int16>(rhs);
                    case 3: return (Int32)Read<Int8>(lhs) > (Int32)Read<UInt16>(rhs);
                    case 4: return (Int32)Read<Int8>(lhs) > (Int32)Read<Int32>(rhs);
                    case 5: return (Int64)Read<Int8>(lhs) > (Int64)Read<UInt32>(rhs);
                    case 6: return (Int64)Read<Int8>(lhs) > (Int64)Read<Int64>(rhs);
                    case 8: return (Single)Read<Int8>(lhs) > (Single)Read<Single>(rhs);
                    case 9: return (Double)Read<Int8>(lhs) > (Double)Read<Double>(rhs);
                    case 16: return (Int32)Read<UInt8>(lhs) > (Int32)Read<Int8>(rhs);
                    case 17: return (Int32)Read<UInt8>(lhs) > (Int32)Read<UInt8>(rhs);
                    case 18: return (Int32)Read<UInt8>(lhs) > (Int32)Read<Int16>(rhs);
                    case 19: return (Int32)Read<UInt8>(lhs) > (Int32)Read<UInt16>(rhs);
                    case 20: return (Int32)Read<UInt8>(lhs) > (Int32)Read<Int32>(rhs);
                    case 21: return (UInt32)Read<UInt8>(lhs) > (UInt32)Read<UInt32>(rhs);
                    case 22: return (Int64)Read<UInt8>(lhs) > (Int64)Read<Int64>(rhs);
                    case 23: return (UInt64)Read<UInt8>(lhs) > (UInt64)Read<UInt64>(rhs);
                    case 24: return (Single)Read<UInt8>(lhs) > (Single)Read<Single>(rhs);
                    case 25: return (Double)Read<UInt8>(lhs) > (Double)Read<Double>(rhs);
                    case 32: return (Int32)Read<Int16>(lhs) > (Int32)Read<Int8>(rhs);
                    case 33: return (Int32)Read<Int16>(lhs) > (Int32)Read<UInt8>(rhs);
                    case 34: return (Int32)Read<Int16>(lhs) > (Int32)Read<Int16>(rhs);
                    case 35: return (Int32)Read<Int16>(lhs) > (Int32)Read<UInt16>(rhs);
                    case 36: return (Int32)Read<Int16>(lhs) > (Int32)Read<Int32>(rhs);
                    case 37: return (Int64)Read<Int16>(lhs) > (Int64)Read<UInt32>(rhs);
                    case 38: return (Int64)Read<Int16>(lhs) > (Int64)Read<Int64>(rhs);
                    case 40: return (Single)Read<Int16>(lhs) > (Single)Read<Single>(rhs);
                    case 41: return (Double)Read<Int16>(lhs) > (Double)Read<Double>(rhs);
                    case 48: return (Int32)Read<UInt16>(lhs) > (Int32)Read<Int8>(rhs);
                    case 49: return (Int32)Read<UInt16>(lhs) > (Int32)Read<UInt8>(rhs);
                    case 50: return (Int32)Read<UInt16>(lhs) > (Int32)Read<Int16>(rhs);
                    case 51: return (Int32)Read<UInt16>(lhs) > (Int32)Read<UInt16>(rhs);
                    case 52: return (Int32)Read<UInt16>(lhs) > (Int32)Read<Int32>(rhs);
                    case 53: return (UInt32)Read<UInt16>(lhs) > (UInt32)Read<UInt32>(rhs);
                    case 54: return (Int64)Read<UInt16>(lhs) > (Int64)Read<Int64>(rhs);
                    case 55: return (UInt64)Read<UInt16>(lhs) > (UInt64)Read<UInt64>(rhs);
                    case 56: return (Single)Read<UInt16>(lhs) > (Single)Read<Single>(rhs);
                    case 57: return (Double)Read<UInt16>(lhs) > (Double)Read<Double>(rhs);
                    case 64: return (Int32)Read<Int32>(lhs) > (Int32)Read<Int8>(rhs);
                    case 65: return (Int32)Read<Int32>(lhs) > (Int32)Read<UInt8>(rhs);
                    case 66: return (Int32)Read<Int32>(lhs) > (Int32)Read<Int16>(rhs);
                    case 67: return (Int32)Read<Int32>(lhs) > (Int32)Read<UInt16>(rhs);
                    case 68: return (Int32)Read<Int32>(lhs) > (Int32)Read<Int32>(rhs);
                    case 69: return (Int64)Read<Int32>(lhs) > (Int64)Read<UInt32>(rhs);
                    case 70: return (Int64)Read<Int32>(lhs) > (Int64)Read<Int64>(rhs);
                    case 72: return (Single)Read<Int32>(lhs) > (Single)Read<Single>(rhs);
                    case 73: return (Double)Read<Int32>(lhs) > (Double)Read<Double>(rhs);
                    case 80: return (Int64)Read<UInt32>(lhs) > (Int64)Read<Int8>(rhs);
                    case 81: return (UInt32)Read<UInt32>(lhs) > (UInt32)Read<UInt8>(rhs);
                    case 82: return (Int64)Read<UInt32>(lhs) > (Int64)Read<Int16>(rhs);
                    case 83: return (UInt32)Read<UInt32>(lhs) > (UInt32)Read<UInt16>(rhs);
                    case 84: return (Int64)Read<UInt32>(lhs) > (Int64)Read<Int32>(rhs);
                    case 85: return (UInt32)Read<UInt32>(lhs) > (UInt32)Read<UInt32>(rhs);
                    case 86: return (Int64)Read<UInt32>(lhs) > (Int64)Read<Int64>(rhs);
                    case 87: return (UInt64)Read<UInt32>(lhs) > (UInt64)Read<UInt64>(rhs);
                    case 88: return (Single)Read<UInt32>(lhs) > (Single)Read<Single>(rhs);
                    case 89: return (Double)Read<UInt32>(lhs) > (Double)Read<Double>(rhs);
                    case 96: return (Int64)Read<Int64>(lhs) > (Int64)Read<Int8>(rhs);
                    case 97: return (Int64)Read<Int64>(lhs) > (Int64)Read<UInt8>(rhs);
                    case 98: return (Int64)Read<Int64>(lhs) > (Int64)Read<Int16>(rhs);
                    case 99: return (Int64)Read<Int64>(lhs) > (Int64)Read<UInt16>(rhs);
                    case 100: return (Int64)Read<Int64>(lhs) > (Int64)Read<Int32>(rhs);
                    case 101: return (Int64)Read<Int64>(lhs) > (Int64)Read<UInt32>(rhs);
                    case 102: return (Int64)Read<Int64>(lhs) > (Int64)Read<Int64>(rhs);
                    case 104: return (Single)Read<Int64>(lhs) > (Single)Read<Single>(rhs);
                    case 105: return (Double)Read<Int64>(lhs) > (Double)Read<Double>(rhs);
                    case 113: return (UInt64)Read<UInt64>(lhs) > (UInt64)Read<UInt8>(rhs);
                    case 115: return (UInt64)Read<UInt64>(lhs) > (UInt64)Read<UInt16>(rhs);
                    case 117: return (UInt64)Read<UInt64>(lhs) > (UInt64)Read<UInt32>(rhs);
                    case 119: return (UInt64)Read<UInt64>(lhs) > (UInt64)Read<UInt64>(rhs);
                    case 120: return (Single)Read<UInt64>(lhs) > (Single)Read<Single>(rhs);
                    case 121: return (Double)Read<UInt64>(lhs) > (Double)Read<Double>(rhs);
                    case 128: return (Single)Read<Single>(lhs) > (Single)Read<Int8>(rhs);
                    case 129: return (Single)Read<Single>(lhs) > (Single)Read<UInt8>(rhs);
                    case 130: return (Single)Read<Single>(lhs) > (Single)Read<Int16>(rhs);
                    case 131: return (Single)Read<Single>(lhs) > (Single)Read<UInt16>(rhs);
                    case 132: return (Single)Read<Single>(lhs) > (Single)Read<Int32>(rhs);
                    case 133: return (Single)Read<Single>(lhs) > (Single)Read<UInt32>(rhs);
                    case 134: return (Single)Read<Single>(lhs) > (Single)Read<Int64>(rhs);
                    case 135: return (Single)Read<Single>(lhs) > (Single)Read<UInt64>(rhs);
                    case 136: return (Single)Read<Single>(lhs) > (Single)Read<Single>(rhs);
                    case 137: return (Double)Read<Single>(lhs) > (Double)Read<Double>(rhs);
                    case 144: return (Double)Read<Double>(lhs) > (Double)Read<Int8>(rhs);
                    case 145: return (Double)Read<Double>(lhs) > (Double)Read<UInt8>(rhs);
                    case 146: return (Double)Read<Double>(lhs) > (Double)Read<Int16>(rhs);
                    case 147: return (Double)Read<Double>(lhs) > (Double)Read<UInt16>(rhs);
                    case 148: return (Double)Read<Double>(lhs) > (Double)Read<Int32>(rhs);
                    case 149: return (Double)Read<Double>(lhs) > (Double)Read<UInt32>(rhs);
                    case 150: return (Double)Read<Double>(lhs) > (Double)Read<Int64>(rhs);
                    case 151: return (Double)Read<Double>(lhs) > (Double)Read<UInt64>(rhs);
                    case 152: return (Double)Read<Double>(lhs) > (Double)Read<Single>(rhs);
                    case 153: return (Double)Read<Double>(lhs) > (Double)Read<Double>(rhs);
                }
                return default;
            }
            private bool Cge()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                ConvertPointerToSizeType(ref destinationType);
                ConvertPointerToSizeType(ref operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: return (Int32)Read<Int8>(lhs) >= (Int32)Read<Int8>(rhs);
                    case 1: return (Int32)Read<Int8>(lhs) >= (Int32)Read<UInt8>(rhs);
                    case 2: return (Int32)Read<Int8>(lhs) >= (Int32)Read<Int16>(rhs);
                    case 3: return (Int32)Read<Int8>(lhs) >= (Int32)Read<UInt16>(rhs);
                    case 4: return (Int32)Read<Int8>(lhs) >= (Int32)Read<Int32>(rhs);
                    case 5: return (Int64)Read<Int8>(lhs) >= (Int64)Read<UInt32>(rhs);
                    case 6: return (Int64)Read<Int8>(lhs) >= (Int64)Read<Int64>(rhs);
                    case 8: return (Single)Read<Int8>(lhs) >= (Single)Read<Single>(rhs);
                    case 9: return (Double)Read<Int8>(lhs) >= (Double)Read<Double>(rhs);
                    case 16: return (Int32)Read<UInt8>(lhs) >= (Int32)Read<Int8>(rhs);
                    case 17: return (Int32)Read<UInt8>(lhs) >= (Int32)Read<UInt8>(rhs);
                    case 18: return (Int32)Read<UInt8>(lhs) >= (Int32)Read<Int16>(rhs);
                    case 19: return (Int32)Read<UInt8>(lhs) >= (Int32)Read<UInt16>(rhs);
                    case 20: return (Int32)Read<UInt8>(lhs) >= (Int32)Read<Int32>(rhs);
                    case 21: return (UInt32)Read<UInt8>(lhs) >= (UInt32)Read<UInt32>(rhs);
                    case 22: return (Int64)Read<UInt8>(lhs) >= (Int64)Read<Int64>(rhs);
                    case 23: return (UInt64)Read<UInt8>(lhs) >= (UInt64)Read<UInt64>(rhs);
                    case 24: return (Single)Read<UInt8>(lhs) >= (Single)Read<Single>(rhs);
                    case 25: return (Double)Read<UInt8>(lhs) >= (Double)Read<Double>(rhs);
                    case 32: return (Int32)Read<Int16>(lhs) >= (Int32)Read<Int8>(rhs);
                    case 33: return (Int32)Read<Int16>(lhs) >= (Int32)Read<UInt8>(rhs);
                    case 34: return (Int32)Read<Int16>(lhs) >= (Int32)Read<Int16>(rhs);
                    case 35: return (Int32)Read<Int16>(lhs) >= (Int32)Read<UInt16>(rhs);
                    case 36: return (Int32)Read<Int16>(lhs) >= (Int32)Read<Int32>(rhs);
                    case 37: return (Int64)Read<Int16>(lhs) >= (Int64)Read<UInt32>(rhs);
                    case 38: return (Int64)Read<Int16>(lhs) >= (Int64)Read<Int64>(rhs);
                    case 40: return (Single)Read<Int16>(lhs) >= (Single)Read<Single>(rhs);
                    case 41: return (Double)Read<Int16>(lhs) >= (Double)Read<Double>(rhs);
                    case 48: return (Int32)Read<UInt16>(lhs) >= (Int32)Read<Int8>(rhs);
                    case 49: return (Int32)Read<UInt16>(lhs) >= (Int32)Read<UInt8>(rhs);
                    case 50: return (Int32)Read<UInt16>(lhs) >= (Int32)Read<Int16>(rhs);
                    case 51: return (Int32)Read<UInt16>(lhs) >= (Int32)Read<UInt16>(rhs);
                    case 52: return (Int32)Read<UInt16>(lhs) >= (Int32)Read<Int32>(rhs);
                    case 53: return (UInt32)Read<UInt16>(lhs) >= (UInt32)Read<UInt32>(rhs);
                    case 54: return (Int64)Read<UInt16>(lhs) >= (Int64)Read<Int64>(rhs);
                    case 55: return (UInt64)Read<UInt16>(lhs) >= (UInt64)Read<UInt64>(rhs);
                    case 56: return (Single)Read<UInt16>(lhs) >= (Single)Read<Single>(rhs);
                    case 57: return (Double)Read<UInt16>(lhs) >= (Double)Read<Double>(rhs);
                    case 64: return (Int32)Read<Int32>(lhs) >= (Int32)Read<Int8>(rhs);
                    case 65: return (Int32)Read<Int32>(lhs) >= (Int32)Read<UInt8>(rhs);
                    case 66: return (Int32)Read<Int32>(lhs) >= (Int32)Read<Int16>(rhs);
                    case 67: return (Int32)Read<Int32>(lhs) >= (Int32)Read<UInt16>(rhs);
                    case 68: return (Int32)Read<Int32>(lhs) >= (Int32)Read<Int32>(rhs);
                    case 69: return (Int64)Read<Int32>(lhs) >= (Int64)Read<UInt32>(rhs);
                    case 70: return (Int64)Read<Int32>(lhs) >= (Int64)Read<Int64>(rhs);
                    case 72: return (Single)Read<Int32>(lhs) >= (Single)Read<Single>(rhs);
                    case 73: return (Double)Read<Int32>(lhs) >= (Double)Read<Double>(rhs);
                    case 80: return (Int64)Read<UInt32>(lhs) >= (Int64)Read<Int8>(rhs);
                    case 81: return (UInt32)Read<UInt32>(lhs) >= (UInt32)Read<UInt8>(rhs);
                    case 82: return (Int64)Read<UInt32>(lhs) >= (Int64)Read<Int16>(rhs);
                    case 83: return (UInt32)Read<UInt32>(lhs) >= (UInt32)Read<UInt16>(rhs);
                    case 84: return (Int64)Read<UInt32>(lhs) >= (Int64)Read<Int32>(rhs);
                    case 85: return (UInt32)Read<UInt32>(lhs) >= (UInt32)Read<UInt32>(rhs);
                    case 86: return (Int64)Read<UInt32>(lhs) >= (Int64)Read<Int64>(rhs);
                    case 87: return (UInt64)Read<UInt32>(lhs) >= (UInt64)Read<UInt64>(rhs);
                    case 88: return (Single)Read<UInt32>(lhs) >= (Single)Read<Single>(rhs);
                    case 89: return (Double)Read<UInt32>(lhs) >= (Double)Read<Double>(rhs);
                    case 96: return (Int64)Read<Int64>(lhs) >= (Int64)Read<Int8>(rhs);
                    case 97: return (Int64)Read<Int64>(lhs) >= (Int64)Read<UInt8>(rhs);
                    case 98: return (Int64)Read<Int64>(lhs) >= (Int64)Read<Int16>(rhs);
                    case 99: return (Int64)Read<Int64>(lhs) >= (Int64)Read<UInt16>(rhs);
                    case 100: return (Int64)Read<Int64>(lhs) >= (Int64)Read<Int32>(rhs);
                    case 101: return (Int64)Read<Int64>(lhs) >= (Int64)Read<UInt32>(rhs);
                    case 102: return (Int64)Read<Int64>(lhs) >= (Int64)Read<Int64>(rhs);
                    case 104: return (Single)Read<Int64>(lhs) >= (Single)Read<Single>(rhs);
                    case 105: return (Double)Read<Int64>(lhs) >= (Double)Read<Double>(rhs);
                    case 113: return (UInt64)Read<UInt64>(lhs) >= (UInt64)Read<UInt8>(rhs);
                    case 115: return (UInt64)Read<UInt64>(lhs) >= (UInt64)Read<UInt16>(rhs);
                    case 117: return (UInt64)Read<UInt64>(lhs) >= (UInt64)Read<UInt32>(rhs);
                    case 119: return (UInt64)Read<UInt64>(lhs) >= (UInt64)Read<UInt64>(rhs);
                    case 120: return (Single)Read<UInt64>(lhs) >= (Single)Read<Single>(rhs);
                    case 121: return (Double)Read<UInt64>(lhs) >= (Double)Read<Double>(rhs);
                    case 128: return (Single)Read<Single>(lhs) >= (Single)Read<Int8>(rhs);
                    case 129: return (Single)Read<Single>(lhs) >= (Single)Read<UInt8>(rhs);
                    case 130: return (Single)Read<Single>(lhs) >= (Single)Read<Int16>(rhs);
                    case 131: return (Single)Read<Single>(lhs) >= (Single)Read<UInt16>(rhs);
                    case 132: return (Single)Read<Single>(lhs) >= (Single)Read<Int32>(rhs);
                    case 133: return (Single)Read<Single>(lhs) >= (Single)Read<UInt32>(rhs);
                    case 134: return (Single)Read<Single>(lhs) >= (Single)Read<Int64>(rhs);
                    case 135: return (Single)Read<Single>(lhs) >= (Single)Read<UInt64>(rhs);
                    case 136: return (Single)Read<Single>(lhs) >= (Single)Read<Single>(rhs);
                    case 137: return (Double)Read<Single>(lhs) >= (Double)Read<Double>(rhs);
                    case 144: return (Double)Read<Double>(lhs) >= (Double)Read<Int8>(rhs);
                    case 145: return (Double)Read<Double>(lhs) >= (Double)Read<UInt8>(rhs);
                    case 146: return (Double)Read<Double>(lhs) >= (Double)Read<Int16>(rhs);
                    case 147: return (Double)Read<Double>(lhs) >= (Double)Read<UInt16>(rhs);
                    case 148: return (Double)Read<Double>(lhs) >= (Double)Read<Int32>(rhs);
                    case 149: return (Double)Read<Double>(lhs) >= (Double)Read<UInt32>(rhs);
                    case 150: return (Double)Read<Double>(lhs) >= (Double)Read<Int64>(rhs);
                    case 151: return (Double)Read<Double>(lhs) >= (Double)Read<UInt64>(rhs);
                    case 152: return (Double)Read<Double>(lhs) >= (Double)Read<Single>(rhs);
                    case 153: return (Double)Read<Double>(lhs) >= (Double)Read<Double>(rhs);
                }
                return default;
            }
            private bool Clt()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                ConvertPointerToSizeType(ref destinationType);
                ConvertPointerToSizeType(ref operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: return (Int32)Read<Int8>(lhs) < (Int32)Read<Int8>(rhs);
                    case 1: return (Int32)Read<Int8>(lhs) < (Int32)Read<UInt8>(rhs);
                    case 2: return (Int32)Read<Int8>(lhs) < (Int32)Read<Int16>(rhs);
                    case 3: return (Int32)Read<Int8>(lhs) < (Int32)Read<UInt16>(rhs);
                    case 4: return (Int32)Read<Int8>(lhs) < (Int32)Read<Int32>(rhs);
                    case 5: return (Int64)Read<Int8>(lhs) < (Int64)Read<UInt32>(rhs);
                    case 6: return (Int64)Read<Int8>(lhs) < (Int64)Read<Int64>(rhs);
                    case 8: return (Single)Read<Int8>(lhs) < (Single)Read<Single>(rhs);
                    case 9: return (Double)Read<Int8>(lhs) < (Double)Read<Double>(rhs);
                    case 16: return (Int32)Read<UInt8>(lhs) < (Int32)Read<Int8>(rhs);
                    case 17: return (Int32)Read<UInt8>(lhs) < (Int32)Read<UInt8>(rhs);
                    case 18: return (Int32)Read<UInt8>(lhs) < (Int32)Read<Int16>(rhs);
                    case 19: return (Int32)Read<UInt8>(lhs) < (Int32)Read<UInt16>(rhs);
                    case 20: return (Int32)Read<UInt8>(lhs) < (Int32)Read<Int32>(rhs);
                    case 21: return (UInt32)Read<UInt8>(lhs) < (UInt32)Read<UInt32>(rhs);
                    case 22: return (Int64)Read<UInt8>(lhs) < (Int64)Read<Int64>(rhs);
                    case 23: return (UInt64)Read<UInt8>(lhs) < (UInt64)Read<UInt64>(rhs);
                    case 24: return (Single)Read<UInt8>(lhs) < (Single)Read<Single>(rhs);
                    case 25: return (Double)Read<UInt8>(lhs) < (Double)Read<Double>(rhs);
                    case 32: return (Int32)Read<Int16>(lhs) < (Int32)Read<Int8>(rhs);
                    case 33: return (Int32)Read<Int16>(lhs) < (Int32)Read<UInt8>(rhs);
                    case 34: return (Int32)Read<Int16>(lhs) < (Int32)Read<Int16>(rhs);
                    case 35: return (Int32)Read<Int16>(lhs) < (Int32)Read<UInt16>(rhs);
                    case 36: return (Int32)Read<Int16>(lhs) < (Int32)Read<Int32>(rhs);
                    case 37: return (Int64)Read<Int16>(lhs) < (Int64)Read<UInt32>(rhs);
                    case 38: return (Int64)Read<Int16>(lhs) < (Int64)Read<Int64>(rhs);
                    case 40: return (Single)Read<Int16>(lhs) < (Single)Read<Single>(rhs);
                    case 41: return (Double)Read<Int16>(lhs) < (Double)Read<Double>(rhs);
                    case 48: return (Int32)Read<UInt16>(lhs) < (Int32)Read<Int8>(rhs);
                    case 49: return (Int32)Read<UInt16>(lhs) < (Int32)Read<UInt8>(rhs);
                    case 50: return (Int32)Read<UInt16>(lhs) < (Int32)Read<Int16>(rhs);
                    case 51: return (Int32)Read<UInt16>(lhs) < (Int32)Read<UInt16>(rhs);
                    case 52: return (Int32)Read<UInt16>(lhs) < (Int32)Read<Int32>(rhs);
                    case 53: return (UInt32)Read<UInt16>(lhs) < (UInt32)Read<UInt32>(rhs);
                    case 54: return (Int64)Read<UInt16>(lhs) < (Int64)Read<Int64>(rhs);
                    case 55: return (UInt64)Read<UInt16>(lhs) < (UInt64)Read<UInt64>(rhs);
                    case 56: return (Single)Read<UInt16>(lhs) < (Single)Read<Single>(rhs);
                    case 57: return (Double)Read<UInt16>(lhs) < (Double)Read<Double>(rhs);
                    case 64: return (Int32)Read<Int32>(lhs) < (Int32)Read<Int8>(rhs);
                    case 65: return (Int32)Read<Int32>(lhs) < (Int32)Read<UInt8>(rhs);
                    case 66: return (Int32)Read<Int32>(lhs) < (Int32)Read<Int16>(rhs);
                    case 67: return (Int32)Read<Int32>(lhs) < (Int32)Read<UInt16>(rhs);
                    case 68: return (Int32)Read<Int32>(lhs) < (Int32)Read<Int32>(rhs);
                    case 69: return (Int64)Read<Int32>(lhs) < (Int64)Read<UInt32>(rhs);
                    case 70: return (Int64)Read<Int32>(lhs) < (Int64)Read<Int64>(rhs);
                    case 72: return (Single)Read<Int32>(lhs) < (Single)Read<Single>(rhs);
                    case 73: return (Double)Read<Int32>(lhs) < (Double)Read<Double>(rhs);
                    case 80: return (Int64)Read<UInt32>(lhs) < (Int64)Read<Int8>(rhs);
                    case 81: return (UInt32)Read<UInt32>(lhs) < (UInt32)Read<UInt8>(rhs);
                    case 82: return (Int64)Read<UInt32>(lhs) < (Int64)Read<Int16>(rhs);
                    case 83: return (UInt32)Read<UInt32>(lhs) < (UInt32)Read<UInt16>(rhs);
                    case 84: return (Int64)Read<UInt32>(lhs) < (Int64)Read<Int32>(rhs);
                    case 85: return (UInt32)Read<UInt32>(lhs) < (UInt32)Read<UInt32>(rhs);
                    case 86: return (Int64)Read<UInt32>(lhs) < (Int64)Read<Int64>(rhs);
                    case 87: return (UInt64)Read<UInt32>(lhs) < (UInt64)Read<UInt64>(rhs);
                    case 88: return (Single)Read<UInt32>(lhs) < (Single)Read<Single>(rhs);
                    case 89: return (Double)Read<UInt32>(lhs) < (Double)Read<Double>(rhs);
                    case 96: return (Int64)Read<Int64>(lhs) < (Int64)Read<Int8>(rhs);
                    case 97: return (Int64)Read<Int64>(lhs) < (Int64)Read<UInt8>(rhs);
                    case 98: return (Int64)Read<Int64>(lhs) < (Int64)Read<Int16>(rhs);
                    case 99: return (Int64)Read<Int64>(lhs) < (Int64)Read<UInt16>(rhs);
                    case 100: return (Int64)Read<Int64>(lhs) < (Int64)Read<Int32>(rhs);
                    case 101: return (Int64)Read<Int64>(lhs) < (Int64)Read<UInt32>(rhs);
                    case 102: return (Int64)Read<Int64>(lhs) < (Int64)Read<Int64>(rhs);
                    case 104: return (Single)Read<Int64>(lhs) < (Single)Read<Single>(rhs);
                    case 105: return (Double)Read<Int64>(lhs) < (Double)Read<Double>(rhs);
                    case 113: return (UInt64)Read<UInt64>(lhs) < (UInt64)Read<UInt8>(rhs);
                    case 115: return (UInt64)Read<UInt64>(lhs) < (UInt64)Read<UInt16>(rhs);
                    case 117: return (UInt64)Read<UInt64>(lhs) < (UInt64)Read<UInt32>(rhs);
                    case 119: return (UInt64)Read<UInt64>(lhs) < (UInt64)Read<UInt64>(rhs);
                    case 120: return (Single)Read<UInt64>(lhs) < (Single)Read<Single>(rhs);
                    case 121: return (Double)Read<UInt64>(lhs) < (Double)Read<Double>(rhs);
                    case 128: return (Single)Read<Single>(lhs) < (Single)Read<Int8>(rhs);
                    case 129: return (Single)Read<Single>(lhs) < (Single)Read<UInt8>(rhs);
                    case 130: return (Single)Read<Single>(lhs) < (Single)Read<Int16>(rhs);
                    case 131: return (Single)Read<Single>(lhs) < (Single)Read<UInt16>(rhs);
                    case 132: return (Single)Read<Single>(lhs) < (Single)Read<Int32>(rhs);
                    case 133: return (Single)Read<Single>(lhs) < (Single)Read<UInt32>(rhs);
                    case 134: return (Single)Read<Single>(lhs) < (Single)Read<Int64>(rhs);
                    case 135: return (Single)Read<Single>(lhs) < (Single)Read<UInt64>(rhs);
                    case 136: return (Single)Read<Single>(lhs) < (Single)Read<Single>(rhs);
                    case 137: return (Double)Read<Single>(lhs) < (Double)Read<Double>(rhs);
                    case 144: return (Double)Read<Double>(lhs) < (Double)Read<Int8>(rhs);
                    case 145: return (Double)Read<Double>(lhs) < (Double)Read<UInt8>(rhs);
                    case 146: return (Double)Read<Double>(lhs) < (Double)Read<Int16>(rhs);
                    case 147: return (Double)Read<Double>(lhs) < (Double)Read<UInt16>(rhs);
                    case 148: return (Double)Read<Double>(lhs) < (Double)Read<Int32>(rhs);
                    case 149: return (Double)Read<Double>(lhs) < (Double)Read<UInt32>(rhs);
                    case 150: return (Double)Read<Double>(lhs) < (Double)Read<Int64>(rhs);
                    case 151: return (Double)Read<Double>(lhs) < (Double)Read<UInt64>(rhs);
                    case 152: return (Double)Read<Double>(lhs) < (Double)Read<Single>(rhs);
                    case 153: return (Double)Read<Double>(lhs) < (Double)Read<Double>(rhs);
                }
                return default;
            }
            private bool Cle()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);
                byte* rhs = ReadArgument(out TypeIndex operandType);

                ConvertPointerToSizeType(ref destinationType);
                ConvertPointerToSizeType(ref operandType);

                switch (((int)destinationType << 4) | ((int)operandType))
                {
                    case 0: return (Int32)Read<Int8>(lhs) <= (Int32)Read<Int8>(rhs);
                    case 1: return (Int32)Read<Int8>(lhs) <= (Int32)Read<UInt8>(rhs);
                    case 2: return (Int32)Read<Int8>(lhs) <= (Int32)Read<Int16>(rhs);
                    case 3: return (Int32)Read<Int8>(lhs) <= (Int32)Read<UInt16>(rhs);
                    case 4: return (Int32)Read<Int8>(lhs) <= (Int32)Read<Int32>(rhs);
                    case 5: return (Int64)Read<Int8>(lhs) <= (Int64)Read<UInt32>(rhs);
                    case 6: return (Int64)Read<Int8>(lhs) <= (Int64)Read<Int64>(rhs);
                    case 8: return (Single)Read<Int8>(lhs) <= (Single)Read<Single>(rhs);
                    case 9: return (Double)Read<Int8>(lhs) <= (Double)Read<Double>(rhs);
                    case 16: return (Int32)Read<UInt8>(lhs) <= (Int32)Read<Int8>(rhs);
                    case 17: return (Int32)Read<UInt8>(lhs) <= (Int32)Read<UInt8>(rhs);
                    case 18: return (Int32)Read<UInt8>(lhs) <= (Int32)Read<Int16>(rhs);
                    case 19: return (Int32)Read<UInt8>(lhs) <= (Int32)Read<UInt16>(rhs);
                    case 20: return (Int32)Read<UInt8>(lhs) <= (Int32)Read<Int32>(rhs);
                    case 21: return (UInt32)Read<UInt8>(lhs) <= (UInt32)Read<UInt32>(rhs);
                    case 22: return (Int64)Read<UInt8>(lhs) <= (Int64)Read<Int64>(rhs);
                    case 23: return (UInt64)Read<UInt8>(lhs) <= (UInt64)Read<UInt64>(rhs);
                    case 24: return (Single)Read<UInt8>(lhs) <= (Single)Read<Single>(rhs);
                    case 25: return (Double)Read<UInt8>(lhs) <= (Double)Read<Double>(rhs);
                    case 32: return (Int32)Read<Int16>(lhs) <= (Int32)Read<Int8>(rhs);
                    case 33: return (Int32)Read<Int16>(lhs) <= (Int32)Read<UInt8>(rhs);
                    case 34: return (Int32)Read<Int16>(lhs) <= (Int32)Read<Int16>(rhs);
                    case 35: return (Int32)Read<Int16>(lhs) <= (Int32)Read<UInt16>(rhs);
                    case 36: return (Int32)Read<Int16>(lhs) <= (Int32)Read<Int32>(rhs);
                    case 37: return (Int64)Read<Int16>(lhs) <= (Int64)Read<UInt32>(rhs);
                    case 38: return (Int64)Read<Int16>(lhs) <= (Int64)Read<Int64>(rhs);
                    case 40: return (Single)Read<Int16>(lhs) <= (Single)Read<Single>(rhs);
                    case 41: return (Double)Read<Int16>(lhs) <= (Double)Read<Double>(rhs);
                    case 48: return (Int32)Read<UInt16>(lhs) <= (Int32)Read<Int8>(rhs);
                    case 49: return (Int32)Read<UInt16>(lhs) <= (Int32)Read<UInt8>(rhs);
                    case 50: return (Int32)Read<UInt16>(lhs) <= (Int32)Read<Int16>(rhs);
                    case 51: return (Int32)Read<UInt16>(lhs) <= (Int32)Read<UInt16>(rhs);
                    case 52: return (Int32)Read<UInt16>(lhs) <= (Int32)Read<Int32>(rhs);
                    case 53: return (UInt32)Read<UInt16>(lhs) <= (UInt32)Read<UInt32>(rhs);
                    case 54: return (Int64)Read<UInt16>(lhs) <= (Int64)Read<Int64>(rhs);
                    case 55: return (UInt64)Read<UInt16>(lhs) <= (UInt64)Read<UInt64>(rhs);
                    case 56: return (Single)Read<UInt16>(lhs) <= (Single)Read<Single>(rhs);
                    case 57: return (Double)Read<UInt16>(lhs) <= (Double)Read<Double>(rhs);
                    case 64: return (Int32)Read<Int32>(lhs) <= (Int32)Read<Int8>(rhs);
                    case 65: return (Int32)Read<Int32>(lhs) <= (Int32)Read<UInt8>(rhs);
                    case 66: return (Int32)Read<Int32>(lhs) <= (Int32)Read<Int16>(rhs);
                    case 67: return (Int32)Read<Int32>(lhs) <= (Int32)Read<UInt16>(rhs);
                    case 68: return (Int32)Read<Int32>(lhs) <= (Int32)Read<Int32>(rhs);
                    case 69: return (Int64)Read<Int32>(lhs) <= (Int64)Read<UInt32>(rhs);
                    case 70: return (Int64)Read<Int32>(lhs) <= (Int64)Read<Int64>(rhs);
                    case 72: return (Single)Read<Int32>(lhs) <= (Single)Read<Single>(rhs);
                    case 73: return (Double)Read<Int32>(lhs) <= (Double)Read<Double>(rhs);
                    case 80: return (Int64)Read<UInt32>(lhs) <= (Int64)Read<Int8>(rhs);
                    case 81: return (UInt32)Read<UInt32>(lhs) <= (UInt32)Read<UInt8>(rhs);
                    case 82: return (Int64)Read<UInt32>(lhs) <= (Int64)Read<Int16>(rhs);
                    case 83: return (UInt32)Read<UInt32>(lhs) <= (UInt32)Read<UInt16>(rhs);
                    case 84: return (Int64)Read<UInt32>(lhs) <= (Int64)Read<Int32>(rhs);
                    case 85: return (UInt32)Read<UInt32>(lhs) <= (UInt32)Read<UInt32>(rhs);
                    case 86: return (Int64)Read<UInt32>(lhs) <= (Int64)Read<Int64>(rhs);
                    case 87: return (UInt64)Read<UInt32>(lhs) <= (UInt64)Read<UInt64>(rhs);
                    case 88: return (Single)Read<UInt32>(lhs) <= (Single)Read<Single>(rhs);
                    case 89: return (Double)Read<UInt32>(lhs) <= (Double)Read<Double>(rhs);
                    case 96: return (Int64)Read<Int64>(lhs) <= (Int64)Read<Int8>(rhs);
                    case 97: return (Int64)Read<Int64>(lhs) <= (Int64)Read<UInt8>(rhs);
                    case 98: return (Int64)Read<Int64>(lhs) <= (Int64)Read<Int16>(rhs);
                    case 99: return (Int64)Read<Int64>(lhs) <= (Int64)Read<UInt16>(rhs);
                    case 100: return (Int64)Read<Int64>(lhs) <= (Int64)Read<Int32>(rhs);
                    case 101: return (Int64)Read<Int64>(lhs) <= (Int64)Read<UInt32>(rhs);
                    case 102: return (Int64)Read<Int64>(lhs) <= (Int64)Read<Int64>(rhs);
                    case 104: return (Single)Read<Int64>(lhs) <= (Single)Read<Single>(rhs);
                    case 105: return (Double)Read<Int64>(lhs) <= (Double)Read<Double>(rhs);
                    case 113: return (UInt64)Read<UInt64>(lhs) <= (UInt64)Read<UInt8>(rhs);
                    case 115: return (UInt64)Read<UInt64>(lhs) <= (UInt64)Read<UInt16>(rhs);
                    case 117: return (UInt64)Read<UInt64>(lhs) <= (UInt64)Read<UInt32>(rhs);
                    case 119: return (UInt64)Read<UInt64>(lhs) <= (UInt64)Read<UInt64>(rhs);
                    case 120: return (Single)Read<UInt64>(lhs) <= (Single)Read<Single>(rhs);
                    case 121: return (Double)Read<UInt64>(lhs) <= (Double)Read<Double>(rhs);
                    case 128: return (Single)Read<Single>(lhs) <= (Single)Read<Int8>(rhs);
                    case 129: return (Single)Read<Single>(lhs) <= (Single)Read<UInt8>(rhs);
                    case 130: return (Single)Read<Single>(lhs) <= (Single)Read<Int16>(rhs);
                    case 131: return (Single)Read<Single>(lhs) <= (Single)Read<UInt16>(rhs);
                    case 132: return (Single)Read<Single>(lhs) <= (Single)Read<Int32>(rhs);
                    case 133: return (Single)Read<Single>(lhs) <= (Single)Read<UInt32>(rhs);
                    case 134: return (Single)Read<Single>(lhs) <= (Single)Read<Int64>(rhs);
                    case 135: return (Single)Read<Single>(lhs) <= (Single)Read<UInt64>(rhs);
                    case 136: return (Single)Read<Single>(lhs) <= (Single)Read<Single>(rhs);
                    case 137: return (Double)Read<Single>(lhs) <= (Double)Read<Double>(rhs);
                    case 144: return (Double)Read<Double>(lhs) <= (Double)Read<Int8>(rhs);
                    case 145: return (Double)Read<Double>(lhs) <= (Double)Read<UInt8>(rhs);
                    case 146: return (Double)Read<Double>(lhs) <= (Double)Read<Int16>(rhs);
                    case 147: return (Double)Read<Double>(lhs) <= (Double)Read<UInt16>(rhs);
                    case 148: return (Double)Read<Double>(lhs) <= (Double)Read<Int32>(rhs);
                    case 149: return (Double)Read<Double>(lhs) <= (Double)Read<UInt32>(rhs);
                    case 150: return (Double)Read<Double>(lhs) <= (Double)Read<Int64>(rhs);
                    case 151: return (Double)Read<Double>(lhs) <= (Double)Read<UInt64>(rhs);
                    case 152: return (Double)Read<Double>(lhs) <= (Double)Read<Single>(rhs);
                    case 153: return (Double)Read<Double>(lhs) <= (Double)Read<Double>(rhs);
                }
                return default;
            }
            private bool Cze()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);

                ConvertPointerToSizeType(ref destinationType);

                switch ((int)destinationType)
                {
                    case 0: return Read<Int8>(lhs) == 0;
                    case 1: return Read<UInt8>(lhs) == 0;
                    case 2: return Read<Int16>(lhs) == 0;
                    case 3: return Read<UInt16>(lhs) == 0;
                    case 4: return Read<Int32>(lhs) == 0;
                    case 5: return Read<UInt32>(lhs) == 0;
                    case 6: return Read<Int64>(lhs) == 0;
                    case 7: return Read<UInt64>(lhs) == 0;
                    case 8: return Read<Single>(lhs) == 0;
                    case 9: return Read<Double>(lhs) == 0;
                }
                return default;
            }
            private bool Cnz()
            {
                byte* lhs = ReadArgument(out TypeIndex destinationType);

                ConvertPointerToSizeType(ref destinationType);

                switch ((int)destinationType)
                {
                    case 0: return Read<Int8>(lhs) != 0;
                    case 1: return Read<UInt8>(lhs) != 0;
                    case 2: return Read<Int16>(lhs) != 0;
                    case 3: return Read<UInt16>(lhs) != 0;
                    case 4: return Read<Int32>(lhs) != 0;
                    case 5: return Read<UInt32>(lhs) != 0;
                    case 6: return Read<Int64>(lhs) != 0;
                    case 7: return Read<UInt64>(lhs) != 0;
                    case 8: return Read<Single>(lhs) != 0;
                    case 9: return Read<Double>(lhs) != 0;
                }
                return default;
            }

            private void Dump()
            {
                byte* addr = ReadArgument(out TypeIndex argumentType);

                ref Type type = ref assemblyData->types[(int)argumentType];

                static void WriteNameRecursive(AssemblyData* assemblyData, in Type type)
                {
                    TypeFlagsMask flags = type.flags;
                    if (flags.IsPointerType)
                    {
                        ref Type underlyingType = ref assemblyData->types[(int)type.generatedTypeInfo.pointerInfo.underlyingType];
                        WriteNameRecursive(assemblyData, underlyingType);
                        Console.Write('*');
                    }
                    else if (flags.IsArrayType)
                    {
                        ref Type underlyingType = ref assemblyData->types[(int)type.generatedTypeInfo.arrayInfo.underlyingType];
                        nuint arraySize = type.generatedTypeInfo.arrayInfo.arraySize;
                        WriteNameRecursive(assemblyData, underlyingType);
                        Console.Write($"[{arraySize}]");
                    }
                    else if (flags.IsSignatureType)
                    {
                        ref Signature signature = ref assemblyData->signatures[(int)type.generatedTypeInfo.signatureInfo.signatureIndex];
                        WriteNameRecursive(assemblyData, assemblyData->types[(int)signature.returnType]);
                        if (signature.parameters.Length > 0)
                        {
                            Console.Write('(');
                            for (int i = 0; i < signature.parameters.Length; i++)
                            {
                                if (i != 0) Console.Write(", ");
                                WriteNameRecursive(assemblyData, assemblyData->types[(int)signature.parameters[i].type]);
                            }
                            Console.Write(")*");
                        }
                        else
                        {
                            Console.Write("()*");
                        }
                    }
                    else
                    {
                        Console.Write(assemblyData->GetString(type.identifier));
                    }
                }

                static void DumpRecursive(AssemblyData* assemblyData, byte* addr, ref Type type, ref int count)
                {
                    if (count == 0)
                    {
                        WriteNameRecursive(assemblyData, type);
                        Console.Write(' ');
                    }
                    count++;
                    switch (type.index)
                    {
                        case TypeIndex.Int8: Console.Write(Read<sbyte>(addr)); break;
                        case TypeIndex.UInt8: Console.Write(Read<byte>(addr)); break;
                        case TypeIndex.Int16: Console.Write(Read<short>(addr)); break;
                        case TypeIndex.UInt16: Console.Write(Read<ushort>(addr)); break;
                        case TypeIndex.Int32: Console.Write(Read<int>(addr)); break;
                        case TypeIndex.UInt32: Console.Write(Read<uint>(addr)); break;
                        case TypeIndex.Int64: Console.Write(Read<long>(addr)); break;
                        case TypeIndex.UInt64: Console.Write(Read<ulong>(addr)); break;
                        case TypeIndex.Float: Console.Write(Read<float>(addr).ToString("G9", CultureInfo.InvariantCulture)); break;
                        case TypeIndex.Double: Console.Write(Read<double>(addr).ToString("G17", CultureInfo.InvariantCulture)); break;

                        default:
                        {
                            TypeFlagsMask flags = type.flags;
                            if (flags.IsPointerType)
                            {
                                IntPtr val = Read<IntPtr>(addr);
                                if (val == IntPtr.Zero)
                                {
                                    Console.Write("null");
                                }
                                else
                                {
                                    Console.Write($"0x{val:x}");
                                }
                            }
                            else if (flags.IsArrayType)
                            {
                                ref Type underlyingType = ref assemblyData->types[(int)type.generatedTypeInfo.arrayInfo.underlyingType];
                                nuint arraySize = type.generatedTypeInfo.arrayInfo.arraySize;
                                Console.Write("{");
                                for (nuint i = 0; i < arraySize; i++)
                                {
                                    Console.Write(i == 0 ? " " : ", ");
                                    if (count > 32)
                                    {
                                        Console.Write("...");
                                        break;
                                    }
                                    DumpRecursive(assemblyData, addr + underlyingType.size * i, ref underlyingType, ref count);
                                }
                                Console.Write(" }");
                            }
                            else if (flags.IsSignatureType)
                            {
                                IntPtr value = Read<IntPtr>(addr);
                                if (value == 0)
                                {
                                    Console.Write("null");
                                }
                                else
                                {
                                    FunctionIndex functionIndex = assemblyData->DecodeFunctionAddress(value);
                                    if ((int)functionIndex >= assemblyData->functions.Length)
                                    {
                                        Console.Write($"0x{value:X} (invalid)");
                                    }
                                    else
                                    {
                                        Console.Write($"&{assemblyData->GetString(assemblyData->functions[(int)functionIndex].identifier)}");
                                    }
                                }
                            }
                            else
                            {
                                Console.Write("{");
                                for (int i = 0; i < type.fields.Length; i++)
                                {
                                    Console.Write(i == 0 ? " " : ", ");
                                    if (count > 32)
                                    {
                                        Console.Write("...");
                                        break;
                                    }
                                    ref Type fieldType = ref assemblyData->types[(int)type.fields[i].type];
                                    WriteNameRecursive(assemblyData, fieldType);
                                    Console.Write($" {assemblyData->GetString(type.fields[i].identifier)}: ");
                                    DumpRecursive(assemblyData, addr + type.fields[i].offset, ref fieldType, ref count);
                                }
                                Console.Write(" }");
                            }
                        }
                        break;
                    }
                }

                int count = 0;
                DumpRecursive(assemblyData, addr, ref type, ref count);
                Console.WriteLine();
            }
        }

        public static int Execute(PropaneAssembly assembly, PropaneRuntimeLibrary? runtimeLibrary = null, HostAllocator? allocator = null)
        {
            ReadOnlySpan<byte> assemblyData = assembly.GetData();

            AssemblyData.ValidateData(assemblyData, runtimeLibrary);

            return new VM(assemblyData, runtimeLibrary, allocator).Result;
        }
    }
}