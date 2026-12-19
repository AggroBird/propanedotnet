using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;

namespace PropaneDotNet.Core
{
    using EmitOpCode = System.Reflection.Emit.OpCode;
    using SystemType = System.Type;

    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class PropaneImportAttribute(string? name = null) : Attribute
    {
        public string? Name { get; private set; } = name;
    }

    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class PropaneRuntimeBindingAttribute : Attribute
    {

    }

    public delegate void ExternalFunctionBinding(IntPtr retvalAddr, IntPtr argAddr);

    public readonly struct LibraryFunctionInfo
    {
        public LibraryFunctionInfo(uint index, TypeIndex returnType, TypeIndex[] parameterTypes, MethodInfo function)
        {
            this.index = index;
            this.returnType = returnType;
            this.parameterTypes = parameterTypes ?? [];
            this.function = function;
        }

        public readonly uint index;
        public readonly TypeIndex returnType;
        private readonly TypeIndex[] parameterTypes;
        public readonly MethodInfo function;
        public ReadOnlySpan<TypeIndex> ParameterTypes => parameterTypes;
    }

    internal sealed class ExternalFunctionInfo
    {
        public ExternalFunctionInfo(BinaryKey name, TypeIndex returnType, TypeIndex[] parameterTypes, MethodInfo externalFunction)
        {
            this.name = name;
            this.returnType = returnType;
            this.parameterTypes = parameterTypes;
            this.externalFunction = externalFunction;
        }

        public readonly BinaryKey name;
        public readonly TypeIndex returnType;
        public readonly TypeIndex[] parameterTypes;
        public readonly MethodInfo externalFunction;
        public ExternalFunctionBinding? binding;
        public uint index;
    }

    public sealed class PropaneRuntimeLibrary
    {
        private readonly Dictionary<string, ExternalFunctionInfo> externalFunctions = new();
        private readonly List<ExternalFunctionInfo> sortedFunctions = new();
        private ulong hash = 0;

        private static (TypeIndex typeIndex, EmitOpCode loadInstruction, EmitOpCode storeInstruction, int size) GetTypeIndex(SystemType type)
        {
            bool isVptr = type == typeof(void*);
            if (isVptr || type == typeof(IntPtr) || type == typeof(UIntPtr))
            {
                if (BaseTypes.pointerSize == 4)
                {
                    return (isVptr ? TypeIndex.VoidPointer : TypeIndex.UInt32, OpCodes.Ldind_I, OpCodes.Stind_I, 4);
                }
                else
                {
                    return (isVptr ? TypeIndex.VoidPointer : TypeIndex.UInt64, OpCodes.Ldind_I, OpCodes.Stind_I, 8);
                }
            }
            return SystemType.GetTypeCode(type) switch
            {
                TypeCode.SByte => (TypeIndex.Int8, OpCodes.Ldind_I1, OpCodes.Stind_I1, 1),
                TypeCode.Byte => (TypeIndex.UInt8, OpCodes.Ldind_U1, OpCodes.Stind_I1, 1),
                TypeCode.Int16 => (TypeIndex.Int16, OpCodes.Ldind_I2, OpCodes.Stind_I2, 2),
                TypeCode.UInt16 => (TypeIndex.UInt16, OpCodes.Ldind_U2, OpCodes.Stind_I2, 2),
                TypeCode.Int32 => (TypeIndex.Int32, OpCodes.Ldind_I4, OpCodes.Stind_I4, 4),
                TypeCode.UInt32 => (TypeIndex.UInt32, OpCodes.Ldind_U4, OpCodes.Stind_I4, 4),
                TypeCode.Int64 => (TypeIndex.Int64, OpCodes.Ldind_I8, OpCodes.Stind_I8, 8),
                TypeCode.UInt64 => (TypeIndex.UInt64, OpCodes.Ldind_I8, OpCodes.Stind_I8, 8),
                TypeCode.Single => (TypeIndex.Float, OpCodes.Ldind_R4, OpCodes.Stind_R4, 4),
                TypeCode.Double => (TypeIndex.Double, OpCodes.Ldind_R8, OpCodes.Stind_R8, 8),
                _ => throw new ArgumentException($"Unsupported type: {type}"),
            };
        }

