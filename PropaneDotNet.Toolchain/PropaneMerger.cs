using PropaneDotNet.Core;
using System;
using System.Collections.Generic;

namespace PropaneDotNet.Toolchain
{
    public class PropaneMerger
    {
        private readonly Buffer<IndexType> signatureTranslations = new();
        private readonly Buffer<IndexType> offsetTranslations = new();
        private readonly Buffer<IndexType> typeTranslations = new();
        private readonly Buffer<IndexType> functionTranslations = new();
        private readonly Buffer<IndexType> globalTranslations = new();

        private readonly List<IntermediateType.Definition> untranslatedTypes = new();
        private readonly List<(TypeIndex type, IntermediateType.Definition dst, IntermediateType.Definition src)> uncheckedImports = new();
        private readonly List<IntermediateFunction.Definition> untranslatedFunctions = new();
        private readonly List<IntermediateGlobal.Definition> untranslatedGlobals = new();

        private readonly Dictionary<BinaryKey, IntermediateSignature> signatureLookup = new();
        private readonly Dictionary<BinaryKey, IntermediateOffset> offsetLookup = new();

        private readonly BinaryWriter binaryKeyBuilder = new();


        private void MergeIntermediates(PropaneIntermediate dstIntermediate, PropaneIntermediate srcIntermediate, bool importOnly)
        {
            TypeIndex TranslateTypeIndex(TypeIndex index) => (TypeIndex)typeTranslations[(int)index];
            FunctionIndex TranslateFunctionIndex(FunctionIndex index) => (FunctionIndex)functionTranslations[(int)index];
            GlobalIndex TranslateGlobalIndex(GlobalIndex index) => (GlobalIndex)globalTranslations[(int)index];
            SignatureIndex TranslateSignatureIndex(SignatureIndex index) => MergeSignature(srcIntermediate.signatures.Get(index)).index;

            IntermediateSignature MergeSignature(IntermediateSignature srcSignature)
            {
                IndexType translatedIndex = signatureTranslations.Get(srcSignature.index);
                if (translatedIndex != IndexType.Invalid)
                {
                    return dstIntermediate.signatures.Get(translatedIndex);
                }

                TypeIndex returnType = TranslateTypeIndex(srcSignature.returnType);
                Span<TypeIndex> parameters = stackalloc TypeIndex[srcSignature.parameters.Length];
                for (int i = 0; i < srcSignature.parameters.Length; i++)
                {
                    parameters[i] = TranslateTypeIndex(srcSignature.parameters[i]);
                }

                BinaryKey key = BinaryKeyUtility.MakeFromSignature(returnType, parameters, binaryKeyBuilder);

                if (!signatureLookup.TryGetValue(key, out var dstSignature))
                {
                    // Make new signature
                    SignatureIndex signatureIndex = (SignatureIndex)dstIntermediate.signatures.Count;
                    Utility.ValidateIndexLimit(signatureIndex);

                    signatureLookup[key] = dstSignature = new(signatureIndex, returnType, parameters, key);
                    dstIntermediate.signatures.Add(dstSignature);
                    signatureTranslations[(int)srcSignature.index] = dstSignature.index;
                }

                return dstSignature;
            }
            IntermediateOffset MergeOffset(IntermediateOffset srcOffset)
            {
                IndexType translatedIndex = offsetTranslations.Get(srcOffset.index);
                if (translatedIndex != IndexType.Invalid)
                {
                    return dstIntermediate.offsets.Get(translatedIndex);
                }

                TypeIndex parentType = TranslateTypeIndex(srcOffset.parentType);

                BinaryKey key = BinaryKeyUtility.MakeFromOffset(parentType, srcOffset.address, binaryKeyBuilder);

                if (!offsetLookup.TryGetValue(key, out var dstOffset))
                {
                    // Make new offset
                    OffsetIndex offsetIndex = (OffsetIndex)dstIntermediate.offsets.Count;
                    Utility.ValidateIndexLimit(offsetIndex);

                    TypeIndex fieldType = TranslateTypeIndex(srcOffset.fieldType);
                    offsetLookup[key] = dstOffset = new(offsetIndex, parentType, fieldType, srcOffset.address, key);
                    dstIntermediate.offsets.Add(dstOffset);
                    offsetTranslations[(int)srcOffset.index] = offsetIndex;
                }

                return dstOffset;
            }

            ExtendedTypeFlags importFlag = importOnly ? ExtendedTypeFlags.IsImport : ExtendedTypeFlags.None;

            TypeIndex GetNextTypeIndex()
            {
                var result = (TypeIndex)dstIntermediate.types.Count;
                Utility.ValidateIndexLimit(result);
                return result;
            }
            FunctionIndex GetNextFunctionIndex()
            {
                var result = (FunctionIndex)dstIntermediate.functions.Count;
                Utility.ValidateIndexLimit(result);
                return result;
            }
            FieldIndex GetNextFieldIndex()
            {
                var result = (FieldIndex)dstIntermediate.fields.Count;
                Utility.ValidateIndexLimit(result);
                return result;
            }
            ParameterIndex GetNextParameterIndex()
            {
                var result = (ParameterIndex)dstIntermediate.parameters.Count;
                Utility.ValidateIndexLimit(result);
                return result;
            }
            GlobalIndex GetNextGlobalIndex()
            {
                var result = (GlobalIndex)dstIntermediate.globals.Count;
                Utility.ValidateIndexLimit(result);
                return result;
            }
            ref Database<IIntermediateDeclaration>.Entry TranslateIdentifierEntry(IdentifierIndex identifier)
            {
                return ref dstIntermediate.database.GetOrCreateEntry(srcIntermediate.GetName(identifier));
            }
            IdentifierIndex TranslateIdentifierIndex(IdentifierIndex identifier)
            {
                if (identifier != IdentifierIndex.Invalid)
                {
                    identifier = dstIntermediate.database.GetOrCreateEntry(srcIntermediate.GetName(identifier)).index;
                }
                return identifier;
            }

            signatureTranslations.InitializeTranslateBuffer(srcIntermediate.signatures.Count);
            offsetTranslations.InitializeTranslateBuffer(srcIntermediate.offsets.Count);
            typeTranslations.InitializeTranslateBuffer(srcIntermediate.types.Count);
            functionTranslations.InitializeTranslateBuffer(srcIntermediate.functions.Count);
            globalTranslations.InitializeTranslateBuffer(srcIntermediate.globals.Count);

            untranslatedTypes.Clear();
            uncheckedImports.Clear();
            untranslatedFunctions.Clear();
            untranslatedGlobals.Clear();

            for (int i = 0; i < BaseTypes.BaseTypeCount; i++)
            {
                typeTranslations[i] = (TypeIndex)i;
            }

            // Merge user types
            foreach (var src in srcIntermediate.types)
            {
                if (!src.IsBaseType && !src.flags.IsGeneratedType)
                {
                    ref var entry = ref TranslateIdentifierEntry(src.identifier);
                    TypeIndex newIndex;
                    if (entry.value is IntermediateType dst)
                    {
                        newIndex = dst.index;

                        if (src.flags.IsDefined)
                        {
                            var srcDef = src.GetDefinitionSafe();
                            if (!dst.flags.IsDefined)
                            {
                                dst.flags = src.flags.Unresolved | ExtendedTypeFlags.IsDefined | importFlag;
                                untranslatedTypes.Add(dst.CopyDefinition(srcDef));
                            }
                            else if (src.flags.IsImport || dst.flags.IsImport)
                            {
                                // Ensure import has the same field types
                                var dstDef = dst.GetDefinitionSafe();
                                if (srcDef.fields.Length != dstDef.fields.Length)
                                {
                                    throw new Exception($"Field count mismatch between imports for type '{dstIntermediate.GetName(dst)}'");
                                }
                                if (srcDef.desiredPacking != dstDef.desiredPacking)
                                {
                                    throw new Exception($"Type packing mismatch between imports for type '{dstIntermediate.GetName(dst)}'");
                                }
                                uncheckedImports.Add((dst.index, dstDef, srcDef));
                            }
                            else
                            {
                                throw new Exception($"Type '{dstIntermediate.database.GetName(entry.index)}' (%) has already been defined (see %)");
                            }
                        }
                    }
                    else if (entry.value == null)
                    {
                        newIndex = GetNextTypeIndex();
                        dst = new(entry.index, newIndex);
                        if (src.flags.IsDefined)
                        {
                            untranslatedTypes.Add(dst.CopyDefinition(src.GetDefinitionSafe()));
                        }
                        dst.flags = src.flags.Unresolved | importFlag;
                        dstIntermediate.types.Add(dst);
                        entry.value = dst;
                    }
                    else
                    {
                        throw new Exception($"Definition of type '{dstIntermediate.GetName(entry.index)}' (%) collides with previous definition (see %)");
                    }
                    typeTranslations[(int)src.index] = newIndex;
                }
            }

            // Merge generated types
            foreach (var src in srcIntermediate.types)
            {
                if (!src.IsBaseType && src.flags.IsGeneratedType)
                {
                    var srcDef = src.GetDefinitionSafe();
                    if (src.flags.IsPointerType)
                    {
                        IntermediateType underlyingType = dstIntermediate.types.Get(TranslateTypeIndex(srcDef.generatedTypeInfo.pointerInfo.underlyingType));

                        if (underlyingType.pointerType == TypeIndex.Invalid)
                        {
                            // Create pointer type
                            TypeIndex pointerTypeIndex = GetNextTypeIndex();
                            Utility.ValidateIndexLimit(pointerTypeIndex);

                            IntermediateType pointerType = IntermediateType.MakePointer(pointerTypeIndex, underlyingType.index);
                            underlyingType.pointerType = pointerTypeIndex;
                            dstIntermediate.types.Add(pointerType);
                        }

                        typeTranslations[(int)src.index] = underlyingType.pointerType;
                    }
                    else if (src.flags.IsArrayType)
                    {
                        IntermediateType underlyingType = dstIntermediate.types.Get(TranslateTypeIndex(srcDef.generatedTypeInfo.arrayInfo.underlyingType));

                        if (!underlyingType.arrayTypes.TryGetValue(srcDef.generatedTypeInfo.arrayInfo.arraySize, out TypeIndex arrayTypeIndex))
                        {
                            // Create array type
                            arrayTypeIndex = GetNextTypeIndex();

                            IntermediateType arrayType = IntermediateType.MakeArray(arrayTypeIndex, underlyingType.index, srcDef.generatedTypeInfo.arrayInfo.arraySize);
                            underlyingType.arrayTypes[srcDef.generatedTypeInfo.arrayInfo.arraySize] = arrayTypeIndex;
                            dstIntermediate.types.Add(arrayType);
                        }

                        typeTranslations[(int)src.index] = arrayTypeIndex;
                    }
                    else if (src.flags.IsSignatureType)
                    {
                        IntermediateSignature signature = MergeSignature(srcIntermediate.signatures.Get(srcDef.generatedTypeInfo.signatureInfo.signatureIndex));

                        if (signature.signatureType == TypeIndex.Invalid)
                        {
                            TypeIndex signatureTypeIndex = GetNextTypeIndex();

                            IntermediateType signatureType = IntermediateType.MakeSignature(signatureTypeIndex, signature.index);
                            signature.signatureType = signatureTypeIndex;
                            dstIntermediate.types.Add(signatureType);
                        }

                        typeTranslations[(int)src.index] = signature.signatureType;
                    }
                    else
                    {
                        throw new InvalidOperationException();
                    }
                }
            }

            // Translate type fields
            foreach (var type in untranslatedTypes)
            {
                for (int i = 0; i < type.fields.Length; i++)
                {
                    IntermediateField srcField = srcIntermediate.fields.Get(type.fields[i]);

                    FieldIndex fieldIndex = GetNextFieldIndex();
                    IntermediateField dst = new(
                        TranslateIdentifierEntry(srcField.identifier).index,
                        fieldIndex,
                        TranslateTypeIndex(srcField.fieldType),
                        TranslateTypeIndex(srcField.declaringType))
                    {
                        flags = srcField.flags.Unresolved | importFlag
                    };
                    dstIntermediate.fields.Add(dst);

                    type.fields[i] = fieldIndex;
                }
            }

            // Validate import fields
            foreach (var pair in uncheckedImports)
            {
                for (int i = 0; i < pair.dst.fields.Length; i++)
                {
                    IntermediateField dstField = dstIntermediate.fields.Get(pair.dst.fields[i]);
                    IntermediateField srcField = srcIntermediate.fields.Get(pair.src.fields[i]);
                    TypeIndex srcType = TranslateTypeIndex(srcField.fieldType);
                    if (dstField.fieldType != srcType)
                    {
                        throw new Exception($"Field type mismatch for field {i} ('{dstIntermediate.GetName(dstField.fieldType)}' != '{dstIntermediate.GetName(srcType)}') between imports for type '{dstIntermediate.GetName(pair.type)}'");
                    }
                }
            }

            // Merge functions
            foreach (var src in srcIntermediate.functions)
            {
                ref var entry = ref TranslateIdentifierEntry(src.identifier);
                FunctionIndex newIndex;
                if (entry.value is IntermediateFunction dst)
                {
                    newIndex = dst.index;

                    if (dst.signature != TranslateSignatureIndex(src.signature))
                    {
                        throw new Exception("Signature differs between declarations for function %");
                    }

                    if (src.flags.IsDefined)
                    {
                        var srcDef = src.GetDefinitionSafe();
                        if (!dst.flags.IsDefined)
                        {
                            if (!importOnly)
                            {
                                dst.flags = src.flags.Unresolved | ExtendedTypeFlags.IsDefined;
                                untranslatedFunctions.Add(dst.CopyDefinition(srcDef));
                            }
                            else
                            {
                                dst.flags = src.flags.Unresolved & ~ExtendedTypeFlags.IsDefined;
                            }
                        }
                        else if (!src.flags.IsImport && !dst.flags.IsImport)
                        {
                            throw new Exception($"Function '{dstIntermediate.GetName(entry.index)}' (%) has already been defined (see %)");
                        }
                    }
                }
                else if (entry.value == null)
                {
                    newIndex = GetNextFunctionIndex();
                    dst = new(entry.index, newIndex, TranslateSignatureIndex(src.signature));
                    if (src.flags.IsDefined)
                    {
                        if (!importOnly)
                        {
                            dst.flags |= src.flags.Unresolved;
                            untranslatedFunctions.Add(dst.CopyDefinition(src.GetDefinitionSafe()));
                        }
                        else
                        {
                            dst.flags = src.flags.Unresolved & ~ExtendedTypeFlags.IsDefined;
                        }
                    }
                    else
                    {
                        dst.flags = src.flags.Unresolved;
                    }
                    dstIntermediate.functions.Add(dst);
                    entry.value = dst;
                }
                else
                {
                    throw new Exception($"Definition of function '{dstIntermediate.GetName(entry.index)}' (%) collides with previous definition (see %)");
                }
                functionTranslations[(int)src.index] = newIndex;
            }

            // Merge user globals
            foreach (var src in srcIntermediate.globals)
            {
                ref var entry = ref TranslateIdentifierEntry(src.identifier);
                GlobalIndex newIndex;
                if (entry.value is IntermediateGlobal dst)
                {
                    newIndex = dst.index;

                    if (dst.type != TranslateTypeIndex(src.type))
                    {
                        throw new Exception("Type differs between declarations for global %");
                    }
                    if (dst.flags.IsConstant != src.flags.IsConstant)
                    {
                        throw new Exception("Inconsistent constant between declarations for global %");
                    }

                    if (src.flags.IsDefined)
                    {
                        var srcDef = src.GetDefinitionSafe();
                        if (!dst.flags.IsDefined)
                        {
                            if (!importOnly)
                            {
                                dst.flags = src.flags.Unresolved | ExtendedTypeFlags.IsDefined;
                                untranslatedGlobals.Add(dst.CopyDefinition(src.GetDefinitionSafe()));
                            }
                            else
                            {
                                dst.flags = src.flags.Unresolved & ~ExtendedTypeFlags.IsDefined;
                            }
                        }
                        else if (!src.flags.IsImport && !dst.flags.IsImport)
                        {
                            throw new Exception($"Global '{dstIntermediate.GetName(entry.index)}' (%) has already been defined (see %)");
                        }
                    }
                }
                else if (entry.value == null)
                {
                    newIndex = GetNextGlobalIndex();
                    dst = new(entry.index, newIndex, TranslateTypeIndex(src.type));
                    if (src.flags.IsDefined)
                    {
                        if (!importOnly)
                        {
                            dst.flags = src.flags.Unresolved;
                            untranslatedGlobals.Add(dst.CopyDefinition(src.GetDefinitionSafe()));
                        }
                        else
                        {
                            dst.flags = src.flags.Unresolved & ~ExtendedTypeFlags.IsDefined;
                        }
                    }
                    else
                    {
                        dst.flags = src.flags.Unresolved;
                    }
                    dstIntermediate.globals.Add(dst);
                    entry.value = dst;
                }
                else
                {
                    throw new Exception($"Definition of global '{dstIntermediate.GetName(entry.index)}' (%) collides with previous definition (see %)");
                }
                globalTranslations[(int)src.index] = newIndex;
            }

            // Translate function data
            foreach (var function in untranslatedFunctions)
            {
                for (int i = 0; i < function.parameters.Length; i++)
                {
                    IntermediateParameter srcParameter = srcIntermediate.parameters.Get(function.parameters[i]);

                    ParameterIndex parameterIndex = GetNextParameterIndex();
                    IntermediateParameter dst = new(
                        TranslateIdentifierIndex(srcParameter.identifier),
                        parameterIndex,
                        TranslateTypeIndex(srcParameter.parameterType),
                        TranslateFunctionIndex(srcParameter.declaringFunction))
                    {
                        flags = srcParameter.flags.Unresolved,
                    };
                    dstIntermediate.parameters.Add(dst);

                    function.parameters[i] = parameterIndex;
                }
                for (int i = 0; i < function.stack.Length; i++)
                {
                    function.stack[i] = TranslateTypeIndex(function.stack[i]);
                }
                for (int i = 0; i < function.unresolved.Length; i++)
                {
                    ref UnresolvedIndex unresolvedIndex = ref function.unresolved[i];
                    switch (unresolvedIndex.Type)
                    {
                        case UnresolvedType.Function:
                            unresolvedIndex = new(UnresolvedType.Function, TranslateFunctionIndex((FunctionIndex)unresolvedIndex.Index));
                            break;
                        case UnresolvedType.Global:
                            unresolvedIndex = new(UnresolvedType.Global, TranslateGlobalIndex((GlobalIndex)unresolvedIndex.Index));
                            break;
                        case UnresolvedType.Offset:
                            unresolvedIndex = new(UnresolvedType.Offset, MergeOffset(srcIntermediate.offsets.Get((OffsetIndex)unresolvedIndex.Index)).index);
                            break;
                        case UnresolvedType.Type:
                            unresolvedIndex = new(UnresolvedType.Type, TranslateTypeIndex((TypeIndex)unresolvedIndex.Index));
                            break;
                        default:
                            throw new Exception("Malformed lookup index type");
                    }
                }
            }

            // Translate global data
            foreach (var global in untranslatedGlobals)
            {
                // Translate global indices in initializers
                for (int i = 0; i < global.values.Length; i++)
                {
                    ref Argument arg = ref global.values[i];
                    if (arg.header.Type == ArgumentType.Global)
                    {
                        if (arg.header.FunctionAddressFlag)
                        {
                            arg.header.Index = (uint)TranslateFunctionIndex((FunctionIndex)arg.header.Index);
                        }
                        else
                        {
                            arg.header.Index = (uint)TranslateGlobalIndex((GlobalIndex)arg.header.Index);
                        }
                    }
                    if (arg.header.Modifier == ArgumentModifier.DirectField)
                    {
                        arg.literal.offset = MergeOffset(srcIntermediate.offsets.Get(arg.literal.offset)).index;
                    }
                    if (arg.header.Type == ArgumentType.Constant && arg.header.Prefix == ArgumentPrefix.SizeOf)
                    {
                        arg.header.Index = (uint)TranslateTypeIndex((TypeIndex)arg.header.Index);
                    }
                }
            }
        }

        internal PropaneIntermediate Merge(ReadOnlySpan<PropaneIntermediate> intermediates, bool importOnly)
        {
            if (intermediates.Length > 0)
            {
                PropaneIntermediate result = new(intermediates[0], importOnly);
                if (intermediates.Length > 1)
                {
                    signatureLookup.Clear();
                    foreach (var signature in result.signatures) signatureLookup[signature.key] = signature;
                    offsetLookup.Clear();
                    foreach (var offset in result.offsets) offsetLookup[offset.key] = offset;

                    for (int i = 1; i < intermediates.Length; i++)
                    {
                        MergeIntermediates(result, intermediates[i], importOnly);
                    }
                }
                return result;
            }
            else
            {
                return new();
            }
        }

        public PropaneIntermediate Merge(ReadOnlySpan<PropaneIntermediate> intermediates)
        {
            return Merge(intermediates, false);
        }
        public PropaneIntermediate Merge(params PropaneIntermediate[] intermediates)
        {
            return Merge(intermediates.AsSpan(), false);
        }
    }
}