using PropaneDotNet.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PropaneDotNet.Toolchain
{
    public enum IdentifierType
    {
        Undefined,
        Type,
        Function,
        Global,
    }

    public class PropaneGeneratorException(string? message) : PropaneException(message)
    {

    }

    public class PropaneGenerator
    {
        private PropaneGeneratorException MakeException(string msg)
        {
            return new(msg);
        }
        private PropaneGeneratorException MakeDeclarationCollisionException(IdentifierIndex identifier, IIntermediateDeclaration decl)
        {
            string declName = decl switch
            {
                IntermediateGlobal global => $" of global '{intermediate.database.GetName(global.identifier)}'",
                IntermediateType type => $" of type '{intermediate.database.GetName(type.identifier)}'",
                IntermediateFunction function => $" of function '{intermediate.database.GetName(function.identifier)}'",
                _ => string.Empty,
            };
            throw MakeException($"Declaration of identifier '{intermediate.database.GetName(identifier)}' collides with previous declaration{declName}");
        }

        private const uint InvalidLabelPosition = ~0u;

        public sealed class TypeWriter : IDisposable
        {
            private PropaneGeneratorException MakeException(string msg)
            {
                return new($"Definition of type '{Intermediate.GetName(index)}': {msg}");
            }

            internal TypeWriter(PropaneGenerator generator, IntermediateType type)
            {
                this.generator = generator;
                this.type = type;
                definition = type.GetDefinitionSafe();

                identifier = type.identifier;
                index = type.index;
            }

            public void Dispose()
            {
                try
                {
                    type.flags |= (TypeFlags)ExtendedTypeFlags.IsDefined;
                    if (fields != null)
                    {
                        definition.fields = fields.ToArray();
                    }
                    generator.FinalizeType(this);
                }
                finally
                {
                    Release();
                }
            }
            internal void Release()
            {
                generator = null!;
                type = null!;
                definition = null!;
            }

            internal PropaneGenerator generator;
            internal IntermediateType type;
            internal IntermediateType.Definition definition;
            private PropaneIntermediate Intermediate => generator.intermediate;

            private readonly List<FieldIndex> fields = new();
            private readonly HashSet<IdentifierIndex> fieldNames = new();

            public readonly IdentifierIndex identifier;
            public readonly TypeIndex index;

            private FieldIndex AddField(TypeIndex fieldType, IdentifierIndex identifier)
            {
                var intermediate = Intermediate;
                if (fieldType == TypeIndex.Void)
                {
                    throw MakeException("Void type is not valid as a field type");
                }
                intermediate.types.ValidateIndex(fieldType);

                if (fields.Count == Constants.MaxTypeFieldCount)
                {
                    throw MakeException("Max field count reached");
                }

                if (!fieldNames.Add(identifier))
                {
                    throw MakeException($"Field '{intermediate.GetName(identifier)}' has already been defined");
                }

                FieldIndex fieldIndex = (FieldIndex)intermediate.fields.Count;
                Utility.ValidateIndexLimit(fieldIndex);

                IntermediateField field = new(identifier, fieldIndex, fieldType, index);
                intermediate.fields.Add(field);
                fields.Add(fieldIndex);

                generator.fieldLookup[MakeFieldLookup(index, identifier)] = field;

                return fieldIndex;
            }
            public FieldIndex DeclareField(TypeIndex type, IdentifierIndex name)
            {
                Intermediate.database.ValidateIndex(name);
                return AddField(type, name);
            }
            public FieldIndex DeclareField(TypeIndex type, ReadOnlySpan<char> name)
            {
                return AddField(type, Intermediate.database.GetOrCreateEntry(name).index);
            }
        }

        public sealed class FunctionWriter : IValidationContext, IDisposable
        {
            private PropaneGeneratorException MakeException(string msg)
            {
                return new($"Definition of function '{Intermediate.GetName(index)}': {msg}");
            }

            internal FunctionWriter(PropaneGenerator generator, IntermediateFunction function, IntermediateSignature signature)
            {
                this.generator = generator;
                this.function = function;
                functionSignature = signature;
                this.signature = signature.index;
                definition = function.GetDefinitionSafe();
                expectsReturnValue = signature.returnType != TypeIndex.Void;

                int parameterCount = signature.parameters.Length;
                if (parameterCount > 0)
                {
                    var intermediate = Intermediate;
                    definition.parameters = new ParameterIndex[parameterCount];
                    for (int i = 0; i < parameterCount; i++)
                    {
                        ParameterIndex parameterIndex = (ParameterIndex)intermediate.parameters.Count;
                        Utility.ValidateIndexLimit(parameterIndex);

                        definition.parameters[i] = parameterIndex;
                        intermediate.parameters.Add(new(IdentifierIndex.Invalid, parameterIndex, signature.parameters[i], function.index));
                    }
                }

                identifier = function.identifier;
                index = function.index;
            }

            public void Dispose()
            {
                try
                {
                    function.flags |= (TypeFlags)ExtendedTypeFlags.IsDefined;
                    generator.FinalizeFunction(this);

                    if (unresolvedBranches.Count > 0)
                    {
                        SortedSet<uint> uniqueLabelsSorted = new();
                        foreach (var pair in unresolvedBranches)
                        {
                            ref var labelEntry = ref labels.GetSafeEntryRef((IdentifierIndex)pair.Key);
                            if (labelEntry.value == InvalidLabelPosition)
                            {
                                throw MakeException($"Undefined label '{labels.GetName(labelEntry.index)}'");
                            }
                            uniqueLabelsSorted.Add(labelEntry.value);
                            pair.Value.position = labelEntry.value;
                        }

                        definition.labels = uniqueLabelsSorted.ToArray();

                        uint idx = 0;
                        Dictionary<uint, LabelIndex> labelLookup = new();
                        foreach (var position in uniqueLabelsSorted)
                        {
                            labelLookup[position] = (LabelIndex)idx++;
                        }

                        unsafe
                        {
                            fixed (byte* bytecodePtr = bytecode.AsSpan())
                            {
                                foreach (var pair in unresolvedBranches)
                                {
                                    LabelIndex translatedIndex = labelLookup[pair.Value.position];
                                    foreach (var writePos in pair.Value)
                                    {
                                        *(LabelIndex*)(bytecodePtr + writePos) = translatedIndex;
                                    }
                                }
                            }
                        }
                    }
                    else
                    {
                        definition.labels = [];
                    }

                    if (expectsReturnValue)
                    {
                        if (lastReturn != WriteOffset || lastReturn == 0 || (definition.labels.Length > 0 && definition.labels[^1] == WriteOffset))
                        {
                            throw MakeException($"Function is expecting a return value");
                        }
                    }

                    definition.bytecode = bytecode.ToArray();
                    definition.stack = stack.ToArray();
                    definition.unresolved = unresolved.ToArray();
                }
                finally
                {
                    Release();
                }
            }
            internal void Release()
            {
                generator = null!;
                function = null!;
                definition = null!;
            }

            internal PropaneGenerator generator;
            internal IntermediateFunction function;
            internal IntermediateFunction.Definition definition;
            internal IntermediateSignature functionSignature;
            private PropaneIntermediate Intermediate => generator.intermediate;
            private uint WriteOffset => (uint)bytecode.Length;

            private readonly BinaryWriter bytecode = new();
            private readonly List<TypeIndex> stack = new();
            private readonly Database<uint> labels = new();
            internal sealed class UnresolvedBranch : List<uint>
            {
                public uint position = InvalidLabelPosition;
            }
            private readonly Dictionary<LabelIndex, UnresolvedBranch> unresolvedBranches = new();
            private readonly List<UnresolvedIndex> unresolved = new();
            private readonly Dictionary<UnresolvedIndex, uint> unresolvedLookup = new();

            public readonly IdentifierIndex identifier;
            public readonly FunctionIndex index;
            public readonly SignatureIndex signature;

            private TypeIndex lastReturnValue = TypeIndex.Void;
            private uint lastReturn;
            private readonly bool expectsReturnValue;


            public void Push(ReadOnlySpan<TypeIndex> types)
            {
                foreach (var type in types)
                {
                    if (type == TypeIndex.Void)
                    {
                        throw MakeException("Void type is not valid as a stack variable type");
                    }
                    Intermediate.types.ValidateIndex(type);
                }
                foreach (var type in types)
                {
                    stack.Add(type);
                }
            }
            public StackVariableReference Push(TypeIndex type)
            {
                if (type == TypeIndex.Void)
                {
                    throw MakeException("Void type is not valid as a stack variable type");
                }
                Intermediate.types.ValidateIndex(type);
                uint index = (uint)stack.Count;
                stack.Add(type);
                return new(index);
            }

            public LabelIndex DeclareLabel(ReadOnlySpan<char> name)
            {
                ref var entry = ref labels.GetOrCreateEntry(name, out bool created);
                if (!created)
                {
                    throw MakeException($"Label '{name}' has already been declared");
                }
                LabelIndex next = (LabelIndex)entry.index;
                entry.value = InvalidLabelPosition;
                return next;
            }
            public void WriteLabel(LabelIndex label)
            {
                ref var labelEntry = ref labels.GetSafeEntryRef((IdentifierIndex)label);

                if (labelEntry.value != InvalidLabelPosition)
                {
                    throw MakeException($"Label '{label}' has already been defined");
                }

                labelEntry.value = WriteOffset;

                ClearReturnValue();
            }


            private void SetReturnValue(TypeIndex type)
            {
                lastReturnValue = type;
            }
            private void ClearReturnValue()
            {
                lastReturnValue = TypeIndex.Void;
            }


            private void AppendBytecode<T>(T value) where T : unmanaged
            {
                bytecode.Write(value);
            }

            private void WriteArgument(ValidatedArgument argument)
            {
                AppendBytecode(argument.header);

                switch (argument.header.Modifier)
                {
                    case ArgumentModifier.DirectField:
                    case ArgumentModifier.IndirectField:
                        UnresolvedIndex unresolvedIndex = new(UnresolvedType.Offset, argument.literal.offset);
                        if (!unresolvedLookup.TryGetValue(unresolvedIndex, out var lookupIndex))
                        {
                            unresolvedLookup[unresolvedIndex] = lookupIndex = (uint)unresolved.Count;
                            unresolved.Add(unresolvedIndex);
                        }
                        argument.literal.offset = (OffsetIndex)lookupIndex;
                        AppendBytecode(lookupIndex);
                        break;

                    case ArgumentModifier.Index:
                        AppendBytecode(argument.literal.index);
                        break;
                }
            }
            private void WriteOperand(ValidatedArgument argument)
            {
                if (argument.header.Type == ArgumentType.Constant)
                {
                    AppendBytecode(argument.header);
                    bytecode.Write(Utility.GetConstantType(argument.header.ConstantType), argument.literal);
                }
                else
                {
                    WriteArgument(argument);
                }
            }

            private void WriteBranchTarget(LabelIndex label)
            {
                if (unresolvedBranches.TryGetValue(label, out var unresolved))
                {
                    unresolved.Add(WriteOffset);
                }
                else
                {
                    unresolvedBranches[label] = [WriteOffset];
                }

                AppendBytecode(LabelIndex.Invalid);
            }

            private void WriteExpression(OpCode op, ValidatedArgument lhs)
            {
                AppendBytecode(op);
                WriteArgument(lhs);
            }
            private void WriteExpression(OpCode op, ValidatedArgument lhs, ValidatedArgument rhs)
            {
                AppendBytecode(op);
                WriteArgument(lhs);
                WriteOperand(rhs);
            }
            private void WriteExpression(OpCode op, LabelIndex label, ValidatedArgument lhs)
            {
                AppendBytecode(op);
                WriteBranchTarget(label);
                WriteArgument(lhs);
            }
            private void WriteExpression(OpCode op, LabelIndex label, ValidatedArgument lhs, ValidatedArgument rhs)
            {
                AppendBytecode(op);
                WriteBranchTarget(label);
                WriteArgument(lhs);
                WriteOperand(rhs);
            }

            private void WriteAri(OpCode op, Argument lhs)
            {
                ValidatedArgument validatedLhs = ValidateArgument(lhs, true);

                Intermediate.ValidateAri(op, validatedLhs.resultType, validatedLhs);
                WriteExpression(op, validatedLhs);
            }
            private void WriteAri(OpCode op, Argument lhs, Argument rhs)
            {
                ValidatedArgument validatedLhs = ValidateArgument(lhs, true);
                ValidatedArgument validatedRhs = ValidateOperand(rhs, false, validatedLhs.resultType);

                Intermediate.ValidateAri(op, validatedLhs.resultType, validatedRhs);
                WriteExpression(op, validatedLhs, validatedRhs);
            }
            private void WritePtr(OpCode op, Argument lhs, Argument rhs)
            {
                ValidatedArgument validatedLhs = ValidateArgument(lhs, true);
                ValidatedArgument validatedRhs = ValidateOperand(rhs, false, validatedLhs.resultType);

                Intermediate.ValidatePari(validatedLhs.resultType, validatedRhs);
                WriteExpression(op, validatedLhs, validatedRhs);
            }
            private void WriteCmp(OpCode op, Argument lhs)
            {
                ValidatedArgument validatedLhs = ValidateArgument(lhs, false);

                Intermediate.ValidateCmp(op, validatedLhs.resultType, validatedLhs);
                AppendBytecode(op);
                WriteArgument(validatedLhs);
            }
            private void WriteCmp(OpCode op, Argument lhs, Argument rhs)
            {
                if (lhs == rhs)
                {
                    throw MakeException("Unable to use same argument as both destination and operand for this instruction");
                }

                ValidatedArgument validatedLhs = ValidateArgument(lhs, false);
                ValidatedArgument validatedRhs = ValidateOperand(rhs, false, validatedLhs.resultType);

                Intermediate.ValidateCmp(op, validatedLhs.resultType, validatedRhs);
                WriteExpression(op, validatedLhs, validatedRhs);
            }
            private void WriteComparisonBranch(OpCode op, LabelIndex label, Argument lhs)
            {
                labels.ValidateIndex((IdentifierIndex)label);

                ValidatedArgument validatedLhs = ValidateArgument(lhs, false);

                Intermediate.ValidateCmp(op - (OpCode.Br - (OpCode.Ceq - 1)), validatedLhs.resultType, validatedLhs);
                WriteExpression(op, label, validatedLhs);
            }
            private void WriteComparisonBranch(OpCode op, LabelIndex label, Argument lhs, Argument rhs)
            {
                if (lhs == rhs)
                {
                    throw MakeException("Unable to use same argument as both destination and operand for this instruction");
                }

                labels.ValidateIndex((IdentifierIndex)label);

                ValidatedArgument validatedLhs = ValidateArgument(lhs, false);
                ValidatedArgument validatedRhs = ValidateOperand(rhs, false, validatedLhs.resultType);

                Intermediate.ValidateCmp(op - (OpCode.Br - (OpCode.Ceq - 1)), validatedLhs.resultType, validatedRhs);
                WriteExpression(op, label, validatedLhs, validatedRhs);
            }


            public void WriteNoop()
            {
                AppendBytecode(OpCode.Noop);
            }

            public void WriteSet(Argument lhs, Argument rhs)
            {
                if (lhs == rhs)
                {
                    throw MakeException("Unable to use same argument as both destination and operand for this instruction");
                }

                ValidatedArgument validatedLhs = ValidateArgument(lhs, true);
                ValidatedArgument validatedRhs = ValidateOperand(rhs, true, validatedLhs.resultType);

                Intermediate.ValidateSet(validatedLhs.resultType, validatedRhs);
                WriteExpression(OpCode.Set, validatedLhs, validatedRhs);
            }
            public void WriteConv(Argument lhs, Argument rhs)
            {
                if (lhs == rhs)
                {
                    throw MakeException("Unable to use same argument as both destination and operand for this instruction");
                }

                ValidatedArgument validatedLhs = ValidateArgument(lhs, true);
                ValidatedArgument validatedRhs = ValidateOperand(rhs, true, validatedLhs.resultType);

                if (validatedLhs.resultType == validatedRhs.resultType)
                {
                    WriteExpression(OpCode.Set, validatedLhs, validatedRhs);
                }
                else
                {
                    Intermediate.ValidateConv(validatedLhs.resultType, validatedRhs);
                    WriteExpression(OpCode.Conv, validatedLhs, validatedRhs);
                }
            }

            public void WriteNot(Argument arg)
            {
                WriteAri(OpCode.Not, arg);
            }
            public void WriteNeg(Argument arg)
            {
                WriteAri(OpCode.Neg, arg);
            }
            public void WriteMul(Argument lhs, Argument rhs)
            {
                WriteAri(OpCode.Mul, lhs, rhs);
            }
            public void WriteDiv(Argument lhs, Argument rhs)
            {
                WriteAri(OpCode.Div, lhs, rhs);
            }
            public void WriteMod(Argument lhs, Argument rhs)
            {
                WriteAri(OpCode.Mod, lhs, rhs);
            }
            public void WriteAdd(Argument lhs, Argument rhs)
            {
                WriteAri(OpCode.Add, lhs, rhs);
            }
            public void WriteSub(Argument lhs, Argument rhs)
            {
                WriteAri(OpCode.Sub, lhs, rhs);
            }
            public void WriteLsh(Argument lhs, Argument rhs)
            {
                WriteAri(OpCode.Lsh, lhs, rhs);
            }
            public void WriteRsh(Argument lhs, Argument rhs)
            {
                WriteAri(OpCode.Rsh, lhs, rhs);
            }
            public void WriteAnd(Argument lhs, Argument rhs)
            {
                WriteAri(OpCode.And, lhs, rhs);
            }
            public void WriteXor(Argument lhs, Argument rhs)
            {
                WriteAri(OpCode.Xor, lhs, rhs);
            }
            public void WriteOr(Argument lhs, Argument rhs)
            {
                WriteAri(OpCode.Or, lhs, rhs);
            }

            public void WritePadd(Argument lhs, Argument rhs)
            {
                WritePtr(OpCode.Padd, lhs, rhs);
            }
            public void WritePsub(Argument lhs, Argument rhs)
            {
                WritePtr(OpCode.Psub, lhs, rhs);
            }
            public void WritePdif(Argument lhs, Argument rhs)
            {
                if (lhs == rhs)
                {
                    throw MakeException("Unable to use same argument as both destination and operand for this instruction");
                }

                ValidatedArgument validatedLhs = ValidateArgument(lhs, false);
                ValidatedArgument validatedRhs = ValidateOperand(rhs, false, validatedLhs.resultType);

                Intermediate.ValidatePdif(validatedLhs.resultType, validatedRhs);
                WriteExpression(OpCode.Pdif, validatedLhs, validatedRhs);
                SetReturnValue(BaseTypes.offsetType);
            }

            public void WriteCeq(Argument lhs, Argument rhs)
            {
                WriteCmp(OpCode.Ceq, lhs, rhs);
                SetReturnValue(TypeIndex.Int32);
            }
            public void WriteCne(Argument lhs, Argument rhs)
            {
                WriteCmp(OpCode.Cne, lhs, rhs);
                SetReturnValue(TypeIndex.Int32);
            }
            public void WriteCgt(Argument lhs, Argument rhs)
            {
                WriteCmp(OpCode.Cgt, lhs, rhs);
                SetReturnValue(TypeIndex.Int32);
            }
            public void WriteCge(Argument lhs, Argument rhs)
            {
                WriteCmp(OpCode.Cge, lhs, rhs);
                SetReturnValue(TypeIndex.Int32);
            }
            public void WriteClt(Argument lhs, Argument rhs)
            {
                WriteCmp(OpCode.Clt, lhs, rhs);
                SetReturnValue(TypeIndex.Int32);
            }
            public void WriteCle(Argument lhs, Argument rhs)
            {
                WriteCmp(OpCode.Cle, lhs, rhs);
                SetReturnValue(TypeIndex.Int32);
            }
            public void WriteCze(Argument arg)
            {
                WriteCmp(OpCode.Cze, arg);
                SetReturnValue(TypeIndex.Int32);
            }
            public void WriteCnz(Argument arg)
            {
                WriteCmp(OpCode.Cnz, arg);
                SetReturnValue(TypeIndex.Int32);
            }

            public void WriteBr(LabelIndex label)
            {
                labels.ValidateIndex((IdentifierIndex)label);

                AppendBytecode(OpCode.Br);
                WriteBranchTarget(label);

                ClearReturnValue();
            }
            public void WriteBeq(LabelIndex label, Argument lhs, Argument rhs)
            {
                WriteComparisonBranch(OpCode.Beq, label, lhs, rhs);
                ClearReturnValue();
            }
            public void WriteBne(LabelIndex label, Argument lhs, Argument rhs)
            {
                WriteComparisonBranch(OpCode.Bne, label, lhs, rhs);
                ClearReturnValue();
            }
            public void WriteBgt(LabelIndex label, Argument lhs, Argument rhs)
            {
                WriteComparisonBranch(OpCode.Bgt, label, lhs, rhs);

                ClearReturnValue();
            }
            public void WriteBge(LabelIndex label, Argument lhs, Argument rhs)
            {
                WriteComparisonBranch(OpCode.Bge, label, lhs, rhs);

                ClearReturnValue();
            }
            public void WriteBlt(LabelIndex label, Argument lhs, Argument rhs)
            {
                WriteComparisonBranch(OpCode.Blt, label, lhs, rhs);

                ClearReturnValue();
            }
            public void WriteBle(LabelIndex label, Argument lhs, Argument rhs)
            {
                WriteComparisonBranch(OpCode.Ble, label, lhs, rhs);

                ClearReturnValue();
            }
            public void WriteBze(LabelIndex label, Argument arg)
            {
                WriteComparisonBranch(OpCode.Bze, label, arg);

                ClearReturnValue();
            }
            public void WriteBnz(LabelIndex label, Argument arg)
            {
                WriteComparisonBranch(OpCode.Bnz, label, arg);

                ClearReturnValue();
            }

            public void WriteSw(Argument arg, ReadOnlySpan<LabelIndex> switchLabels)
            {
                if (switchLabels.Length == 0)
                {
                    throw MakeException("Array length cannot be zero");
                }
                foreach (var label in switchLabels)
                {
                    labels.ValidateIndex((IdentifierIndex)label);
                }

                ValidatedArgument validatedArg = ValidateArgument(arg, false);
                if (!BaseTypes.IsIntegral(validatedArg.resultType))
                {
                    throw MakeException($"Non-integral type '{Intermediate.GetName(validatedArg.resultType)}' is not valid for switch instruction");
                }

                AppendBytecode(OpCode.Sw);
                WriteArgument(validatedArg);
                AppendBytecode((uint)switchLabels.Length);
                foreach (var label in switchLabels)
                {
                    WriteBranchTarget(label);
                }

                ClearReturnValue();
            }

            public void WriteCall(FunctionIndex functionIndex, ReadOnlySpan<Argument> callArgs)
            {
                IntermediateFunction callFunction = Intermediate.functions.GetSafe(functionIndex);
                if (callArgs.Length > Constants.MaxFunctionParameterCount)
                {
                    throw MakeException($"Function argument count exceeds maximum ({callArgs.Length}/{Constants.MaxFunctionParameterCount})");
                }
                IntermediateSignature signature = Intermediate.signatures.Get(callFunction.signature);

                Span<ValidatedArgument> modifiedArgs = stackalloc ValidatedArgument[callArgs.Length];
                if (ValidateCallArgs(callArgs, signature.parameters, modifiedArgs))
                {
                    AppendBytecode(OpCode.Call);

                    UnresolvedIndex unresolvedIndex = new(UnresolvedType.Function, functionIndex);
                    if (!unresolvedLookup.TryGetValue(unresolvedIndex, out var lookupIndex))
                    {
                        unresolvedLookup[unresolvedIndex] = lookupIndex = (uint)unresolved.Count;
                        unresolved.Add(unresolvedIndex);
                    }
                    AppendBytecode(lookupIndex);

                    AppendBytecode((byte)modifiedArgs.Length);
                    foreach (var arg in modifiedArgs)
                    {
                        WriteOperand(arg);
                    }

                    SetReturnValue(signature.returnType);
                }
            }
            public void WriteCallv(Argument arg, ReadOnlySpan<Argument> callArgs)
            {
                if (callArgs.Length > Constants.MaxFunctionParameterCount)
                {
                    throw MakeException($"Function argument count exceeds maximum ({callArgs.Length}/{Constants.MaxFunctionParameterCount})");
                }

                ValidatedArgument validatedArg = ValidateArgument(arg, false);
                IntermediateType signatureType = Intermediate.types.Get(validatedArg.resultType);
                if (!signatureType.flags.IsSignatureType)
                {
                    throw MakeException("Virtual call argument must be a function pointer");
                }
                IntermediateSignature signature = Intermediate.signatures.Get(signatureType.GetDefinitionSafe().generatedTypeInfo.signatureInfo.signatureIndex);

                Span<ValidatedArgument> modifiedArgs = stackalloc ValidatedArgument[callArgs.Length];
                if (ValidateCallArgs(callArgs, signature.parameters, modifiedArgs))
                {
                    AppendBytecode(OpCode.Callv);
                    WriteArgument(validatedArg);

                    AppendBytecode((byte)modifiedArgs.Length);
                    foreach (var callArg in modifiedArgs)
                    {
                        WriteOperand(callArg);
                    }

                    SetReturnValue(signature.returnType);
                }
            }
            public void WriteRet()
            {
                if (expectsReturnValue)
                {
                    throw MakeException($"Function return value does not match declaration");
                }

                AppendBytecode(OpCode.Ret);

                lastReturn = WriteOffset;
            }
            public void WriteRetv(Argument arg)
            {
                if (!expectsReturnValue)
                {
                    throw MakeException($"Function return value does not match declaration");
                }

                ValidatedArgument validatedArg = ValidateOperand(arg, true, functionSignature.returnType);
                Intermediate.ValidateSet(functionSignature.returnType, validatedArg);

                AppendBytecode(OpCode.Retv);
                WriteOperand(validatedArg);

                lastReturn = WriteOffset;
            }

            public void WriteDump(Argument arg)
            {
                ValidatedArgument validatedArg = ValidateOperand(arg, false, TypeIndex.Void);

                AppendBytecode(OpCode.Dump);
                WriteOperand(validatedArg);
            }


            private ValidatedArgument ValidateArgument(Argument arg, bool isAssignment)
            {
                return Intermediate.ValidateArgument(this, arg, isAssignment);
            }
            private ValidatedArgument ValidateOperand(Argument arg, bool isAssignment, TypeIndex destinationType)
            {
                if (arg.header.Type == ArgumentType.Constant)
                {
                    if (arg.header.Modifier != ArgumentModifier.None)
                    {
                        throw MakeException("Modifier not valid on constant");
                    }

                    if (arg.header.Prefix == ArgumentPrefix.SizeOf)
                    {
                        UnresolvedIndex unresolvedIndex = new(UnresolvedType.Type, arg.header.ConstantType);
                        if (!unresolvedLookup.TryGetValue(unresolvedIndex, out var lookupIndex))
                        {
                            unresolvedLookup[unresolvedIndex] = lookupIndex = (uint)unresolved.Count;
                            unresolved.Add(unresolvedIndex);
                        }
                        arg.header.ConstantType = (TypeIndex)lookupIndex;
                    }
                    else if (arg.header.Prefix != ArgumentPrefix.None)
                    {
                        throw MakeException("Prefix not valid on constant");
                    }
                }
                return Intermediate.ValidateOperand(this, arg, isAssignment, destinationType);
            }
            private bool ValidateCallArgs(ReadOnlySpan<Argument> args, ReadOnlySpan<TypeIndex> parameterTypes, Span<ValidatedArgument> result)
            {
                if (args.Length != parameterTypes.Length)
                {
                    throw MakeException($"Provided argument count does not match signature parameter count: {args.Length} provided where {parameterTypes.Length} expected");
                }

                for (int i = 0; i < args.Length; i++)
                {
                    result[i] = ValidateOperand(args[i], true, parameterTypes[i]);
                    Intermediate.ValidateSet(parameterTypes[i], result[i]);
                }

                return true;
            }

            public TypeIndex GetArgumentResultType(Argument argument)
            {
                return ValidateArgument(argument, false).resultType;
            }

            TypeIndex IValidationContext.GetStackvarType(ref PackedHeader header)
            {
                if (header.Index >= (uint)stack.Count)
                {
                    throw MakeException($"Stack index out of range: {header.Index}/{stack.Count}");
                }

                return stack[(int)header.Index];
            }
            TypeIndex IValidationContext.GetParameterType(ref PackedHeader header)
            {
                if (header.Index >= (uint)functionSignature.parameters.Length)
                {
                    throw MakeException($"Parameter index out of range: {header.Index}/{functionSignature.parameters.Length}");
                }

                return functionSignature.parameters[(int)header.Index];
            }
            TypeIndex IValidationContext.GetGlobalType(ref PackedHeader header)
            {
                if (header.FunctionAddressFlag)
                {
                    if (header.Index >= (uint)Intermediate.functions.Count)
                    {
                        throw MakeException("Invalid function index provided");
                    }

                    FunctionIndex functionIndex = (FunctionIndex)header.Index;

                    UnresolvedIndex unresolvedIndex = new(UnresolvedType.Function, functionIndex);
                    if (!unresolvedLookup.TryGetValue(unresolvedIndex, out var lookupIndex))
                    {
                        unresolvedLookup[unresolvedIndex] = lookupIndex = (uint)unresolved.Count;
                        unresolved.Add(unresolvedIndex);
                    }
                    header.Index = lookupIndex;
                    header.FunctionAddressFlag = false;

                    return Intermediate.EnsureSignatureTypeForFunction(functionIndex);
                }
                else
                {
                    if (header.Index >= (uint)Intermediate.globals.Count)
                    {
                        throw MakeException("Invalid global index provided");
                    }

                    GlobalIndex globalIndex = (GlobalIndex)header.Index;
                    TypeIndex globalType = Intermediate.globals[(int)header.Index].type;

                    UnresolvedIndex unresolvedIndex = new(UnresolvedType.Global, globalIndex);
                    if (!unresolvedLookup.TryGetValue(unresolvedIndex, out var lookupIndex))
                    {
                        unresolvedLookup[unresolvedIndex] = lookupIndex = (uint)unresolved.Count;
                        unresolved.Add(unresolvedIndex);
                    }
                    header.Index = lookupIndex;

                    return globalType;
                }
            }
            TypeIndex IValidationContext.GetRetvalType()
            {
                return lastReturnValue;
            }
            TypeIndex IValidationContext.ApplyOffset(TypeIndex type, OffsetIndex offset)
            {
                IntermediateOffset intermediateOffset = Intermediate.offsets.Get(offset);

                if (intermediateOffset.parentType != type)
                {
                    throw MakeException($"Field offset root type '{Intermediate.GetName(intermediateOffset.parentType)}' does not match variable type '{Intermediate.GetName(type)}'");
                }

                IntermediateType parentType = Intermediate.types.Get(type);
                if (parentType.flags.IsGeneratedType)
                {
                    throw MakeException("Malformed struct type");
                }

                return intermediateOffset.fieldType;
            }
            TypeIndex IValidationContext.ApplyIndex(TypeIndex type, nint index)
            {
                IntermediateType intermediateType = Intermediate.types.Get(type);

                if (!intermediateType.flags.IsPointerType && !intermediateType.flags.IsArrayType)
                {
                    throw MakeException($"Malformed generated type: {Intermediate.GetName(type)}");
                }

                return intermediateType.GetDefinitionSafe().generatedTypeInfo.arrayInfo.underlyingType;
            }
        }

        private PropaneIntermediate intermediate;
        private readonly Dictionary<TypeIndex, TypeWriter> typeWriters = new();
        private readonly Dictionary<FunctionIndex, FunctionWriter> functionWriters = new();
        private readonly Dictionary<BinaryKey, IntermediateSignature> signatureLookup = new();
        private readonly Dictionary<BinaryKey, IntermediateOffset> offsetLookup = new();
        private readonly Dictionary<ulong, IntermediateField> fieldLookup = new();
        private readonly Buffer<ushort> indexBuffer = new();
        private readonly BinaryWriter binaryKeyBuilder = new();

        private static ulong MakeFieldLookup(TypeIndex declaringType, IdentifierIndex identifier)
        {
            return ((ulong)declaringType << 32) | (ulong)identifier;
        }


        public PropaneGenerator(string? name = null, ReadOnlySpan<PropaneIntermediate> import = default)
        {
            if (import.Length > 0)
            {
                intermediate = new PropaneMerger().Merge(import, true);

                // Rebuild lookup
                foreach (var signature in intermediate.signatures)
                {
                    signatureLookup[signature.key] = signature;
                }
                foreach (var offset in intermediate.offsets)
                {
                    offsetLookup[offset.key] = offset;
                }
                foreach (var field in intermediate.fields)
                {
                    fieldLookup[MakeFieldLookup(field.declaringType, field.identifier)] = field;
                }
            }
            else
            {
                intermediate = new();
            }
        }
        public PropaneGenerator(string? name = null, params PropaneIntermediate[] import) : this(name, import.AsSpan())
        {

        }


        public IdentifierIndex MakeIdentifier(ReadOnlySpan<char> name)
        {
            return intermediate.database.GetOrCreateEntry(name).index;
        }
        public IdentifierType GetIdentifierType(IdentifierIndex identifier)
        {
            return GetIdentifierType(identifier, out _);
        }
        public IdentifierType GetIdentifierType(IdentifierIndex identifier, out uint index)
        {
            if (intermediate.database.TryGetEntry(identifier, out var entry))
            {
                switch (entry.value)
                {
                    case IntermediateType type:
                        index = (uint)type.index;
                        return IdentifierType.Type;
                    case IntermediateFunction function:
                        index = (uint)function.index;
                        return IdentifierType.Function;
                    case IntermediateGlobal global:
                        index = (uint)global.index;
                        return IdentifierType.Global;
                }
            }
            index = IndexType.Invalid;
            return IdentifierType.Undefined;
        }
        public TypeIndex GetUnderlyingType(TypeIndex type)
        {
            return intermediate.GetUnderlyingType(type);
        }

        public SignatureIndex MakeSignature(TypeIndex returnType, ReadOnlySpan<TypeIndex> parameterTypes)
        {
            intermediate.types.ValidateIndex(returnType);
            if (parameterTypes.Length > Constants.MaxFunctionParameterCount)
            {
                throw MakeException($"Function parameter count exceeds maximum ({parameterTypes.Length}/{Constants.MaxFunctionParameterCount})");
            }
            foreach (var parameterType in parameterTypes)
            {
                if (parameterType == TypeIndex.Void)
                {
                    throw MakeException("Void type is not valid as a parameter type");
                }
                intermediate.types.ValidateIndex(parameterType);
            }

            BinaryKey key = BinaryKeyUtility.MakeFromSignature(returnType, parameterTypes, binaryKeyBuilder);

            if (!signatureLookup.TryGetValue(key, out var signature))
            {
                // New signature
                SignatureIndex index = (SignatureIndex)intermediate.signatures.Count;
                Utility.ValidateIndexLimit(index);

                signatureLookup[key] = signature = new(index, returnType, parameterTypes, key);
                intermediate.signatures.Add(signature);
            }

            return signature.index;
        }

        public OffsetIndex MakeOffset(TypeIndex parentType, ReadOnlySpan<FieldIndex> address)
        {
            if (address.Length == 0)
            {
                throw MakeException("Offset address length cannot be zero");
            }

            var declaringType = intermediate.types.GetSafe(parentType);
            indexBuffer.Length = address.Length;
            IntermediateField fieldInfo = null!;
            for (int i = 0; i < address.Length; i++)
            {
                FieldIndex fieldIndex = address[i];
                fieldInfo = intermediate.fields.GetSafe(fieldIndex);

                if (!declaringType.flags.IsDefined || !declaringType.TryGetDefinition(out var typeDef))
                {
                    throw MakeException($"Unable to get field offset from undefined type '{intermediate.GetName(declaringType.identifier)}'");
                }
                if (!typeDef.TryGetFieldIndex(fieldIndex, out ushort index))
                {
                    throw MakeException($"Failed to find field '{intermediate.GetName(fieldInfo.identifier)}' in type '{intermediate.GetName(declaringType.identifier)}'");
                }

                declaringType = intermediate.types.GetSafe(fieldInfo.fieldType);
                indexBuffer[i] = index;
            }


            ReadOnlySpan<ushort> indices = indexBuffer.AsSpan();

            BinaryKey key = BinaryKeyUtility.MakeFromOffset(parentType, indices, binaryKeyBuilder);

            if (!offsetLookup.TryGetValue(key, out var offset))
            {
                // New offset
                OffsetIndex index = (OffsetIndex)intermediate.offsets.Count;
                Utility.ValidateIndexLimit(index);

                offsetLookup[key] = offset = new(index, parentType, fieldInfo.fieldType, indices, key);
                intermediate.offsets.Add(offset);
            }

            return offset.index;
        }

        private FieldIndex FindField(TypeIndex declaringType, IdentifierIndex identifier)
        {
            IntermediateType type = intermediate.types.GetSafe(declaringType);

            if (!fieldLookup.TryGetValue(MakeFieldLookup(declaringType, identifier), out IntermediateField? field))
            {
                throw MakeException($"Unable to find field '{intermediate.GetName(identifier)}' in type '{intermediate.GetName(type.identifier)}'");
            }
            return field.index;
        }
        public FieldIndex GetField(TypeIndex declaringType, IdentifierIndex identifier)
        {
            intermediate.database.ValidateIndex(identifier);
            return FindField(declaringType, identifier);
        }
        public FieldIndex GetField(TypeIndex declaringType, ReadOnlySpan<char> name)
        {
            if (intermediate.database.TryGetEntry(name, out var entry))
            {
                return FindField(declaringType, entry.index);
            }

            IntermediateType type = intermediate.types.GetSafe(declaringType);
            throw MakeException($"Unable to find field '{name}' in type '{intermediate.GetName(type.identifier)}'");
        }
        public TypeIndex GetFieldType(FieldIndex field)
        {
            IntermediateField dst = intermediate.fields.GetSafe(field);

            return dst.fieldType;
        }

        public TypeIndex DeclareType(IdentifierIndex identifier)
        {
            ref var entry = ref intermediate.database.GetSafeEntryRef(identifier);

            if (entry.value == null)
            {
                // New type
                TypeIndex index = (TypeIndex)intermediate.types.Count;
                Utility.ValidateIndexLimit(index);

                IntermediateType declaration = new(identifier, index);
                intermediate.types.Add(declaration);
                entry.value = declaration;
                return index;
            }
            else if (entry.value is IntermediateType existingType)
            {
                // Existing
                return existingType.index;
            }
            else
            {
                throw MakeDeclarationCollisionException(identifier, entry.value);
            }
        }
        public TypeIndex DeclareType(ReadOnlySpan<char> name)
        {
            return DeclareType(MakeIdentifier(name));
        }
        public TypeWriter DefineType(TypeIndex type, uint pack = 0)
        {
            IntermediateType dst = intermediate.types.GetSafe(type);

            if (dst.TryGetDefinition(out var definition))
            {
                throw MakeException($"Type '{intermediate.GetName(dst.identifier)}' has already been defined");
            }

            if (pack != 0)
            {
                switch (pack)
                {
                    case 1:
                        break;
                    case 2:
                        break;
                    case 4:
                        break;
                    case 8:
                        break;
                    default:
                        throw MakeException($"Invalid pack size: '{pack}', accepted values are: 1, 2, 4, 8");
                }
            }

            definition = dst.CreateDefinition();
            definition.desiredPacking = pack;

            var typeWriter = new TypeWriter(this, dst);
            typeWriters[type] = typeWriter;
            return typeWriter;
        }
        public TypeWriter DefineType(ReadOnlySpan<char> name, uint pack = 0)
        {
            return DefineType(DeclareType(name), pack);
        }

        public TypeIndex MakePointerType(TypeIndex underlyingType)
        {
            return intermediate.GetPointerType(underlyingType);
        }
        public TypeIndex MakeArrayType(TypeIndex underlyingType, nuint arraySize)
        {
            if (arraySize == 0)
            {
                throw MakeException("Array size cannot be zero");
            }

            if (underlyingType == TypeIndex.Void)
            {
                throw MakeException("Cannot make array of void type");
            }

            IntermediateType baseType = intermediate.types.GetSafe(underlyingType);

            if (!baseType.arrayTypes.TryGetValue(arraySize, out TypeIndex arrayTypeIndex))
            {
                // New array type
                arrayTypeIndex = (TypeIndex)intermediate.types.Count;
                Utility.ValidateIndexLimit(arrayTypeIndex);
                baseType.arrayTypes[arraySize] = arrayTypeIndex;

                IntermediateType arrayType = IntermediateType.MakeArray(arrayTypeIndex, underlyingType, arraySize);
                intermediate.types.Add(arrayType);

                return arrayTypeIndex;
            }

            return arrayTypeIndex;
        }
        public TypeIndex MakeSignatureType(SignatureIndex signature)
        {
            IntermediateSignature objectSignature = intermediate.signatures.GetSafe(signature);

            if (objectSignature.signatureType == TypeIndex.Invalid)
            {
                TypeIndex signatureTypeIndex = (TypeIndex)intermediate.types.Count;
                Utility.ValidateIndexLimit(signatureTypeIndex);
                objectSignature.signatureType = signatureTypeIndex;

                IntermediateType signatureType = IntermediateType.MakeSignature(signatureTypeIndex, signature);
                intermediate.types.Add(signatureType);

                return signatureTypeIndex;
            }

            return objectSignature.signatureType;
        }

        private FunctionIndex DeclareFunction(IdentifierIndex identifier, SignatureIndex signature, bool isImport)
        {
            ref var entry = ref intermediate.database.GetSafeEntryRef(identifier);

            if (entry.value == null)
            {
                // New function
                FunctionIndex index = (FunctionIndex)intermediate.functions.Count;
                Utility.ValidateIndexLimit(index);

                IntermediateSignature signatureObject = intermediate.signatures.GetSafe(signature);
                IntermediateFunction declaration = new(identifier, index, signatureObject.index);
                intermediate.functions.Add(declaration);
                entry.value = declaration;
                if (isImport)
                {
                    declaration.flags |= TypeFlags.IsExternal;
                }
                return index;
            }
            else if (entry.value is IntermediateFunction existingFunction)
            {
                // Existing
                if (existingFunction.signature != signature)
                {
                    throw MakeException($"Signature differs between declarations for function '{intermediate.database.GetName(entry.index)}'");
                }
                return existingFunction.index;
            }
            else
            {
                throw MakeDeclarationCollisionException(identifier, entry.value);
            }
        }
        public FunctionIndex DeclareFunction(IdentifierIndex identifier, SignatureIndex signature)
        {
            return DeclareFunction(identifier, signature, false);
        }
        public FunctionIndex DeclareFunction(ReadOnlySpan<char> name, SignatureIndex signature)
        {
            return DeclareFunction(MakeIdentifier(name), signature, false);
        }
        private FunctionWriter DefineFunction(IntermediateFunction function)
        {
            if (function.TryGetDefinition(out var definition))
            {
                throw MakeException($"Function '{intermediate.GetName(function.identifier)}' has already been defined");
            }

            definition = function.CreateDefinition();

            IntermediateSignature signatureObject = intermediate.signatures.GetSafe(function.signature);
            var functionWriter = new FunctionWriter(this, function, signatureObject);
            functionWriters[function.index] = functionWriter;
            return functionWriter;
        }
        public FunctionWriter DefineFunction(FunctionIndex function)
        {
            return DefineFunction(intermediate.functions.GetSafe(function));
        }
        public FunctionWriter DefineFunction(IdentifierIndex identifier, SignatureIndex signature)
        {
            return DefineFunction(DeclareFunction(identifier, signature));
        }
        public FunctionWriter DefineFunction(ReadOnlySpan<char> name, SignatureIndex signature)
        {
            return DefineFunction(DeclareFunction(MakeIdentifier(name), signature));
        }

        public FunctionIndex ImportFunction(IdentifierIndex identifier, SignatureIndex signature)
        {
            return DeclareFunction(identifier, signature, true);
        }
        public FunctionIndex ImportFunction(ReadOnlySpan<char> name, SignatureIndex signature)
        {
            return DeclareFunction(MakeIdentifier(name), signature, true);
        }

        public GlobalIndex DeclareGlobal(IdentifierIndex identifier, TypeIndex type, bool constant)
        {
            ref var entry = ref intermediate.database.GetSafeEntryRef(identifier);
            if (type == TypeIndex.Void)
            {
                throw MakeException("Void type is not valid as a global type");
            }
            intermediate.types.ValidateIndex(type);

            if (entry.value == null)
            {
                GlobalIndex index = (GlobalIndex)intermediate.globals.Count;
                Utility.ValidateIndexLimit(index);

                IntermediateGlobal declaration = new(identifier, index, type);
                if (constant)
                {
                    declaration.flags |= TypeFlags.IsConstant;
                }
                intermediate.globals.Add(declaration);
                entry.value = declaration;
                return index;
            }
            else if (entry.value is IntermediateGlobal existing)
            {
                // Existing
                if (existing.type != type)
                {
                    throw MakeException($"Type differs between declarations for global '{intermediate.database.GetName(identifier)}'");
                }
                if (existing.flags.IsConstant != constant)
                {
                    throw MakeException($"Inconsistent constant between declarations for global '{intermediate.database.GetName(identifier)}'");
                }
                return existing.index;
            }
            else
            {
                throw MakeDeclarationCollisionException(identifier, entry.value);
            }
        }
        public GlobalIndex DeclareGlobal(ReadOnlySpan<char> name, TypeIndex type, bool constant)
        {
            return DeclareGlobal(MakeIdentifier(name), type, constant);
        }
        public void DefineGlobal(GlobalIndex global, ReadOnlySpan<Argument> values = default)
        {
            IntermediateGlobal dst = intermediate.globals.GetSafe(global);

            if (dst.TryGetDefinition(out var definition))
            {
                throw MakeException($"Global '{intermediate.GetName(dst.identifier)}' has already been defined");
            }

            Argument[] converted = new Argument[values.Length];
            void ConvertRecursive(IntermediateType type, ReadOnlySpan<Argument> args, ref int index)
            {
                if (!type.TryGetDefinition(out var definition))
                {
                    throw MakeException($"Argument {index}: Unable to initialize undefined type '{intermediate.GetName(type)}'");
                }

                if (type.flags.IsArrayType)
                {
                    IntermediateType underlyingType = intermediate.types.Get(definition.generatedTypeInfo.arrayInfo.underlyingType);
                    for (nuint i = 0; i < definition.generatedTypeInfo.arrayInfo.arraySize && index < args.Length; i++)
                    {
                        ConvertRecursive(underlyingType, args, ref index);
                    }
                }
                else if (type.flags.IsPointerType)
                {
                    Argument arg = args[index];
                    switch (arg.header.Type)
                    {
                        case ArgumentType.Constant:
                            TypeIndex constantType = arg.header.ConstantType;
                            if (constantType != TypeIndex.VoidPointer && !BaseTypes.IsIntegral(constantType))
                            {
                                throw MakeException($"Argument {index}: Invalid implicit conversion between types '{intermediate.GetName(type)}' and '{intermediate.GetName(constantType)}'");
                            }
                            if (constantType != TypeIndex.VoidPointer)
                            {
                                arg = LiteralUtility.ConvertIntegerToPointer(new Constant(arg.header.ConstantType, arg.literal));
                            }
                            break;

                        case ArgumentType.Global:
                            if (arg.header.Prefix != ArgumentPrefix.AddressOf)
                            {
                                throw MakeException($"Argument {index}: Global address initializer value must be a pointer");
                            }

                            IntermediateGlobal targetGlobal = intermediate.globals.Get((GlobalIndex)arg.header.Index);
                            IntermediateType targetGlobalType = intermediate.types.Get(targetGlobal.type);
                            IntermediateType destinationType = intermediate.types.Get(definition.generatedTypeInfo.pointerInfo.underlyingType);

                            if (arg.header.Modifier != ArgumentModifier.None)
                            {
                                if (arg.header.Modifier == ArgumentModifier.DirectField)
                                {
                                    IntermediateOffset offset = intermediate.offsets.Get(arg.literal.offset);
                                    if (offset.parentType != targetGlobalType.index)
                                    {
                                        throw MakeException($"Argument {index}: Invalid offset provided");
                                    }
                                    targetGlobalType = intermediate.types.Get(offset.fieldType);
                                }
                                else if (arg.header.Modifier == ArgumentModifier.Index)
                                {
                                    if (targetGlobalType.flags.IsArrayType)
                                    {
                                        var arrayInfo = targetGlobalType.GetDefinitionSafe().generatedTypeInfo.arrayInfo;
                                        if (arg.literal.index < 0 || (nuint)arg.literal.index >= arrayInfo.arraySize)
                                        {
                                            throw MakeException($"Argument {index}: Initializer array index out of range");
                                        }
                                        targetGlobalType = intermediate.types.Get(arrayInfo.underlyingType);
                                    }
                                    else
                                    {
                                        throw MakeException($"Argument {index}: Initializer array index must be applied to an array");
                                    }
                                }
                                else if (arg.header.Modifier == ArgumentModifier.IndirectField)
                                {
                                    throw MakeException($"Argument {index}: Global initializer cannot use indirection");
                                }
                            }

                            if (type.index != TypeIndex.VoidPointer && destinationType.index != targetGlobalType.index)
                            {
                                throw MakeException($"Argument {index}: Invalid pointer assignment in initializer");
                            }
                            break;

                        default:
                            throw MakeException("Malformed argument type");
                    }
                    converted[index++] = arg;
                }
                else if (type.flags.IsSignatureType)
                {
                    static bool IsNullConstant(in Argument argument)
                    {
                        return argument.header.Type == ArgumentType.Constant && argument.header.ConstantType == TypeIndex.VoidPointer && argument.literal.u64 == 0;
                    }
                    Argument arg = args[index];
                    if (IsNullConstant(arg))
                    {
                        converted[index++] = arg;
                    }
                    else
                    {
                        if (arg.header.Type != ArgumentType.Global || !arg.header.FunctionAddressFlag || arg.header.Modifier != ArgumentModifier.None || arg.header.Prefix != ArgumentPrefix.None)
                        {
                            throw MakeException($"Argument {index}: Invalid function address initializer provided");
                        }

                        IntermediateFunction function = intermediate.functions.Get((FunctionIndex)arg.header.Index);
                        IntermediateSignature signature = intermediate.signatures.Get(function.signature);
                        if (signature.signatureType != type.index)
                        {
                            throw MakeException($"Argument {index}: Incompatible function address initializer provided");
                        }
                        converted[index++] = arg;
                    }
                }
                else if (type.IsBaseType)
                {
                    Argument arg = args[index];
                    if (arg.header.Type == ArgumentType.Constant)
                    {
                        if (arg.header.Modifier != ArgumentModifier.None)
                        {
                            throw MakeException($"Argument {index}: Modifier not valid on constant");
                        }

                        if (arg.header.Prefix == ArgumentPrefix.SizeOf)
                        {
                            if (type.index != BaseTypes.sizeType)
                            {
                                throw MakeException($"Argument {index}: Sizeof expression can only initialize size type");
                            }
                            converted[index++] = arg;
                            return;
                        }
                        else if (arg.header.Prefix != ArgumentPrefix.None)
                        {
                            throw MakeException($"Argument {index}: Prefix not valid on constant");
                        }

                        // Attempt to convert constants to the same type
                        TypeIndex destinationType = type.index;
                        Constant constant = new(arg.header.ConstantType, arg.literal);
                        if (LiteralUtility.TryImplicitConvert(destinationType, constant, out Constant result))
                        {
                            converted[index++] = result;
                            return;
                        }
                        throw MakeException($"Argument {index}: Invalid implicit conversion between types '{intermediate.GetName(type)}' and '{intermediate.GetName(arg.header.ConstantType)}'");
                    }
                    throw MakeException($"Argument {index}: Incompatible constant initializer provided");
                }
                else
                {
                    for (int i = 0; i < definition.fields.Length && index < args.Length; i++)
                    {
                        IntermediateField field = intermediate.fields.Get(definition.fields[i]);
                        IntermediateType fieldType = intermediate.types.Get(field.fieldType);
                        ConvertRecursive(fieldType, args, ref index);
                    }
                }
            }
            if (values.Length > 0)
            {
                int index = 0;
                IntermediateType globalType = intermediate.types.Get(dst.type);
                ConvertRecursive(globalType, values, ref index);
                if (values.Length > index)
                {
                    throw MakeException($"Too many initializer values provided for global '{intermediate.GetName(global)}' ({values.Length}/{index})");
                }
            }

            definition = dst.CreateDefinition();
            definition.values = converted;

            dst.flags |= (TypeFlags)ExtendedTypeFlags.IsDefined;
        }
        public GlobalIndex DefineGlobal(IdentifierIndex identifier, TypeIndex type, bool constant, ReadOnlySpan<Argument> values = default)
        {
            GlobalIndex global = DeclareGlobal(identifier, type, constant);
            DefineGlobal(global, values);
            return global;
        }
        public GlobalIndex DefineGlobal(ReadOnlySpan<char> name, TypeIndex type, bool constant, ReadOnlySpan<Argument> values = default)
        {
            GlobalIndex global = DeclareGlobal(name, type, constant);
            DefineGlobal(global, values);
            return global;
        }
        public TypeIndex GetGlobalType(GlobalIndex global)
        {
            return intermediate.globals.GetSafe(global).type;
        }

        internal void FinalizeType(TypeWriter typeWriter)
        {
            typeWriters.Remove(typeWriter.type.index);
        }
        internal void FinalizeFunction(FunctionWriter functionWriter)
        {
            functionWriters.Remove(functionWriter.function.index);
        }

        public PropaneIntermediate Finalize()
        {
            try
            {
                foreach (var writer in typeWriters.Values) writer.Dispose();
                foreach (var writer in functionWriters.Values) writer.Dispose();

                return intermediate;
            }
            finally
            {
                foreach (var writer in typeWriters.Values) writer.Release();
                typeWriters.Clear();
                foreach (var writer in functionWriters.Values) writer.Release();
                functionWriters.Clear();

                intermediate = null!;
            }
        }
    }
}