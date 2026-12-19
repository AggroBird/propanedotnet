using PropaneDotNet.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PropaneDotNet.Toolchain
{
    internal interface IIntermediateDeclaration
    {

    }

    internal interface IIntermediateDeclaration<T> : IIntermediateDeclaration where T : IIntermediateDefinition
    {
        T CreateDefinition();
        T CopyDefinition(in T definition);
        bool TryGetDefinition([NotNullWhen(true)] out T? definition);
        T GetDefinitionSafe();
    }

    internal interface IIntermediateDefinition
    {

    }

    internal struct ValidatedArgument(PackedHeader header)
    {
        public static implicit operator ValidatedArgument(Constant constant)
        {
            ValidatedArgument result = new(new PackedHeader(ArgumentType.Constant, (uint)constant.type, false, ArgumentPrefix.None, ArgumentModifier.None))
            {
                literal = constant.literal,
                resultType = constant.type,
            };
            return result;
        }

        public PackedHeader header = header;
        public Literal literal;
        public TypeIndex resultType;

        public override string ToString()
        {
            return new Argument(header, literal).ToString();
        }
    }

    public class PropaneLanguageException(string message) : PropaneException(message)
    {

    }

    public sealed class PropaneIntermediate
    {
        internal PropaneIntermediate()
        {
            database = new();
            signatures = new();
            offsets = new();
            types = new();
            fields = new();
            parameters = new();
            functions = new();
            globals = new();

            foreach (var typeInfo in BaseTypes.BaseTypeInfo)
            {
                IntermediateType intermediateType;
                if (typeInfo.typeIndex == TypeIndex.VoidPointer)
                {
                    intermediateType = new(IdentifierIndex.Invalid, typeInfo, TypeIndex.Void);
                }
                else
                {
                    var identifier = database.GetOrCreateEntry(typeInfo.identifier).index;
                    intermediateType = new(identifier, typeInfo);
                    database.GetSafeEntryRef(identifier).value = intermediateType;
                    if (typeInfo.typeIndex == TypeIndex.Void)
                    {
                        intermediateType.pointerType = TypeIndex.VoidPointer;
                    }
                }
                types.Add(intermediateType);
            }
        }
        internal PropaneIntermediate(PropaneIntermediate other, bool importOnly)
        {
            database = new(other.database);

            ExtendedTypeFlags importFlag = importOnly ? ExtendedTypeFlags.IsImport : ExtendedTypeFlags.None;
            bool copyDefinitions = !importOnly;

            // Copy types
            types = new(other.types.Count);
            for (int i = 0; i < other.types.Count; i++)
            {
                IntermediateType dstType = new(other.types[i], true);
                if (dstType.identifier != IdentifierIndex.Invalid)
                {
                    database.GetSafeEntryRef(dstType.identifier).value = dstType;
                }
                dstType.flags |= importFlag;
                types.Add(dstType);
            }

            // Copy fields
            fields = new(other.fields.Count);
            for (int i = 0; i < other.fields.Count; i++)
            {
                IntermediateField dstField = new(other.fields[i]);
                dstField.flags |= importFlag;
                fields.Add(dstField);
            }

            // Copy functions
            functions = new(other.functions.Count);
            for (int i = 0; i < other.functions.Count; i++)
            {
                IntermediateFunction dstFunction = new(other.functions[i], copyDefinitions);
                database.GetSafeEntryRef(dstFunction.identifier).value = dstFunction;
                functions.Add(dstFunction);
            }

            // Copy parameters
            if (copyDefinitions)
            {
                parameters = new(other.parameters.Count);
                for (int i = 0; i < other.parameters.Count; i++)
                {
                    parameters.Add(new(other.parameters[i]));
                }
            }
            else
            {
                parameters = new();
            }

            // Copy globals
            globals = new(other.globals.Count);
            for (int i = 0; i < other.globals.Count; i++)
            {
                IntermediateGlobal dstGlobal = new(other.globals[i], copyDefinitions);
                database.GetSafeEntryRef(dstGlobal.identifier).value = dstGlobal;
                globals.Add(dstGlobal);
            }

            // Copy signatures
            signatures = new(other.signatures.Count);
            for (int i = 0; i < other.signatures.Count; i++)
            {
                signatures.Add(new(other.signatures[i]));
            }

            // Copy offsets
            offsets = new(other.offsets.Count);
            for (int i = 0; i < other.offsets.Count; i++)
            {
                offsets.Add(new(other.offsets[i]));
            }
        }


        internal readonly Database<IIntermediateDeclaration> database;
        internal readonly List<IntermediateSignature> signatures;
        internal readonly List<IntermediateOffset> offsets;
        internal readonly List<IntermediateType> types;
        internal readonly List<IntermediateField> fields;
        internal readonly List<IntermediateParameter> parameters;
        internal readonly List<IntermediateFunction> functions;
        internal readonly List<IntermediateGlobal> globals;


        internal TypeIndex EnsureSignatureTypeForFunction(FunctionIndex functionIndex)
        {
            IntermediateFunction function = functions.GetSafe(functionIndex);
            IntermediateSignature signature = signatures.Get(function.signature);
            if (signature.signatureType == TypeIndex.Invalid)
            {
                // Create new signature type for function global
                TypeIndex signatureTypeIndex = (TypeIndex)types.Count;
                Utility.ValidateIndexLimit(signatureTypeIndex);

                IntermediateType pointerType = IntermediateType.MakeSignature(signatureTypeIndex, signature.index);
                pointerType.sizeInfo = new(BaseTypes.pointerSize);
                pointerType.flags |= ExtendedTypeFlags.IsResolved;
                types.Add(pointerType);

                signature.signatureType = signatureTypeIndex;
            }
            return signature.signatureType;
        }

        internal TypeFlagsMask GetTypeFlags(TypeIndex type) => types.Get(type).flags;
        internal TypeIndex GetUnderlyingType(TypeIndex type)
        {
            IntermediateType intermediateType = types.GetSafe(type);

            if (intermediateType.flags.IsPointerType)
            {
                return intermediateType.GetDefinitionSafe().generatedTypeInfo.pointerInfo.underlyingType;
            }
            else if (intermediateType.flags.IsArrayType)
            {
                return intermediateType.GetDefinitionSafe().generatedTypeInfo.arrayInfo.underlyingType;
            }
            else
            {
                throw new PropaneLanguageException($"Type '{GetName(type)}' is not an array or pointer");
            }
        }
        internal TypeIndex GetPointerType(TypeIndex type)
        {
            IntermediateType baseType = types.GetSafe(type);

            if (baseType.pointerType == TypeIndex.Invalid)
            {
                // New pointer type
                TypeIndex pointerTypeIndex = (TypeIndex)types.Count;
                Utility.ValidateIndexLimit(pointerTypeIndex);
                baseType.pointerType = pointerTypeIndex;

                IntermediateType pointerType = IntermediateType.MakePointer(pointerTypeIndex, type);
                types.Add(pointerType);

                return pointerTypeIndex;
            }

            return baseType.pointerType;
        }
        internal nuint GetArraySize(TypeIndex type)
        {
            IntermediateType intermediateType = types.GetSafe(type);

            if (!intermediateType.flags.IsArrayType)
            {
                throw new PropaneLanguageException($"Type '{GetName(type)}' is not an array");
            }

            return intermediateType.GetDefinitionSafe().generatedTypeInfo.arrayInfo.arraySize;
        }

        // Validation stream functions, headers are passed by ref to allow translation
        internal ValidatedArgument ValidateArgument(IValidationContext context, Argument argument, bool isAssignment)
        {
            ValidatedArgument result = new(argument.header);

            if (isAssignment)
            {
                switch (result.header.Prefix)
                {
                    case ArgumentPrefix.AddressOf:
                        throw new PropaneLanguageException("Address-of expression cannot be assigned");
                    case ArgumentPrefix.SizeOf:
                        throw new PropaneLanguageException("Size-of expression cannot be assigned");
                }
            }

            switch (result.header.Type)
            {
                case ArgumentType.Stackvar:
                {
                    if (result.header.Index == Constants.IndexMax)
                    {
                        result.resultType = context.GetRetvalType();

                        if (result.resultType == TypeIndex.Void)
                        {
                            throw new PropaneLanguageException("Return value address is not valid here");
                        }
                    }
                    else
                    {
                        result.resultType = context.GetStackvarType(ref result.header);

                        if (result.resultType == TypeIndex.Void)
                        {
                            throw new PropaneLanguageException("Void cannot be used as argument");
                        }
                    }
                }
                break;

                case ArgumentType.Parameter:
                {
                    result.resultType = context.GetParameterType(ref result.header);

                    if (result.resultType == TypeIndex.Void)
                    {
                        throw new PropaneLanguageException("Void cannot be used as argument");
                    }
                }
                break;

                case ArgumentType.Global:
                {
                    result.resultType = context.GetGlobalType(ref result.header);

                    if (result.resultType == TypeIndex.Void)
                    {
                        throw new PropaneLanguageException("Void cannot be used as argument");
                    }
                }
                break;

                case ArgumentType.Constant:
                    throw new PropaneLanguageException("Constant cannot be a left-hand side operand");

                default:
                    throw new PropaneLanguageException("Malformed argument type");
            }

            switch (result.header.Modifier)
            {
                case ArgumentModifier.None:
                    break;

                case ArgumentModifier.DirectField:
                {
                    TypeFlagsMask flags = GetTypeFlags(result.resultType);

                    if (flags.IsPointerType)
                    {
                        throw new PropaneLanguageException($"Unable to get field of pointer type '{GetName(result.resultType)}'");
                    }

                    OffsetIndex offset = argument.literal.offset;

                    result.resultType = context.ApplyOffset(result.resultType, offset);

                    result.literal.offset = offset;
                }
                break;

                case ArgumentModifier.IndirectField:
                {
                    TypeFlagsMask flags = GetTypeFlags(result.resultType);

                    if (!flags.IsPointerType)
                    {
                        throw new PropaneLanguageException($"Unable to dereference non-pointer type '{GetName(result.resultType)}'");
                    }

                    OffsetIndex offset = argument.literal.offset;

                    TypeIndex underlyingType = GetUnderlyingType(result.resultType);

                    result.resultType = context.ApplyOffset(underlyingType, offset);

                    result.literal.offset = offset;
                }
                break;

                case ArgumentModifier.Index:
                {
                    TypeFlagsMask flags = GetTypeFlags(result.resultType);

                    nint arrayIndex = argument.literal.index;

                    if (flags.IsPointerType)
                    {
                        result.resultType = context.ApplyIndex(result.resultType, arrayIndex);
                    }
                    else if (flags.IsArrayType)
                    {
                        nuint arraySize = GetArraySize(result.resultType);

                        if (arrayIndex < 0 || (nuint)arrayIndex >= arraySize)
                        {
                            throw new PropaneLanguageException($"Constant array index out of range: {(long)arrayIndex}/{(ulong)arraySize}");
                        }

                        result.resultType = context.ApplyIndex(result.resultType, arrayIndex);
                    }
                    else
                    {
                        throw new PropaneLanguageException($"Unable to apply offset modifier on type '{GetName(result.resultType)}'");
                    }

                    result.literal.index = arrayIndex;
                }
                break;

                default:
                    throw new PropaneLanguageException("Malformed address modifier");
            }

            switch (result.header.Prefix)
            {
                case ArgumentPrefix.None:
                    break;

                case ArgumentPrefix.Dereference:
                {
                    TypeFlagsMask flags = GetTypeFlags(result.resultType);

                    if (!flags.IsPointerType)
                    {
                        throw new PropaneLanguageException($"Unable to dereference non-pointer type '{GetName(result.resultType)}'");
                    }

                    if (result.resultType == TypeIndex.VoidPointer)
                    {
                        throw new PropaneLanguageException($"Unable to dereference abstract pointer type");
                    }

                    result.resultType = GetUnderlyingType(result.resultType);
                }
                break;

                case ArgumentPrefix.AddressOf:
                {
                    result.resultType = GetPointerType(result.resultType);
                }
                break;

                case ArgumentPrefix.SizeOf:
                {
                    result.resultType = BaseTypes.sizeType;
                }
                break;

                default:
                    throw new PropaneLanguageException("Malformed address prefix");
            }

            return result;
        }
        internal ValidatedArgument ValidateOperand(IValidationContext context, Argument argument, bool isAssignment, TypeIndex destinationType)
        {
            if (argument.header.Type == ArgumentType.Constant)
            {
                ValidatedArgument result = new(argument.header);

                if (argument.header.Modifier != ArgumentModifier.None)
                {
                    throw new PropaneLanguageException("Constant argument cannot have modifiers");
                }

                if (argument.header.Prefix == ArgumentPrefix.SizeOf)
                {
                    if (!types.IsValidIndex(argument.header.ConstantType))
                    {
                        throw new PropaneLanguageException("Invalid type index provided for sizeof");
                    }

                    result.resultType = BaseTypes.sizeType;
                    return result;
                }
                else if (argument.header.Prefix != ArgumentPrefix.None)
                {
                    throw new PropaneLanguageException("Constant argument cannot use pointer arithmetic");
                }

                result.resultType = argument.header.ConstantType;

                if (result.resultType > TypeIndex.VoidPointer)
                {
                    throw new PropaneLanguageException($"Invalid constant type: '{GetName(result.resultType)}'");
                }

                result.literal = argument.literal;

                var flags = types.Get(destinationType).flags;

                if (flags.IsPointerType)
                {
                    if (!BaseTypes.IsIntegral(result.resultType) && result.resultType != TypeIndex.VoidPointer)
                    {
                        throw new PropaneLanguageException("Pointer assignment must be integral");
                    }

                    if (result.resultType != TypeIndex.VoidPointer || result.literal.u64 != 0)
                    {
                        Integer integer = Integer.FromConstant(new Constant(result.resultType, result.literal));
                        if (integer.TryConvert(BaseTypes.offsetType, false, out Constant converted) == IntegerConversionResult.Success ||
                            integer.TryConvert(BaseTypes.sizeType, false, out converted) == IntegerConversionResult.Success)
                        {
                            // Allow assignment of integer literals to pointers
                            if (isAssignment)
                            {
                                converted.type = TypeIndex.VoidPointer;
                            }
                            result = converted;
                        }
                        else
                        {
                            throw new PropaneLanguageException("Invalid pointer literal");
                        }
                    }
                }
                else if (flags.IsSignatureType)
                {
                    if (!BaseTypes.IsIntegral(result.resultType) && result.resultType != TypeIndex.VoidPointer)
                    {
                        throw new PropaneLanguageException("Pointer assignment must be integral");
                    }

                    if (result.literal.u64 != 0)
                    {
                        throw new PropaneLanguageException("Function pointer assignment can only be null or a valid function address");
                    }

                    result = Constant.NullPointer;
                }
                else
                {
                    // Attempt to convert constants to the same type early
                    Constant constant = new(result.resultType, result.literal);
                    if (LiteralUtility.TryImplicitConvert(destinationType, constant, out Constant converted))
                    {
                        result = converted;
                    }
                }

                return result;
            }
            else
            {
                return ValidateArgument(context, argument, false);
            }
        }

        private static bool IsVoidPointerConstant(in ValidatedArgument argument)
        {
            return argument.header.Type == ArgumentType.Constant && argument.header.ConstantType == TypeIndex.VoidPointer;
        }
        private static bool IsNullPointerConstant(in ValidatedArgument argument)
        {
            return IsVoidPointerConstant(argument) && argument.literal.u64 == 0;
        }
        internal void ValidateSet(TypeIndex lhsType, ValidatedArgument rhsArg)
        {
            if (lhsType != rhsArg.resultType)
            {
                TypeFlagsMask lhsFlags = GetTypeFlags(lhsType);
                TypeFlagsMask rhsFlags = GetTypeFlags(rhsArg.resultType);

                if (lhsFlags.IsPointerType || lhsFlags.IsSignatureType)
                {
                    // Ensure that both pointer types are equal or voidpointer assignment
                    if (lhsType != rhsArg.resultType && !IsVoidPointerConstant(rhsArg))
                    {
                        throw new PropaneLanguageException($"Invalid implicit conversion between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                    }
                }
                else if (BaseTypes.IsBaseType(lhsType))
                {
                    if (!BaseTypes.ImplicitConversionAllowed(lhsType, rhsArg.resultType))
                    {
                        throw new PropaneLanguageException($"Invalid implicit conversion between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                    }
                }
                else
                {
                    throw new PropaneLanguageException($"Invalid implicit conversion between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                }
            }
        }
        internal void ValidateConv(TypeIndex lhsType, ValidatedArgument rhsArg)
        {
            TypeFlagsMask lhsFlags = GetTypeFlags(lhsType);
            TypeFlagsMask rhsFlags = GetTypeFlags(rhsArg.resultType);

            if (lhsType == rhsArg.resultType)
            {
                // This will never be called since we change conv of equal types to a set
                throw new PropaneLanguageException($"Invalid explicit conversion between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
            }
            else if (lhsFlags.IsPointerType)
            {
                if (!rhsFlags.IsPointerType && !BaseTypes.IsIntegral(rhsArg.resultType))
                {
                    throw new PropaneLanguageException($"Invalid explicit conversion between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                }
            }
            else if (BaseTypes.IsBaseType(lhsType))
            {
                if (!BaseTypes.IsIntegral(lhsType) || !rhsFlags.IsPointerType)
                {
                    // Ensure arithmetic conversions
                    if (!BaseTypes.ExplicitConversionAllowed(lhsType, rhsArg.resultType))
                    {
                        throw new PropaneLanguageException($"Invalid explicit conversion between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                    }
                }
            }
            else
            {
                throw new PropaneLanguageException($"Invalid explicit conversion between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
            }
        }
        internal void ValidateAri(OpCode op, TypeIndex lhsType, ValidatedArgument rhsArg)
        {
            TypeFlagsMask lhsFlags = GetTypeFlags(lhsType);
            TypeFlagsMask rhsFlags = GetTypeFlags(rhsArg.resultType);

            if (!BaseTypes.IsArithmetic(lhsType) || !BaseTypes.IsArithmetic(rhsArg.resultType))
            {
                throw new PropaneLanguageException($"Invalid arithmetic operation between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
            }

            if (!BaseTypes.ArithmeticAllowed(op, lhsType, rhsArg.resultType))
            {
                throw new PropaneLanguageException($"Invalid arithmetic operation between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
            }
        }
        internal void ValidatePari(TypeIndex lhsType, ValidatedArgument rhsArg)
        {
            TypeFlagsMask lhsFlags = GetTypeFlags(lhsType);
            TypeFlagsMask rhsFlags = GetTypeFlags(rhsArg.resultType);

            if (!lhsFlags.IsPointerType || !BaseTypes.IsIntegral(rhsArg.resultType))
            {
                throw new PropaneLanguageException($"Invalid pointer operation between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
            }
            if (lhsType == TypeIndex.VoidPointer)
            {
                throw new PropaneLanguageException("Cannot perform pointer arithmetics on void* type");
            }
        }
        internal void ValidatePdif(TypeIndex lhsType, ValidatedArgument rhsArg)
        {
            TypeFlagsMask lhsFlags = GetTypeFlags(lhsType);
            TypeFlagsMask rhsFlags = GetTypeFlags(rhsArg.resultType);

            if (!lhsFlags.IsPointerType || lhsType != rhsArg.resultType)
            {
                throw new PropaneLanguageException($"Unable to take pointer offset between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
            }
            if (lhsType == TypeIndex.VoidPointer)
            {
                throw new PropaneLanguageException("Cannot perform pointer arithmetics on void* type");
            }
        }
        internal void ValidateCmp(OpCode op, TypeIndex lhsType, ValidatedArgument rhsArg)
        {
            TypeFlagsMask lhsFlags = GetTypeFlags(lhsType);
            TypeFlagsMask rhsFlags = GetTypeFlags(rhsArg.resultType);

            if (lhsFlags.IsPointerType)
            {
                if (lhsType != rhsArg.resultType)
                {
                    if (op == OpCode.Ceq || op == OpCode.Cne)
                    {
                        if (!IsNullPointerConstant(rhsArg))
                        {
                            throw new PropaneLanguageException($"Invalid comparison operation between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                        }
                    }
                    else
                    {
                        throw new PropaneLanguageException($"Invalid comparison operation between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                    }
                }
                else if (lhsType == TypeIndex.VoidPointer && op != OpCode.Ceq && op != OpCode.Cne && op != OpCode.Cze && op != OpCode.Cnz)
                {
                    throw new PropaneLanguageException($"Invalid comparison operation between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                }
            }
            else if (lhsFlags.IsSignatureType)
            {
                if (op == OpCode.Ceq || op == OpCode.Cne)
                {
                    if (lhsType != rhsArg.resultType && !IsNullPointerConstant(rhsArg))
                    {
                        throw new PropaneLanguageException($"Invalid comparison operation between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                    }
                }
                else if (op != OpCode.Cze && op != OpCode.Cnz)
                {
                    throw new PropaneLanguageException($"Invalid comparison operation between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                }
            }
            else
            {
                if (!BaseTypes.IsArithmetic(lhsType) || !BaseTypes.IsArithmetic(rhsArg.resultType))
                {
                    throw new PropaneLanguageException($"Invalid comparison operation between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                }

                if (!BaseTypes.ComparisonAllowed(op, lhsType, rhsArg.resultType, out _))
                {
                    throw new PropaneLanguageException($"Invalid comparison operation between types '{GetName(lhsType)}' and '{GetName(rhsArg.resultType)}'");
                }
            }
        }


        internal ReadOnlySpan<char> GetName(IntermediateType type)
        {
            if (type.flags.IsGeneratedType)
            {
                if (type.generatedName == null)
                {
                    var def = type.GetDefinitionSafe();
                    if (type.flags.IsPointerType)
                    {
                        type.generatedName = $"{GetName(def.generatedTypeInfo.pointerInfo.underlyingType)}*";
                    }
                    else if (type.flags.IsArrayType)
                    {
                        type.generatedName = $"{GetName(def.generatedTypeInfo.pointerInfo.underlyingType)}[{def.generatedTypeInfo.arrayInfo.arraySize}]";
                    }
                    else
                    {
                        IntermediateSignature signature = signatures.Get(def.generatedTypeInfo.signatureInfo.signatureIndex);
                        StringBuilder result = new();
                        result.Append(GetName(signature.returnType));
                        if (signature.parameters.Length == 0)
                        {
                            result.Append("()*");
                        }
                        else
                        {
                            result.Append('(');
                            result.Append(GetName(signature.parameters[0]));
                            for (int i = 1; i < signature.parameters.Length; i++)
                            {
                                result.Append(", ");
                                result.Append(GetName(signature.parameters[i]));
                            }
                            result.Append(')');
                            result.Append('*');
                        }
                        type.generatedName = result.ToString();
                    }
                }
                return type.generatedName;
            }
            else
            {
                return database.GetName(type.identifier);
            }
        }
        internal ReadOnlySpan<char> GetName(IntermediateFunction function) => database.GetName(function.identifier);
        internal ReadOnlySpan<char> GetName(IntermediateGlobal global) => database.GetName(global.identifier);
        internal ReadOnlySpan<char> GetName(IntermediateField field) => database.GetName(field.identifier);

        internal ReadOnlySpan<char> GetName(TypeIndex type) => GetName(types.Get(type));
        internal ReadOnlySpan<char> GetName(FunctionIndex function) => GetName(functions.Get(function).identifier);
        internal ReadOnlySpan<char> GetName(GlobalIndex global) => GetName(globals.Get(global).identifier);
        internal ReadOnlySpan<char> GetName(FieldIndex field) => GetName(fields.Get(field).identifier);
        internal ReadOnlySpan<char> GetName(IdentifierIndex identifier) => database.GetName(identifier);


        public static unsafe PropaneIntermediate LoadFromMemory(ReadOnlySpan<byte> data)
        {
            PropaneIntermediate intermediate = new();

            ref readonly IntermediateData intermediateData = ref IntermediateData.ValidateDataHeader(data);

            // Load strings
            for (int i = 0; i < intermediateData.stringDataEntries.Length; i++)
            {
                StringOffset entry = intermediateData.stringDataEntries[i];
                string stringData = Encoding.UTF8.GetString(intermediateData.stringData.AsSpan().Slice((int)entry.offset, (int)entry.length));
                intermediate.database.GetOrCreateEntry(stringData);
            }

            // Load types
            for (int i = 0; i < intermediateData.typeDeclarations.Length; i++)
            {
                ref IntermediateTypeDeclarationData srcDecl = ref intermediateData.typeDeclarations[i];
                TypeIndex typeIndex = (TypeIndex)intermediate.types.Count;
                IntermediateType dstType = new(srcDecl.identifier, typeIndex)
                {
                    flags = srcDecl.flags
                };
                if (srcDecl.definition != TypeIndex.Invalid)
                {
                    ref IntermediateTypeDefinitionData srcDef = ref intermediateData.typeDefinitions[(int)srcDecl.definition];
                    var dstDef = dstType.CreateDefinition();
                    dstDef.generatedTypeInfo = srcDef.generatedTypeInfo;
                    dstDef.fields = new FieldIndex[srcDef.fields.Length];
                    for (int fieldIdx = 0; fieldIdx < srcDef.fields.Length; fieldIdx++)
                    {
                        ref IntermediateFieldData srcField = ref srcDef.fields[fieldIdx];
                        FieldIndex fieldIndex = (FieldIndex)intermediate.fields.Count;
                        IntermediateField dstField = new(srcField.identifier, fieldIndex, srcField.fieldType, typeIndex);
                        dstDef.fields[fieldIdx] = fieldIndex;
                        intermediate.fields.Add(dstField);
                    }
                    dstDef.desiredPacking = srcDef.desiredPacking;
                }
                intermediate.types.Add(dstType);
                if (srcDecl.identifier != IdentifierIndex.Invalid)
                {
                    intermediate.database.GetSafeEntryRef(srcDecl.identifier).value = dstType;
                }
            }

            // Load signatures
            BinaryWriter binaryKeyBuilder = new();
            for (int i = 0; i < intermediateData.signatures.Length; i++)
            {
                SignatureIndex signatureIndex = (SignatureIndex)intermediate.signatures.Count;
                ref IntermediateSignatureData srcSignature = ref intermediateData.signatures[i];
                BinaryKey key = BinaryKeyUtility.MakeFromSignature(srcSignature.returnType, srcSignature.parameters.AsSpan(), binaryKeyBuilder);
                IntermediateSignature dstSignature = new(signatureIndex, srcSignature.returnType, srcSignature.parameters.AsSpan(), key);
                intermediate.signatures.Add(dstSignature);
            }

            // Load offsets
            for (int i = 0; i < intermediateData.offsets.Length; i++)
            {
                OffsetIndex offsetIndex = (OffsetIndex)intermediate.offsets.Count;
                ref IntermediateOffsetData srcOffset = ref intermediateData.offsets[i];
                BinaryKey key = BinaryKeyUtility.MakeFromOffset(srcOffset.parentType, srcOffset.address.AsSpan(), binaryKeyBuilder);
                IntermediateOffset dstOffset = new(offsetIndex, srcOffset.parentType, srcOffset.fieldType, srcOffset.address.AsSpan(), key);
                intermediate.offsets.Add(dstOffset);
            }

            // Rebuild lookups
            foreach (var type in intermediate.types)
            {
                if (type.flags.IsGeneratedType)
                {
                    var definition = type.GetDefinitionSafe();

                    if (type.flags.IsPointerType)
                    {
                        intermediate.types.Get(definition.generatedTypeInfo.pointerInfo.underlyingType).pointerType = type.index;
                    }
                    else if (type.flags.IsArrayType)
                    {
                        intermediate.types.Get(definition.generatedTypeInfo.arrayInfo.underlyingType).arrayTypes.Add(definition.generatedTypeInfo.arrayInfo.arraySize, type.index);
                    }
                    else if (type.flags.IsSignatureType)
                    {
                        intermediate.signatures.Get(definition.generatedTypeInfo.signatureInfo.signatureIndex).signatureType = type.index;
                    }
                }
            }

            // Load functions
            for (int i = 0; i < intermediateData.functionDeclarations.Length; i++)
            {
                ref IntermediateFunctionDeclarationData srcDecl = ref intermediateData.functionDeclarations[i];
                FunctionIndex functionIndex = (FunctionIndex)intermediate.functions.Count;
                IntermediateFunction dstFunc = new(srcDecl.identifier, functionIndex, srcDecl.signature)
                {
                    flags = srcDecl.flags
                };
                if (srcDecl.definition != FunctionIndex.Invalid)
                {
                    ref IntermediateFunctionDefinitionData srcDef = ref intermediateData.functionDefinitions[(int)srcDecl.definition];
                    var dstDef = dstFunc.CreateDefinition();
                    dstDef.parameters = new ParameterIndex[srcDef.parameters.Length];
                    for (int paramIdx = 0; paramIdx < srcDef.parameters.Length; paramIdx++)
                    {
                        ref IntermediateParameterData srcParam = ref srcDef.parameters[paramIdx];
                        ParameterIndex parameterIndex = (ParameterIndex)intermediate.parameters.Count;
                        IntermediateParameter dstParam = new(srcParam.identifier, parameterIndex, srcParam.parameterType, functionIndex);
                        dstDef.parameters[paramIdx] = parameterIndex;
                        intermediate.parameters.Add(dstParam);
                    }
                    dstDef.bytecode = srcDef.bytecode.ToArray();
                    dstDef.stack = srcDef.stack.ToArray();
                    dstDef.labels = srcDef.labels.ToArray();
                    dstDef.unresolved = srcDef.unresolved.ToArray();
                }
                intermediate.functions.Add(dstFunc);
                intermediate.database.GetSafeEntryRef(srcDecl.identifier).value = dstFunc;
            }

            // Load globals
            for (int i = 0; i < intermediateData.globalDeclarations.Length; i++)
            {
                ref IntermediateGlobalDeclarationData srcDecl = ref intermediateData.globalDeclarations[i];
                GlobalIndex globalIndex = (GlobalIndex)intermediate.globals.Count;
                IntermediateGlobal dstGlobal = new(srcDecl.identifier, globalIndex, srcDecl.type)
                {
                    flags = srcDecl.flags
                };
                if (srcDecl.definition != GlobalIndex.Invalid)
                {
                    ref IntermediateGlobalDefinitionData srcDef = ref intermediateData.globalDefinitions[(int)srcDecl.definition];
                    var dstDef = dstGlobal.CreateDefinition();
                    dstDef.values = srcDef.values.ToArray();
                }
                intermediate.globals.Add(dstGlobal);
                intermediate.database.GetSafeEntryRef(srcDecl.identifier).value = dstGlobal;
            }

            return intermediate;
        }
        public static PropaneIntermediate LoadFromFile(string filePath)
        {
            return LoadFromMemory(File.ReadAllBytes(filePath));
        }

        public unsafe byte[] GetData()
        {
            int totalIntermediateSize = sizeof(IntermediateData);

            // Count types
            int typeDeclarationCount = types.Count - BaseTypes.BaseTypeCount;
            int typeDefinitionCount = 0;
            int fieldCount = 0;
            for (int i = BaseTypes.BaseTypeCount; i < types.Count; i++)
            {
                if (types[i].TryGetDefinition(out var definition))
                {
                    typeDefinitionCount++;
                    fieldCount += definition.fields.Length;
                }
            }
            totalIntermediateSize += sizeof(IntermediateTypeDeclarationData) * typeDeclarationCount;
            totalIntermediateSize += sizeof(IntermediateTypeDefinitionData) * typeDefinitionCount;
            totalIntermediateSize += sizeof(IntermediateFieldData) * fieldCount;

            // Count signatures
            int parameterCount = 0;
            foreach (var signature in signatures)
            {
                parameterCount += signature.parameters.Length;
            }
            totalIntermediateSize += sizeof(IntermediateSignatureData) * signatures.Count;
            totalIntermediateSize += sizeof(TypeIndex) * parameterCount;

            // Count offsets
            int addressCount = 0;
            foreach (var offset in offsets)
            {
                addressCount += offset.address.Length;
            }
            totalIntermediateSize += sizeof(IntermediateOffsetData) * offsets.Count;
            totalIntermediateSize += sizeof(ushort) * addressCount;

            // Count functions
            int functionDefinitionCount = 0;
            parameterCount = 0;
            foreach (var function in functions)
            {
                if (function.TryGetDefinition(out var definition))
                {
                    functionDefinitionCount++;
                    totalIntermediateSize += sizeof(byte) * definition.bytecode.Length;
                    totalIntermediateSize += sizeof(TypeIndex) * definition.stack.Length;
                    totalIntermediateSize += sizeof(uint) * definition.labels.Length;
                    totalIntermediateSize += sizeof(UnresolvedIndex) * definition.unresolved.Length;
                    parameterCount += definition.parameters.Length;
                }
            }
            totalIntermediateSize += sizeof(IntermediateFunctionDeclarationData) * functions.Count;
            totalIntermediateSize += sizeof(IntermediateFunctionDefinitionData) * functionDefinitionCount;
            totalIntermediateSize += sizeof(IntermediateParameterData) * parameterCount;

            // Count globals
            int globalDefinitionCount = 0;
            int initializerCount = 0;
            foreach (var global in globals)
            {
                if (global.TryGetDefinition(out var definition))
                {
                    globalDefinitionCount++;
                    initializerCount += definition.values.Length;
                }
            }
            totalIntermediateSize += sizeof(IntermediateGlobalDeclarationData) * globals.Count;
            totalIntermediateSize += sizeof(IntermediateGlobalDefinitionData) * globalDefinitionCount;
            totalIntermediateSize += sizeof(Argument) * initializerCount;

            // Build string data
            List<StringOffset> stringDataEntries = new();
            BinaryBufferWriter stringData = new();
            foreach (var entry in database.Entries)
            {
                uint offset = (uint)stringData.Offset;
                Encoding.UTF8.GetBytes(database.GetName(entry.index), stringData);
                uint length = (uint)(stringData.Length - offset);
                if (offset > uint.MaxValue || length > uint.MaxValue)
                {
                    throw new Exception("String data entry length exceeds maximum");
                }
                stringDataEntries.Add(new(offset, length));
            }
            totalIntermediateSize += sizeof(StringOffset) * stringDataEntries.Count;
            totalIntermediateSize += stringData.Length;

            byte[] bytes = new byte[totalIntermediateSize + sizeof(uint)];
            fixed (byte* dstBytesPtr = bytes)
            {
                IntermediateData* intermediateData = (IntermediateData*)dstBytesPtr;
                intermediateData->header = Constants.intermediateHeaderConstant;
                intermediateData->version = Platform.GetVersion();

                int writePos = sizeof(IntermediateData);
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

                // Write type data
                Span<IntermediateTypeDeclarationData> typeDeclarations = GetBuffer(typeDeclarationCount, ref intermediateData->typeDeclarations, ref writePos);
                Span<IntermediateTypeDefinitionData> typeDefinitions = GetBuffer(typeDefinitionCount, ref intermediateData->typeDefinitions, ref writePos);
                for (int typeIdx = BaseTypes.BaseTypeCount, declIdx = 0, defIdx = 0; typeIdx < types.Count; typeIdx++)
                {
                    IntermediateType srcType = types[typeIdx];
                    ref IntermediateTypeDeclarationData dstDecl = ref typeDeclarations[declIdx++];
                    dstDecl.identifier = srcType.identifier;
                    dstDecl.flags = srcType.flags.Unresolved;
                    if (srcType.TryGetDefinition(out var srcDef))
                    {
                        dstDecl.definition = (TypeIndex)defIdx;
                        ref IntermediateTypeDefinitionData dstDef = ref typeDefinitions[defIdx++];
                        dstDef.generatedTypeInfo = srcDef.generatedTypeInfo;
                        if (srcDef.fields.Length > 0)
                        {
                            Span<IntermediateFieldData> fieldData = GetBuffer(srcDef.fields.Length, ref dstDef.fields, ref writePos);
                            for (int fieldIdx = 0; fieldIdx < fieldData.Length; fieldIdx++)
                            {
                                ref IntermediateFieldData dstField = ref fieldData[fieldIdx];
                                IntermediateField srcField = fields.Get(srcDef.fields[fieldIdx]);
                                dstField.identifier = srcField.identifier;
                                dstField.flags = srcField.flags.Unresolved;
                                dstField.fieldType = srcField.fieldType;
                            }
                        }
                        dstDef.desiredPacking = srcDef.desiredPacking;
                    }
                    else
                    {
                        dstDecl.definition = TypeIndex.Invalid;
                    }
                }

                // Write signature data
                Span<IntermediateSignatureData> signatureData = GetBuffer(signatures.Count, ref intermediateData->signatures, ref writePos);
                for (int i = 0; i < signatures.Count; i++)
                {
                    IntermediateSignature srcSignature = signatures[i];
                    ref IntermediateSignatureData dstSignature = ref signatureData[i];
                    dstSignature.returnType = srcSignature.returnType;
                    srcSignature.parameters.CopyTo(GetBuffer(srcSignature.parameters.Length, ref dstSignature.parameters, ref writePos));
                }

                // Write offsets
                Span<IntermediateOffsetData> offsetData = GetBuffer(offsets.Count, ref intermediateData->offsets, ref writePos);
                for (int i = 0; i < offsets.Count; i++)
                {
                    IntermediateOffset srcOffset = offsets[i];
                    ref IntermediateOffsetData dstOffset = ref offsetData[i];
                    dstOffset.parentType = srcOffset.parentType;
                    dstOffset.fieldType = srcOffset.fieldType;
                    srcOffset.address.CopyTo(GetBuffer(srcOffset.address.Length, ref dstOffset.address, ref writePos));
                }

                // Write function data
                Span<IntermediateFunctionDeclarationData> functionDeclarations = GetBuffer(functions.Count, ref intermediateData->functionDeclarations, ref writePos);
                Span<IntermediateFunctionDefinitionData> functionDefinitions = GetBuffer(functionDefinitionCount, ref intermediateData->functionDefinitions, ref writePos);
                for (int declIdx = 0, defIdx = 0; declIdx < functions.Count; declIdx++)
                {
                    IntermediateFunction srcFunc = functions[declIdx];
                    ref IntermediateFunctionDeclarationData dstDecl = ref functionDeclarations[declIdx];
                    dstDecl.identifier = srcFunc.identifier;
                    dstDecl.flags = srcFunc.flags.Unresolved;
                    dstDecl.signature = srcFunc.signature;
                    if (srcFunc.TryGetDefinition(out var definition))
                    {
                        dstDecl.definition = (FunctionIndex)defIdx;
                        ref IntermediateFunctionDefinitionData dstDef = ref functionDefinitions[defIdx++];
                        Span<IntermediateParameterData> parameterData = GetBuffer(definition.parameters.Length, ref dstDef.parameters, ref writePos);
                        for (int paramIdx = 0; paramIdx < definition.parameters.Length; paramIdx++)
                        {
                            IntermediateParameter srcParam = parameters.Get(definition.parameters[paramIdx]);
                            ref IntermediateParameterData dstParam = ref parameterData[paramIdx];
                            dstParam.identifier = srcParam.identifier;
                            dstParam.flags = srcParam.flags.Unresolved;
                            dstParam.parameterType = srcParam.parameterType;
                        }
                        definition.bytecode.CopyTo(GetBuffer(definition.bytecode.Length, ref dstDef.bytecode, ref writePos));
                        definition.stack.CopyTo(GetBuffer(definition.stack.Length, ref dstDef.stack, ref writePos));
                        definition.labels.CopyTo(GetBuffer(definition.labels.Length, ref dstDef.labels, ref writePos));
                        definition.unresolved.CopyTo(GetBuffer(definition.unresolved.Length, ref dstDef.unresolved, ref writePos));
                    }
                    else
                    {
                        dstDecl.definition = FunctionIndex.Invalid;
                    }
                }

                // Write function data
                Span<IntermediateGlobalDeclarationData> globalDeclarations = GetBuffer(globals.Count, ref intermediateData->globalDeclarations, ref writePos);
                Span<IntermediateGlobalDefinitionData> globalDefinitions = GetBuffer(globalDefinitionCount, ref intermediateData->globalDefinitions, ref writePos);
                for (int declIdx = 0, defIdx = 0; declIdx < globals.Count; declIdx++)
                {
                    IntermediateGlobal srcGlobal = globals[declIdx];
                    ref IntermediateGlobalDeclarationData dstDecl = ref globalDeclarations[declIdx];
                    dstDecl.identifier = srcGlobal.identifier;
                    dstDecl.type = srcGlobal.type;
                    dstDecl.flags = srcGlobal.flags.Unresolved;
                    if (srcGlobal.TryGetDefinition(out var definition))
                    {
                        dstDecl.definition = (GlobalIndex)defIdx;
                        ref IntermediateGlobalDefinitionData dstDef = ref globalDefinitions[defIdx++];
                        definition.values.CopyTo(GetBuffer(definition.values.Length, ref dstDef.values, ref writePos));
                    }
                    else
                    {
                        dstDecl.definition = GlobalIndex.Invalid;
                    }
                }

                // Write string data
                stringDataEntries.CopyTo(GetBuffer(stringDataEntries.Count, ref intermediateData->stringDataEntries, ref writePos));
                stringData.GetBytes().CopyTo(GetBuffer(stringData.Length, ref intermediateData->stringData, ref writePos));

                *(uint*)(baseAddress + writePos) = Constants.footerConstant;
                writePos += sizeof(uint);
                if (writePos != bytes.Length)
                {
                    throw new Exception("Failed to write data");
                }
            }
            return bytes;
        }

        /*public void Dump()
        {
            ReadOnlySpan<char> BuildOffsetString(IntermediateOffset offset)
            {
                System.Text.StringBuilder result = new();
                result.Append($"{GetName(offset.parentType)}:");
                bool first = true;
                foreach (var index in offset.address)
                {
                    if (!first)
                    {
                        result.Append('.');
                    }
                    result.Append(GetName(fields.Get(types.Get(offset.parentType).GetDefinitionSafe().fields[index]).identifier));
                    first = false;
                }
                return result.ToString();
            }
            ReadOnlySpan<char> BuildSignatureString(IntermediateSignature signature, ReadOnlySpan<char> functionName = default)
            {
                System.Text.StringBuilder result = new();
                result.Append($"{GetTypeName(types.Get(signature.returnType))}");
                if (functionName.Length > 0)
                {
                    result.Append($" {functionName}");
                }
                result.Append('(');
                bool first = true;
                foreach (var parameter in signature.parameters)
                {
                    if (!first)
                    {
                        result.Append(", ");
                    }
                    result.Append(GetTypeName(types.Get(parameter)));
                    first = false;
                }
                result.Append(')');
                return result.ToString();
            }
            ReadOnlySpan<char> GetTypeName(IntermediateType intermediateType)
            {
                if (intermediateType.flags.IsGeneratedType)
                {
                    var def = intermediateType.GetDefinitionSafe();

                    if (intermediateType.flags.IsPointerType)
                    {
                        return $"{GetTypeName(types.Get(def.generatedTypeInfo.pointerInfo.underlyingType))}*";
                    }
                    else if (intermediateType.flags.IsArrayType)
                    {
                        return $"{GetTypeName(types.Get(def.generatedTypeInfo.arrayInfo.underlyingType))}[{def.generatedTypeInfo.arrayInfo.arraySize}]";
                    }
                    else if (intermediateType.flags.IsSignatureType)
                    {
                        return $"{BuildSignatureString(signatures.Get(def.generatedTypeInfo.signatureInfo.signatureIndex))}*";
                    }
                    else
                    {
                        throw new InvalidOperationException();
                    }
                }
                else
                {
                    return GetName(intermediateType.identifier);
                }
            }

            Console.WriteLine("TYPES:");
            foreach (var type in types)
            {
                Console.WriteLine(GetTypeName(type));
                var typeFields = type.GetDefinitionSafe().fields;
                if (typeFields.Length > 0)
                {
                    Console.WriteLine("{");
                    foreach (var field in typeFields)
                    {
                        var fieldDef = fields.Get(field);
                        Console.WriteLine($"  {GetTypeName(types.Get(fieldDef.fieldType))} {GetName(fieldDef.identifier)}");
                    }
                    Console.WriteLine("}");
                }
            }
            Console.WriteLine();

            Console.WriteLine("METHODS:");
            foreach (var function in functions)
            {
                Console.WriteLine(BuildSignatureString(signatures.Get(function.signature), GetName(function.identifier)));
            }
            Console.WriteLine();

            Console.WriteLine("GLOBALS:");
            foreach (var global in globals)
            {
                var def = global.GetDefinitionSafe();
                if (global.constant)
                {
                    Console.Write("const ");
                }
                Console.Write($"{GetTypeName(types.Get(global.type))} {GetName(global.identifier)}");
                foreach (var value in def.values)
                {
                    Console.Write($" {value.ToString()}");
                }
                Console.WriteLine();
            }
            Console.WriteLine();

            Console.WriteLine("OFFSETS:");
            foreach (var offset in offsets)
            {
                Console.WriteLine(BuildOffsetString(offset));
            }
            Console.WriteLine();

            Console.WriteLine("SIGNATURES:");
            foreach (var signature in signatures)
            {
                Console.WriteLine(BuildSignatureString(signature));
            }
            Console.WriteLine();
        }*/
    }
}