        private sealed class BindingAssemblyBuilder
        {
            public BindingAssemblyBuilder()
            {
                AssemblyName assemblyName = new() { Name = $"RuntimeLibrary ({Guid.NewGuid()})" };
                assemblyBuilder = AssemblyBuilder.DefineDynamicAssembly(assemblyName, AssemblyBuilderAccess.Run);
                moduleBuilder = assemblyBuilder.DefineDynamicModule(assemblyName.Name);
                bindingAttributeConstructorInfo = typeof(PropaneRuntimeBindingAttribute).GetConstructor([])!;
                typeBuilder = null!;
            }

            private readonly AssemblyBuilder assemblyBuilder;
            private readonly ModuleBuilder moduleBuilder;
            private TypeBuilder typeBuilder;
            private readonly List<TypeIndex> parameterTypes = new();
            private readonly ConstructorInfo bindingAttributeConstructorInfo;

            public ExternalFunctionInfo GenerateFunction(string functionName, MethodInfo importFunction)
            {
                MethodBuilder functionBuilder = typeBuilder.DefineMethod(functionName, MethodAttributes.Public | MethodAttributes.Static, null, [typeof(IntPtr), typeof(IntPtr)]);
                ILGenerator generator = functionBuilder.GetILGenerator();

                const int ParamRetValAddr = 0;
                const int ParamArgAddr = 1;

                bool hasReturnValue = importFunction.ReturnType != typeof(void);
                if (hasReturnValue)
                {
                    // Push ret val first
                    generator.Emit(OpCodes.Ldarg, ParamRetValAddr);
                }

                // Load parameters
                parameterTypes.Clear();
                ParameterInfo[] parameters = importFunction.GetParameters();
                if (parameters.Length > 0)
                {
                    var parameterInfo = GetTypeIndex(parameters[0].ParameterType);
                    generator.Emit(OpCodes.Ldarg, ParamArgAddr);
                    generator.Emit(parameterInfo.loadInstruction);
                    parameterTypes.Add(parameterInfo.typeIndex);

                    for (int i = 1; i < parameters.Length; i++)
                    {
                        generator.Emit(OpCodes.Ldarg, ParamArgAddr);
                        switch (parameterInfo.size)
                        {
                            case 1: generator.Emit(OpCodes.Ldc_I4_1); break;
                            case 2: generator.Emit(OpCodes.Ldc_I4_2); break;
                            case 4: generator.Emit(OpCodes.Ldc_I4_4); break;
                            case 8: generator.Emit(OpCodes.Ldc_I4_8); break;
                            default: generator.Emit(OpCodes.Ldc_I4, parameterInfo.size); break;
                        }
                        generator.Emit(OpCodes.Add);
                        generator.Emit(OpCodes.Starg, ParamArgAddr);

                        parameterInfo = GetTypeIndex(parameters[i].ParameterType);
                        generator.Emit(OpCodes.Ldarg, ParamArgAddr);
                        generator.Emit(parameterInfo.loadInstruction);
                        parameterTypes.Add(parameterInfo.typeIndex);
                    }
                }

                // Call
                generator.Emit(OpCodes.Call, importFunction);

                // Write back result
                TypeIndex returnType;
                if (hasReturnValue)
                {
                    var retvalInfo = GetTypeIndex(importFunction.ReturnType);
                    generator.Emit(retvalInfo.storeInstruction);
                    returnType = retvalInfo.typeIndex;
                }
                else
                {
                    returnType = TypeIndex.Void;
                }

                generator.Emit(OpCodes.Ret);

                // Add binding attribute
                CustomAttributeBuilder bindingAttribute = new(bindingAttributeConstructorInfo, []);
                functionBuilder.SetCustomAttribute(bindingAttribute);

                return new ExternalFunctionInfo(new(Encoding.UTF8.GetBytes(functionName)), returnType, parameterTypes.ToArray(), importFunction);
            }

