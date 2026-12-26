using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Maps Roslyn type symbols onto Udon type names and decides how a given C# type is stored on the
    /// Udon heap.
    /// </summary>
    internal static class UdonTypeSystem
    {
        private static readonly Dictionary<string, string> _primitiveNames = new Dictionary<string, string>
        {
            { "System.Boolean", "SystemBoolean" },
            { "System.Byte", "SystemByte" },
            { "System.SByte", "SystemSByte" },
            { "System.Int16", "SystemInt16" },
            { "System.UInt16", "SystemUInt16" },
            { "System.Int32", "SystemInt32" },
            { "System.UInt32", "SystemUInt32" },
            { "System.Int64", "SystemInt64" },
            { "System.UInt64", "SystemUInt64" },
            { "System.Single", "SystemSingle" },
            { "System.Double", "SystemDouble" },
            { "System.Decimal", "SystemDecimal" },
            { "System.Char", "SystemChar" },
            { "System.String", "SystemString" },
            { "System.Object", "SystemObject" },
            { "System.Void", "SystemVoid" },
            { "System.IntPtr", "SystemIntPtr" },
            { "System.UIntPtr", "SystemUIntPtr" },
        };

        // Type remaps that Udon performs on the SDK side.
        private static readonly Dictionary<string, string> _remappedTypeNames = new Dictionary<string, string>
        {
            { "VRC.Udon.UdonBehaviour", "VRCUdonCommonInterfacesIUdonEventReceiver" },
            { "UdonSharp.UdonSharpBehaviour", "VRCUdonCommonInterfacesIUdonEventReceiver" },
            { "BetterUdon.BetterUdonBehaviour", "VRCUdonCommonInterfacesIUdonEventReceiver" },
        };

        private static readonly HashSet<string> _externAssemblyPrefixes = new HashSet<string>
        {
            "mscorlib", "netstandard", "System", "UnityEngine", "Unity.", "VRC.", "VRCSDK", "VRCCore", "VRCEconomy", "UdonSharp",
            "TMPro", "TextMeshPro", "nunit", "Newtonsoft", "Sirenix", "Cinemachine", "DOTween",
            "BestHTTP", "UnityEditor", "Bee", "Roslyn", "Microsoft.",
        };

        public static string Sanitize(string typeName)
        {
            return typeName
                .Replace("`", "")
                .Replace(",", "")
                .Replace(" ", "")
                .Replace(".", "")
                .Replace("[]", "Array")
                .Replace("&", "Ref")
                .Replace("+", "");
        }

        public static bool IsExternAssembly(IAssemblySymbol assembly)
        {
            if (assembly == null)
                return true;

            string name = assembly.Name;
            foreach (string prefix in _externAssemblyPrefixes)
            {
                if (name == prefix || name.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// A struct declared by the user. These are lowered to an <c>object[]</c> on the Udon heap so that
        /// they can actually be stored and copied while keeping value semantics.
        /// </summary>
        public static bool IsUserStruct(ITypeSymbol type)
        {
            if (type is INamedTypeSymbol named && named.IsValueType && type.TypeKind == TypeKind.Struct)
            {
                // A tuple is a struct without a declaration and is stored the same way.
                if (named.IsTupleType || named.ConstructedFrom.ToDisplayString() == "System.Collections.Generic.KeyValuePair<TKey, TValue>")
                    return true;

                if (named.SpecialType != SpecialType.None)
                    return false;

                if (named.DeclaringSyntaxReferences.Length > 0)
                    return true;

                return !IsExternAssembly(named.ContainingAssembly);
            }

            return false;
        }

        /// <summary>
        /// A class declared by the user that is neither a behaviour nor derived from a Unity or .NET class.
        /// Its objects are an <c>object[]</c> too, but are shared by reference instead of copied.
        /// </summary>
        public static bool IsUserClass(ITypeSymbol type)
        {
            if (!(type is INamedTypeSymbol { TypeKind: TypeKind.Class, IsStatic: false, IsAnonymousType: false } named) ||
                type.SpecialType == SpecialType.System_Object || IsBehaviour(type))
                return false;

            for (; named != null && named.SpecialType != SpecialType.System_Object; named = named.BaseType)
            {
                if (named.DeclaringSyntaxReferences.Length == 0 || IsExternAssembly(named.ContainingAssembly))
                    return false;
            }

            return named != null;
        }

        /// <summary>A user struct or class: its fields are the elements of an <c>object[]</c>.</summary>
        public static bool HasLayout(ITypeSymbol type)
        {
            return IsUserStruct(type) || IsUserClass(type);
        }

        public static bool IsUserInterface(ITypeSymbol type)
        {
            return type?.TypeKind == TypeKind.Interface && type.DeclaringSyntaxReferences.Length > 0 &&
                   !IsExternAssembly(type.ContainingAssembly);
        }

        /// <summary>
        /// <c>T?</c> for a value type. Stored in an object slot that holds null or the boxed value.
        /// </summary>
        /// <summary>
        /// Udon has no generic types: a <c>List&lt;int&gt;</c> is an <c>object[]</c>, and an array of them has
        /// to be an array of objects.
        /// </summary>
        public static bool IsGenericReference(ITypeSymbol type)
        {
            return type is INamedTypeSymbol { IsGenericType: true, IsReferenceType: true };
        }

        /// <summary>
        /// True for a value of Unity or .NET that Udon can store alone but not in an array of its type, such as
        /// most enums. The array is an <c>object[]</c>, so its elements start as null and have to be filled.
        /// </summary>
        public static bool HasNoArrayType(ITypeSymbol elementType)
        {
            return elementType != null && elementType.IsValueType && elementType.TypeKind != TypeKind.TypeParameter &&
                   !HasLayout(elementType) && !IsUserEnum(elementType) && !IsNullable(elementType, out _) &&
                   IsArrayMissing(GetUdonTypeName(elementType));
        }

        public static bool HasNoArrayType(Type elementType)
        {
            return elementType.IsValueType && !IsUserStruct(elementType) && !IsUserEnum(elementType) &&
                   Nullable.GetUnderlyingType(elementType) == null && IsArrayMissing(Sanitize(elementType.FullName));
        }

        private static bool IsArrayMissing(string elementName)
        {
            return !UdonRegistry.Instance.HasExtern($"{elementName}Array.__ctor__SystemInt32__{elementName}Array");
        }

        public static bool IsNullable(ITypeSymbol type, out ITypeSymbol underlying)
        {
            underlying = type is INamedTypeSymbol named &&
                         named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                ? named.TypeArguments[0]
                : null;

            return underlying != null;
        }

        /// <summary>
        /// A struct type that Udon already knows about natively (Vector3, Color, ...).
        /// </summary>
        public static bool IsExternStruct(ITypeSymbol type)
        {
            return type != null && type.TypeKind == TypeKind.Struct && !IsUserStruct(type);
        }

        /// <summary>
        /// Runtime equivalent of <see cref="IsUserEnum(ITypeSymbol)"/>.
        /// </summary>
        public static bool IsUserEnum(Type type)
        {
            if (type == null || !type.IsEnum)
                return false;

            string assemblyName = type.Assembly.GetName().Name;

            foreach (string prefix in _externAssemblyPrefixes)
            {
                if (assemblyName == prefix || assemblyName.StartsWith(prefix, StringComparison.Ordinal))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Runtime equivalent of <see cref="IsUserStruct(ITypeSymbol)"/>, used by the editor tooling when
        /// it converts inspector values into their heap representation.
        /// </summary>
        public static bool IsUserStruct(Type type)
        {
            if (type == null || !type.IsValueType || type.IsEnum || type.IsPrimitive)
                return false;

            string assemblyName = type.Assembly.GetName().Name;

            foreach (string prefix in _externAssemblyPrefixes)
            {
                if (assemblyName == prefix || assemblyName.StartsWith(prefix, StringComparison.Ordinal))
                    return false;
            }

            return true;
        }

        /// <summary>Runtime equivalent of <see cref="IsUserClass(ITypeSymbol)"/>.</summary>
        public static bool IsUserClass(Type type)
        {
            if (type == null || type == typeof(object) || !type.IsClass || type.IsArray || typeof(Delegate).IsAssignableFrom(type))
                return false;

            for (; type != null && type != typeof(object); type = type.BaseType)
            {
                string assemblyName = type.Assembly.GetName().Name;

                foreach (string prefix in _externAssemblyPrefixes)
                {
                    if (assemblyName == prefix || assemblyName.StartsWith(prefix, StringComparison.Ordinal))
                        return false;
                }
            }

            return true;
        }

        public static bool IsUserEnum(ITypeSymbol type)
        {
            if (type is INamedTypeSymbol named && type.TypeKind == TypeKind.Enum)
                return !IsExternAssembly(named.ContainingAssembly) && named.DeclaringSyntaxReferences.Length > 0;

            return false;
        }

        /// <summary>
        /// A class that ends up as an UdonBehaviour, so the class itself does not exist in Udon.
        /// </summary>
        public static bool IsBehaviour(ITypeSymbol type)
        {
            for (INamedTypeSymbol current = type as INamedTypeSymbol; current != null; current = current.BaseType)
            {
                if (_remappedTypeNames.ContainsKey(GetMetadataFullName(current)))
                    return true;
            }

            return false;
        }

        public static ITypeSymbol GetEffectiveType(ITypeSymbol type)
        {
            if (type == null)
                return null;

            if (type.TypeKind == TypeKind.Enum && type is INamedTypeSymbol namedEnum)
                return namedEnum.EnumUnderlyingType;

            return type;
        }

        /// <summary>
        /// A type of .NET or Unity that Udon does not have and that compiled programs make themselves: enumerators,
        /// coroutines, what a coroutine can wait for, and tasks. Comparers are objects of own classes.
        /// </summary>
        public static bool IsCompiledObject(ITypeSymbol type)
        {
            if (!(type is INamedTypeSymbol named))
                return false;

            return named.OriginalDefinition.SpecialType == SpecialType.System_Collections_IEnumerator ||
                   named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerator_T ||
                   IsComparerInterface(named) ||
                   named.ContainingNamespace?.Name == "Tasks" && TaskSource.FindReplacement(named.OriginalDefinition.ToDisplayString()) != null ||
                   named.ContainingNamespace?.ToDisplayString() == "UnityEngine" &&
                   (named.Name == "YieldInstruction" || named.Name == "CustomYieldInstruction" ||
                    CoroutineSource.FindReplacement(named.ToDisplayString()) != null);
        }

        public static bool IsComparerInterface(ITypeSymbol type) =>
            type.Name == "IComparer" && type.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IComparer<T>";

        /// <summary>
        /// Name used inside Udon heap declarations and extern signatures.
        /// </summary>
        public static string GetUdonTypeName(ITypeSymbol type)
        {
            if (type == null || IsNullable(type, out _))
                return "SystemObject";

            if (type is IArrayTypeSymbol arrayType)
            {
                if (arrayType.Rank > 1 ||
                    arrayType.ElementType is IArrayTypeSymbol ||
                    HasLayout(arrayType.ElementType) ||
                    IsUserInterface(arrayType.ElementType) ||
                    IsGenericReference(arrayType.ElementType) ||
                    IsCompiledObject(arrayType.ElementType) ||
                    arrayType.ElementType.TypeKind == TypeKind.Delegate)
                    return "SystemObjectArray";

                // Udon has no array type for a behaviour class, and inspector references are stored in
                // an object[] as well.
                if (IsBehaviour(arrayType.ElementType) || HasNoArrayType(arrayType.ElementType))
                    return "SystemObjectArray";

                return GetUdonTypeName(arrayType.ElementType) + "Array";
            }

            if (type.TypeKind == TypeKind.Delegate || IsUserClass(type) || IsUserInterface(type) || IsCompiledObject(type))
                return "SystemObject";

            if (type.TypeKind == TypeKind.Enum && type is INamedTypeSymbol enumType)
            {
                // Enums live on the heap as their real enum values so that extern wrappers can unbox
                // them. Enums declared by the user are lowered to their underlying integer type since
                // Udon has no type for them.
                if (IsUserEnum(type))
                    return GetUdonTypeName(enumType.EnumUnderlyingType);

                return Sanitize(GetMetadataFullName(enumType));
            }

            if (type is INamedTypeSymbol named)
            {
                if (named.SpecialType != SpecialType.None)
                {
                    string specialName = GetSpecialTypeName(named.SpecialType);
                    if (specialName != null)
                        return specialName;
                }

                if (named.IsGenericType)
                {
                    // Generics are not exposed by Udon, with the exception of the generic collection types
                    // that the runtime special cases. Best effort only.
                    // Udon names them without the arity: List<int> is SystemCollectionsGenericListSystemInt32.
                    string genericName = Sanitize(Regex.Replace(GetMetadataFullName(named), "`[0-9]+", string.Empty));
                    foreach (ITypeSymbol typeArgument in named.TypeArguments)
                        genericName += GetUdonTypeName(typeArgument);

                    return genericName;
                }

                string fullName = GetMetadataFullName(named);
                if (_remappedTypeNames.TryGetValue(fullName, out string remapped))
                    return remapped;

                return Sanitize(fullName);
            }

            return "SystemObject";
        }

        /// <summary>
        /// The Udon type a value of this C# type is stored as. Every non extern value type is stored as an
        /// object (an <c>object[]</c> holding the struct fields).
        /// </summary>
        public static string GetStorageTypeName(ITypeSymbol type)
        {
            if (type == null || IsNullable(type, out _))
                return "SystemObject";

            if (type.TypeKind == TypeKind.Struct || type.TypeKind == TypeKind.Enum)
            {
                if (IsUserStruct(type))
                    return "SystemObject";

                return GetUdonTypeName(type);
            }

            if (type is IArrayTypeSymbol array)
            {
                if (array.Rank > 1 ||
                    array.ElementType is IArrayTypeSymbol ||
                    HasLayout(array.ElementType) ||
                    array.ElementType.TypeKind == TypeKind.Delegate ||
                    HasNoArrayType(array.ElementType))
                    return "SystemObjectArray";
            }

            if (type.TypeKind == TypeKind.Interface || type.TypeKind == TypeKind.Class || type.TypeKind == TypeKind.TypeParameter)
                return "SystemObject";

            if (type.TypeKind == TypeKind.Delegate)
                return "SystemObject";

            if (type is INamedTypeSymbol namedType && IsUserStruct(namedType))
                return "SystemObject";

            return GetUdonTypeName(type);
        }

        private static string GetSpecialTypeName(SpecialType specialType)
        {
            string key = specialType switch
            {
                SpecialType.System_Boolean => "System.Boolean",
                SpecialType.System_Byte => "System.Byte",
                SpecialType.System_SByte => "System.SByte",
                SpecialType.System_Int16 => "System.Int16",
                SpecialType.System_UInt16 => "System.UInt16",
                SpecialType.System_Int32 => "System.Int32",
                SpecialType.System_UInt32 => "System.UInt32",
                SpecialType.System_Int64 => "System.Int64",
                SpecialType.System_UInt64 => "System.UInt64",
                SpecialType.System_Single => "System.Single",
                SpecialType.System_Double => "System.Double",
                SpecialType.System_Decimal => "System.Decimal",
                SpecialType.System_Char => "System.Char",
                SpecialType.System_String => "System.String",
                SpecialType.System_Object => "System.Object",
                SpecialType.System_Void => "System.Void",
                SpecialType.System_IntPtr => "System.IntPtr",
                SpecialType.System_UIntPtr => "System.UIntPtr",
                _ => null,
            };

            return key != null && _primitiveNames.TryGetValue(key, out string name) ? name : null;
        }

        public static string GetMetadataFullName(INamedTypeSymbol type)
        {
            List<string> nesting = new List<string>();
            INamedTypeSymbol current = type;

            while (current != null)
            {
                nesting.Insert(0, current.MetadataName);
                current = current.ContainingType;
            }

            string name = string.Join("+", nesting);
            string ns = type.ContainingNamespace != null && !type.ContainingNamespace.IsGlobalNamespace
                ? type.ContainingNamespace.ToDisplayString()
                : null;

            return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
        }

        /// <summary>
        /// Resolves the runtime <see cref="Type"/> for a Roslyn symbol using the assemblies that are
        /// currently loaded in the editor.
        /// </summary>
        public static Type ToSystemType(ITypeSymbol type)
        {
            if (type == null)
                return null;

            if (type is IArrayTypeSymbol arrayType)
            {
                Type elementType = ToSystemType(arrayType.ElementType);
                if (elementType == null)
                    return null;

                return arrayType.Rank == 1 ? elementType.MakeArrayType() : elementType.MakeArrayType(arrayType.Rank);
            }

            if (type is INamedTypeSymbol named)
            {
                string fullName = GetMetadataFullName(named);

                if (named.IsGenericType)
                {
                    fullName = fullName.Substring(0, fullName.IndexOf('`'));
                    Type genericType = FindType(fullName);
                    if (genericType == null)
                        return null;

                    Type[] arguments = new Type[named.TypeArguments.Length];
                    for (int i = 0; i < arguments.Length; i++)
                    {
                        arguments[i] = ToSystemType(named.TypeArguments[i]);
                        if (arguments[i] == null)
                            return null;
                    }

                    try
                    {
                        return genericType.MakeGenericType(arguments);
                    }
                    catch
                    {
                        return null;
                    }
                }

                return FindType(fullName);
            }

            return null;
        }

        /// <summary>
        /// The heap variable type Udon should declare for a value that the compiler or the editor
        /// writes into the heap.
        ///
        /// Reflection reports the runtime type of a <see cref="Type"/> instance
        /// (<c>System.RuntimeType</c>), and Udon's Odin serializer cannot round-trip that name. It
        /// writes the type reference into the program stream, fails to resolve it when the program is
        /// read back, and the deserialisation error cascades: every symbol in the symbol table is
        /// dropped, which surfaces at load time as
        /// <c>SerializationException: Member 'Type' was not found</c> followed by a
        /// <c>NullReferenceException</c> in <c>UdonSymbolTable</c>. Declaring the value as
        /// <c>System.Type</c> keeps it serialisable.
        /// </summary>
        public static Type GetHeapType(object value)
        {
            if (value is Type)
                return typeof(Type);

            return value?.GetType();
        }

        private static readonly Dictionary<string, Type> _typeCache = new Dictionary<string, Type>();

        private static Type FindType(string fullName)
        {
            if (_typeCache.TryGetValue(fullName, out Type cached))
                return cached;

            Type found = null;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic)
                    continue;

                try
                {
                    found = assembly.GetType(fullName, false);
                }
                catch
                {
                    found = null;
                }

                if (found != null)
                    break;
            }

            _typeCache[fullName] = found;
            return found;
        }
    }

    /// <summary>
    /// Describes how a user defined struct or class is laid out in its <c>object[]</c> heap representation.
    /// An object of a class starts with the name of its class, which identifies it when it is stored as
    /// <c>object</c>, and ends with its events.
    /// </summary>
    internal sealed class StructLayout
    {
        public readonly INamedTypeSymbol Symbol;
        public readonly List<IFieldSymbol> Fields = new List<IFieldSymbol>();
        private readonly Dictionary<IFieldSymbol, int> _indices = new Dictionary<IFieldSymbol, int>(SymbolEqualityComparer.Default);
        private readonly Dictionary<IEventSymbol, int> _events = new Dictionary<IEventSymbol, int>(SymbolEqualityComparer.Default);

        public StructLayout(INamedTypeSymbol symbol)
        {
            Symbol = symbol;

            if (!UdonTypeSystem.IsUserClass(symbol))
            {
                AddFields(symbol);
                return;
            }

            // The first element is the name of the class.
            Size = 1;
            Stack<INamedTypeSymbol> types = new Stack<INamedTypeSymbol>();

            for (INamedTypeSymbol type = symbol; type.SpecialType != SpecialType.System_Object; type = type.BaseType)
                types.Push(type);

            // Base classes come first, so an object can be read with the layout of any of them.
            foreach (INamedTypeSymbol type in types)
            {
                AddFields(type);

                // Roslyn does not list the variable behind an event. One with its own accessors has none.
                foreach (IEventSymbol member in type.GetMembers().OfType<IEventSymbol>())
                {
                    if (!member.IsStatic && member.AddMethod?.IsImplicitlyDeclared != false)
                        _events[member] = Size++;
                }
            }
        }

        public int Size { get; private set; }

        private void AddFields(INamedTypeSymbol type)
        {
            // The member list of a tuple holds each element twice, by position and by name.
            IEnumerable<IFieldSymbol> fields = type.IsTupleType
                ? type.TupleElements
                : type.GetMembers().OfType<IFieldSymbol>();

            foreach (IFieldSymbol field in fields)
            {
                if (field.IsStatic || field.IsConst)
                    continue;

                _indices[field] = Size++;
                Fields.Add(field);
            }
        }

        public int GetIndex(IEventSymbol eventSymbol)
        {
            if (_events.TryGetValue(eventSymbol, out int index))
                return index;

            return _events.Where(pair => pair.Key.Name == eventSymbol.Name).Select(pair => pair.Value).DefaultIfEmpty(-1).Max();
        }

        public int GetIndex(IFieldSymbol field)
        {
            if (_indices.TryGetValue(field, out int index))
                return index;

            // Element names may differ between two views of the same tuple, positions do not.
            if (Symbol.IsTupleType)
                return Fields.FindIndex(candidate => PositionalName(candidate) == PositionalName(field));

            // Auto property backing fields are sometimes surfaced through the associated symbol.
            if (field.AssociatedSymbol is IPropertySymbol property)
            {
                foreach (IFieldSymbol candidate in Fields)
                {
                    if (candidate.AssociatedSymbol == property)
                        return _indices[candidate];
                }
            }

            // A constructed generic struct exposes fields that are distinct symbols from the ones the
            // generic method body was bound against. Layout order is still the same.
            // The last one is the class's own when a base class has a variable with the same name.
            IFieldSymbol named = Fields.LastOrDefault(candidate => candidate.Name == field.Name);
            return named != null ? _indices[named] : -1;
        }

        private static string PositionalName(IFieldSymbol element) =>
            (element.CorrespondingTupleField ?? element).Name;

        public override string ToString() => Symbol.Name + " (" + Fields.Count + " fields)";
    }
}