            public void CreateBindingType(string libraryName)
            {
                typeBuilder = moduleBuilder.DefineType($"{libraryName} Bindings ({Guid.NewGuid()})", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Abstract | TypeAttributes.Sealed);
            }
            public SystemType Finalize()
            {
                SystemType type = typeBuilder.CreateType();
                typeBuilder = null!;
                return type;
            }
        }


        private BindingAssemblyBuilder? builder = null;

        public void Import(SystemType library)
        {
            if (!library.IsPublic)
            {
                throw new ArgumentException("Library class must be public");
            }

            bool hasImportFunctions = false;
            foreach (var function in library.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (function.GetCustomAttribute<PropaneImportAttribute>() is PropaneImportAttribute importAttribute)
                {
                    string functionName = string.IsNullOrEmpty(importAttribute.Name) ? function.Name : importAttribute.Name;

                    if (!function.IsPublic)
                    {
                        throw new ArgumentException($"Library import function '{function}' must be public");
                    }
                    if (!function.IsStatic)
                    {
                        throw new ArgumentException($"Library import function '{function}' must be static");
                    }

                    if (externalFunctions.ContainsKey(functionName))
                    {
                        throw new ArgumentException($"Runtime library already contains a function with name '{functionName}'");
                    }

                    builder ??= new();
                    if (!hasImportFunctions)
                    {
                        builder.CreateBindingType(library.FullName ?? library.Name);
                        hasImportFunctions = true;
                    }
                    externalFunctions[functionName] = builder.GenerateFunction(functionName, function);
                }
            }
            if (hasImportFunctions)
            {
                foreach (var function in builder!.Finalize().GetMethods())
                {
                    if (function.IsStatic)
                    {
                        externalFunctions[function.Name].binding = function.CreateDelegate<ExternalFunctionBinding>();
                    }
                }
            }
        }
        public void Import(ReadOnlySpan<SystemType> libraries)
        {
            foreach (var lib in libraries)
            {
                Import(lib);
            }
        }
        public void Import(params SystemType[] libraries)
        {
            foreach (var lib in libraries)
            {
                Import(lib);
            }
        }

        private void EnsureHash()
        {
            if (sortedFunctions.Count != externalFunctions.Count)
            {
                sortedFunctions.Clear();
                sortedFunctions.AddRange(externalFunctions.Values);
                sortedFunctions.Sort((a, b) => a.name.CompareTo(b.name));
                uint idx = 0;
                hash = FNV64.Hash(sortedFunctions.Count);
                foreach (var sortedFunction in sortedFunctions)
                {
                    sortedFunction.index = idx++;
                    hash = FNV64.Append(hash, sortedFunction.name.GetHashCode());
                    hash = FNV64.Append(hash, sortedFunction.returnType);
                    foreach (var parameterType in sortedFunction.parameterTypes)
                    {
                        hash = FNV64.Append(hash, parameterType);
                    }
                }
                if (hash == 0)
                {
                    hash++;
                }
            }
        }

        public bool FindFunction(string name, out LibraryFunctionInfo functionInfo)
        {
            EnsureHash();

            if (externalFunctions.TryGetValue(name, out ExternalFunctionInfo? function))
            {
                functionInfo = new(function.index, function.returnType, function.parameterTypes, function.externalFunction);
                return true;
            }
            functionInfo = default;
            return false;
        }
        public LibraryFunctionInfo GetFunction(uint index)
        {
            if (index >= (uint)sortedFunctions.Count)
            {
                throw new IndexOutOfRangeException($"Invalid binding index");
            }
            var function = sortedFunctions[(int)index];
            return new(function.index, function.returnType, function.parameterTypes, function.externalFunction);
        }
        public ExternalFunctionBinding GetBinding(uint index)
        {
            if (index >= (uint)sortedFunctions.Count)
            {
                throw new IndexOutOfRangeException($"Invalid binding index");
            }
            return sortedFunctions[(int)index].binding ?? throw new MissingMethodException($"Missing external function binding");
        }
        public ulong GetRuntimeHash()
        {
            EnsureHash();

            return hash;
        }
    }
}