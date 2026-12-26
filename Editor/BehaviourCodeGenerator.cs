using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    public sealed class CompileDiagnostic
    {
        public string Message;
        public int Line;
        public int Column;

        public override string ToString() => $"({Line},{Column}): {Message}";
    }

    /// <summary>
    /// Lowers a single BetterUdonBehaviour class to Udon assembly.
    ///
    /// Values live on the Udon heap. User defined structs are lowered to <c>object[]</c>s of their
    /// fields, which gives them real value semantics on a heap that can only hold references to
    /// objects: every copy is an explicit clone, and every field access goes through the array.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private readonly SemanticModel _model;
        private readonly INamedTypeSymbol _behaviourType;
        private readonly UdonOptimizationFlags _optimizationFlags;
        private readonly AssemblyBuilder _asm = new AssemblyBuilder();
        private readonly List<CompileDiagnostic> _diagnostics = new List<CompileDiagnostic>();
        private readonly Dictionary<ISymbol, Slot> _fieldSlots = new Dictionary<ISymbol, Slot>(SymbolEqualityComparer.Default);
        private readonly Dictionary<ITypeSymbol, StructLayout> _structLayouts = new Dictionary<ITypeSymbol, StructLayout>(SymbolEqualityComparer.Default);
        private readonly Dictionary<string, Slot> _constantSlots = new Dictionary<string, Slot>();
        private readonly List<Dictionary<ISymbol, Slot>> _scopes = new List<Dictionary<ISymbol, Slot>>();
        private readonly Stack<LoopContext> _loops = new Stack<LoopContext>();
        private readonly Stack<ReturnContext> _returns = new Stack<ReturnContext>();
        private readonly HashSet<IMethodSymbol> _methodsInProgress = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        private readonly HashSet<string> _exportedEntryPoints = new HashSet<string>();
        private readonly List<Dictionary<ITypeParameterSymbol, ITypeSymbol>> _typeParameterMaps =
            new List<Dictionary<ITypeParameterSymbol, ITypeSymbol>>();
        private readonly HashSet<IMethodSymbol> _genericInstantiations =
            new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        private bool _genericExplosionReported;


        private Slot _udonThisSlot;
        private Slot _thisSlot;
        private bool _thisIsStruct;
        private int _slotCounter;
        private int _labelCounter;

        private sealed class LoopContext
        {
            public string BreakLabel;
            public string ContinueLabel;

            /// <summary>How many <c>using</c> and <c>finally</c> blocks were open around the loop.</summary>
            public int BreakCleanups;
            public int ContinueCleanups;

            /// <summary>The labels of a <c>switch</c>, for <c>goto case</c>. Null for a loop.</summary>
            public SwitchContext Switch;
        }

        private sealed class ReturnContext
        {
            public Slot ReturnSlot;
            public string EndLabel;
            public int Cleanups;
            public Dictionary<ILabelSymbol, string> Labels = new Dictionary<ILabelSymbol, string>(SymbolEqualityComparer.Default);
        }

        public IReadOnlyList<CompileDiagnostic> Diagnostics => _diagnostics;

        public BehaviourCodeGenerator(SemanticModel model, INamedTypeSymbol behaviourType,
            UdonOptimizationFlags optimizationFlags = UdonOptimizationFlags.Recommended,
            HashSet<IMethodSymbol> methodsThatRecurse = null)
        {
            _methodsThatRecurse = methodsThatRecurse ?? new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            _model = model;
            _behaviourType = behaviourType;
            _optimizationFlags = optimizationFlags;
        }

        public string TypeName => _behaviourType.ToDisplayString();

        public IReadOnlyCollection<string> ExportedEntryPoints => _exportedEntryPoints;

        /// <summary>True when at least one field is marked with <c>[BetterUdonSynced]</c>.</summary>
        public bool HasSyncedVariables { get; private set; }

        /// <summary>
        /// Forced sync mode from <c>[BetterUdonBehaviourSyncMode]</c>: 0 Any, 1 None, 2 NoVariableSync,
        /// 3 Continuous, 4 Manual.
        /// </summary>
        public int SyncModeOverride { get; private set; }

        public bool SyncNeedsManual => HasSyncedStructs || _syncedArrayFields.Count > 0;

        /// <summary>
        /// True when a synced field asks for interpolation, which requires continuous synchronisation
        /// instead of the manual mode that plain synced variables use.
        /// </summary>
        public bool SyncNeedsContinuous { get; private set; }

        private readonly List<IFieldSymbol> _syncedArrayFields = new List<IFieldSymbol>();
        private IFieldSymbol _interpolatedSyncField;

        private sealed class SyncedCallback
        {
            public IFieldSymbol Field;
            public IMethodSymbol Method;
            public IPropertySymbol Property;

            /// <summary>Set when the client writes another value into the variable. Null if that cannot be seen.</summary>
            public Slot Changed;

            /// <summary>
            /// Set when that happened while this player was the owner. Then it was another behaviour of the same player,
            /// or saved data, which comes with <c>_onDeserialization</c>.
            /// </summary>
            public Slot ByOwner;

            /// <summary>The value the variable had when <see cref="Changed"/> was set.</summary>
            public Slot Previous;
        }

        private readonly List<SyncedCallback> _syncedCallbacks = new List<SyncedCallback>();

        /// <summary>
        /// Structs that were used by the compiled program, used by the inspector to draw struct fields.
        /// </summary>
        public IReadOnlyDictionary<ITypeSymbol, StructLayout> StructLayouts => _structLayouts;

        public string Compile()
        {
            CreateRootSlots();
            CreateFieldSlots();
            CreateEventSlots();
            EmitBehaviourFieldInitializers();
            ReadSyncModeOverride();
            ValidateSyncModeOverride();

            ReportEventsThatNeverRun();
            ReportHiddenNetworkCallables();
            List<IMethodSymbol> methods = GetEntryPointCandidates(_behaviourType);

            foreach (IMethodSymbol method in methods)
            {
                if (IsCompilerIntrinsic(method))
                    continue;

                PushTypeParameterMap(method.ContainingType);
                EmitEntryPoint(method);
                PopTypeParameterMap();
            }

            // Synced structs travel through mirrors that are packed when the client serialises, and
            // OnChange callbacks run when values arrive, so those entry points always have to exist.
            if (HasSyncedStructs || _syncedCallbacks.Count > 0)
            {
                if (!_exportedEntryPoints.Contains("_onDeserialization"))
                {
                    _asm.MarkEntryPoint("_onDeserialization");
                    _exportedEntryPoints.Add("_onDeserialization");
                    EmitArrivedValues();
                    Halt();
                }

                if (HasSyncedStructs && _interpolatedSyncField != null)
                {
                    AddError($"'{_interpolatedSyncField.Name}' asks for interpolation, but this behaviour also " +
                             "synchronises a struct. Structs use manual sync, which cannot interpolate values.",
                             _interpolatedSyncField.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax());
                }

                EmitChangeDetection();
                EmitArrivalEvents();
            }

            if (NeedsPreSerialization && !_exportedEntryPoints.Contains("_onPreSerialization"))
            {
                _asm.MarkEntryPoint("_onPreSerialization");
                _exportedEntryPoints.Add("_onPreSerialization");
                EmitBeforeSerialization();
                Halt();
            }

            EmitCoroutineEntryPoints();

            // Other behaviours may use the variables before this one has received an event of its own.
            foreach (string name in new[] { "_onEnable", "_start", InitializeEvent })
            {
                bool startsSync = name == "_start" && NotesArrivals;

                if (_behaviourFields.RuntimeFields.Count == 0 && !startsSync || _exportedEntryPoints.Contains(name))
                    continue;

                _asm.MarkEntryPoint(name);
                _exportedEntryPoints.Add(name);
                if (NotesArrivals && name != InitializeEvent)
                    EmitUnpackBeforeStart();
                if (startsSync)
                    EmitCallbacksAfterStart();
                Halt();
            }

            if (_exportedEntryPoints.Count == 0)
            {
                _asm.MarkEntryPoint("_onEnable");
                Halt();
                _exportedEntryPoints.Add("_onEnable");
            }

            EmitDeferredCode();
            RestoreStackOnThrow();

            // Without this, a GameObject that is set to None would keep that mode and drop every event.
            if (SyncModeOverride == 0 && !HasSyncedVariables && _usesNetworkEvents)
                SyncModeOverride = 2;

            // Continuous sync cannot carry arrays.
            if (SyncNeedsContinuous)
            {
                foreach (IFieldSymbol field in _syncedArrayFields)
                {
                    AddError($"'{field.Name}' is an array, and Udon cannot synchronise arrays with continuous sync. " +
                             "Use manual sync for arrays.",
                             field.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax());
                }
            }

            // Any structs that are only reachable through fields still need layouts computed so that the
            // inspector can display them.
            foreach (KeyValuePair<ISymbol, Slot> pair in _fieldSlots)
                RegisterStructLayouts(pair.Key is IFieldSymbol field ? field.Type : null);

            // Code around an error can be incomplete, such as jumps to labels that do not exist.
            if (_diagnostics.Count > 0 || FoundRecursion)
                return null;

            UnoptimizedSlotCount = _asm.Slots.Count;
            _asm.Optimize(_optimizationFlags);
            ProtectFromNestedEvents();

            if (_asm.Slots.Count > BetterUdonComplexity.SlotBudget)
            {
                AddError($"This program generated {_asm.Slots.Count} heap slots. Generic or method " +
                         "inlining has grown too large for Udon; reduce instantiation breadth or split " +
                         "the behaviour.", null);
            }

            return _asm.BuildAssembly();
        }

        private void EmitEntryPoint(IMethodSymbol method)
        {
            if (IsNetworkCallable(method))
            {
                TryEmitNetworkCallableEntryPoint(method);
            }
            else if (UdonRegistry.Instance.TryGetEvent(method.Name, out UdonEventDefinition eventDefinition))
            {
                EmitEventEntryPoint(eventDefinition, method);
            }
            else if (method.DeclaredAccessibility == Accessibility.Public &&
                     method.Parameters.Length == 0 &&
                     method.ReturnsVoid &&
                     !method.IsGenericMethod)
            {
                EmitCustomEventEntryPoint(method);
            }
        }

        /// <summary>
        /// The methods of the behaviour and its base behaviours. Unity calls the most derived version of an
        /// event whatever its accessibility, so a method hides the ones it overrides or repeats.
        /// </summary>
        private List<IMethodSymbol> GetEntryPointCandidates(INamedTypeSymbol behaviourType)
        {
            List<IMethodSymbol> methods = new List<IMethodSymbol>();
            HashSet<string> seen = new HashSet<string>();

            for (INamedTypeSymbol current = behaviourType;
                 current != null && current.ToDisplayString() != BetterUdonBaseTypeName;
                 current = current.BaseType)
            {
                foreach (IMethodSymbol method in current.GetMembers().OfType<IMethodSymbol>())
                {
                    if (method.IsStatic || method.MethodKind != MethodKind.Ordinary || method.IsImplicitlyDeclared ||
                        method.IsAbstract || method.DeclaringSyntaxReferences.Length == 0)
                        continue;

                    bool isEvent = UdonRegistry.Instance.TryGetEvent(method.Name, out UdonEventDefinition definition);

                    // 'void Update(float speed)' is a method like any other when there is also an 'Update()'.
                    // OnDeserialization() is an event as well, so having both is an error below.
                    if (isEvent && method.Parameters.Length != definition.ArgumentSymbols.Length &&
                        !(method.Name == "OnDeserialization" && method.Parameters.Length == 0) &&
                        FindEventMethod(method.Name, definition) != null)
                        continue;

                    string parameters = string.Join(",", method.Parameters.Select(p => p.Type.ToDisplayString()));

                    if (seen.Add(isEvent ? method.Name : $"{method.Name}`{method.Arity}({parameters})"))
                        methods.Add(method);
                    else if (method.Name == "OnDeserialization" && SymbolEqualityComparer.Default.Equals(behaviourType, _behaviourType) &&
                             methods.Any(m => m.Name == method.Name && m.Parameters.Length != method.Parameters.Length))
                        AddError("OnDeserialization can be written with or without the result, but not both.", method.DeclaringSyntaxReferences[0].GetSyntax());
                }
            }

            return methods;
        }

        private void RegisterStructLayouts(ITypeSymbol type)
        {
            while (type is IArrayTypeSymbol array)
                type = array.ElementType;

            if (!UdonTypeSystem.IsUserStruct(type) || _structLayouts.ContainsKey(type))
                return;

            StructLayout layout = GetStructLayout(type);
            if (layout == null)
                return;

            foreach (IFieldSymbol field in layout.Fields)
                RegisterStructLayouts(field.Type);
        }

        /// <summary>
        /// All heap symbols that need an explicit initial value after assembly. This includes the
        /// compiler generated constants, which would otherwise read as the type's default value.
        /// </summary>
        public Dictionary<string, object> ComputeHeapInitialValues()
        {
            Dictionary<string, object> values = new Dictionary<string, object>();

            foreach (Slot slot in _asm.Slots)
            {
                if (slot.InitialIsThis || slot.InitialValue == null)
                    continue;

                values[slot.Name] = slot.InitialValue;
            }

            return values;
        }

        public IReadOnlyList<Slot> Slots => _asm.Slots;

        public int SlotCount => _asm.Slots.Count;

        /// <summary>Heap slots generated before the optimizer ran.</summary>
        public int UnoptimizedSlotCount { get; private set; }

        public int GenericInstantiationCount => _genericInstantiations.Count;

        /// <summary>
        /// Heap size the assembler needs: one slot per declared symbol plus one per unique extern.
        /// </summary>
        public uint HeapSize => _asm.GetHeapSize();

        #region Setup

        private void CreateRootSlots()
        {
            // "this" is resolved by Udon at load time. Only GameObject, Transform, UdonBehaviour and
            // System.Object are supported reference types, so the receiver is declared as the behaviour
            // type (which also satisfies externs declared on IUdonEventReceiver through casting).
            _udonThisSlot = _asm.AddSlot("__this", "VRCUdonUdonBehaviour", null);
            _udonThisSlot.InitialIsThis = true;

            _thisSlot = _udonThisSlot;
            _thisIsStruct = false;

            _asm.AddSlot("__gameObject", "UnityEngineGameObject", null).InitialIsThis = true;
            _asm.AddSlot("__transform", "UnityEngineTransform", null).InitialIsThis = true;

            // Lets GetComponent<T>() on another object check that the behaviour it found is really T.
            Slot typeMarker = _asm.AddSlot(TypeMarkerSymbol, "SystemString", _stringType);
            typeMarker.InitialValue = _behaviourType.ToDisplayString();
            typeMarker.IsConstant = true;
        }

        private void CreateFieldSlots()
        {
            for (INamedTypeSymbol current = _behaviourType; current != null; current = current.BaseType)
            {
                foreach (IFieldSymbol field in current.GetMembers().OfType<IFieldSymbol>().Where(f => f.IsStatic && GetSyncMode(f) != null))
                    AddError($"'{field.Name}' is static, and Udon can only synchronise variables of an object.", field.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax());
            }

            foreach (IFieldSymbol field in GetSerializableFields(_behaviourType))
            {
                string syncMode = GetSyncMode(field);
                bool structSync = syncMode != null && IsSyncedStructField(field);
                string storageType = UdonTypeSystem.GetStorageTypeName(field.Type);
                bool exported = IsExported(field);

                if (syncMode != null)
                {
                    ValidateSyncedField(field, syncMode);
                    HasSyncedVariables = true;

                    if (syncMode != "none")
                    {
                        SyncNeedsContinuous = true;
                        _interpolatedSyncField = field;
                    }

                    if (field.Type is IArrayTypeSymbol && !structSync)
                        _syncedArrayFields.Add(field);

                    // Udon serialises a synced value by its symbol type, so a synced field cannot use
                    // the SystemObject slot that strings and other reference types normally get. Structs
                    // keep the object[] slot: their values travel through the mirrors instead.
                    if (!structSync)
                        storageType = UdonTypeSystem.GetUdonTypeName(field.Type);
                }

                Slot slot = _asm.AddSlot(HeapName(field), storageType, Substitute(field.Type));
                slot.Exported = exported;
                slot.IsField = true;
                slot.SyncMode = structSync ? null : syncMode;
                slot.InitialValue = InitializeInProgram(field, exported || syncMode != null)
                    ? GetDefaultValue(field.Type)
                    : EvaluateFieldInitializer(field);

                if (slot.SyncMode != null && slot.InitialValue == null)
                    slot.InitialValue = GetEmptySyncValue(field.Type);

                _fieldSlots.Add(field, slot);

                // The methods of a generic base class name the field of the definition.
                if (!_fieldSlots.ContainsKey(field.OriginalDefinition))
                    _fieldSlots.Add(field.OriginalDefinition, slot);

                if (slot.Exported)
                    _asm.AddExport(slot.Name);

                if (structSync)
                {
                    TryCreateStructMirror(field, slot, syncMode);
                }

                string onChange = GetChangeCallback(field);

                if (!string.IsNullOrEmpty(onChange))
                {
                    if (syncMode == null)
                        AddError($"'{field.Name}' sets OnChange but is not synced. Add [BetterUdonSynced].", field.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax());
                    else
                        RegisterChangeCallback(field, onChange);
                }
            }
        }

        private static string GetChangeCallback(IFieldSymbol field)
        {
            AttributeData attribute = field.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "BetterUdon.BetterUdonSyncedAttribute");

            if (attribute == null)
                return null;

            foreach (KeyValuePair<string, TypedConstant> argument in attribute.NamedArguments)
            {
                if (argument.Key == "OnChange" && argument.Value.Value is string name && !string.IsNullOrEmpty(name))
                    return name;
            }

            return null;
        }

        /// <summary>
        /// Resolves the method or property setter that <c>OnChange</c> names, mirroring UdonSharp's
        /// <c>FieldChangeCallback</c>.
        /// </summary>
        private void RegisterChangeCallback(IFieldSymbol field, string name)
        {
            SyntaxNode location = field.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
            List<ISymbol> members = new List<ISymbol>();

            // The most derived one first, so that an override wins.
            for (INamedTypeSymbol current = _behaviourType; current != null; current = current.BaseType)
                members.AddRange(current.GetMembers(name));

            IPropertySymbol property = members.OfType<IPropertySymbol>().FirstOrDefault();

            if (property != null)
            {
                if (property.Type is null || !SymbolEqualityComparer.Default.Equals(property.Type, field.Type))
                {
                    AddError($"The OnChange property '{name}' must have the same type as '{field.Name}'.", location);
                    return;
                }

                if (!AccessorHasBody(property.SetMethod))
                {
                    AddError($"The OnChange property '{name}' needs a setter body.", location);
                    return;
                }

                AddSyncedCallback(field, null, property);
                return;
            }

            IMethodSymbol method = members.OfType<IMethodSymbol>()
                .FirstOrDefault(m => m.Parameters.Length == 0 && !m.IsStatic);

            if (method == null)
            {
                AddError($"OnChange '{name}' was not found on '{_behaviourType.Name}'. It must be a parameterless method or a property with a setter.", location);
                return;
            }

            if (IsEnumerator(method.ReturnType))
            {
                AddError($"OnChange cannot start the coroutine '{name}'. Name a void method that calls StartCoroutine({name}()).", location);
                return;
            }

            AddSyncedCallback(field, method, null);
        }

        private static IEnumerable<IFieldSymbol> GetSerializableFields(INamedTypeSymbol type)
        {
            List<INamedTypeSymbol> hierarchy = new List<INamedTypeSymbol>();
            for (INamedTypeSymbol current = type; current != null; current = current.BaseType)
                hierarchy.Insert(0, current);

            foreach (INamedTypeSymbol current in hierarchy)
            {
                string currentName = current.ToDisplayString();
                if (currentName == "BetterUdon.BetterUdonBehaviour" ||
                    current.SpecialType == SpecialType.System_Object ||
                    currentName.StartsWith("UnityEngine.", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (IFieldSymbol field in current.GetMembers().OfType<IFieldSymbol>())
                {
                    if (field.IsStatic || field.IsConst)
                        continue;

                    // Auto property backing fields are implicitly declared; keep them so that
                    // properties declared on the behaviour become heap variables.
                    if (field.IsImplicitlyDeclared && !(field.AssociatedSymbol is IPropertySymbol))
                        continue;

                    yield return field;
                }
            }
        }

        /// <summary>
        /// The heap symbol name for a field. Auto property backing fields are exposed under the
        /// property's name so they can be used as public variables.
        /// </summary>
        private static string GetSlotName(IFieldSymbol field)
        {
            return field.AssociatedSymbol is IPropertySymbol property ? property.Name : field.Name;
        }

        private static bool IsExported(IFieldSymbol field)
        {
            if (HasAttribute(field, "BetterUdon.BetterUdonNoExportAttribute") || !CanBeSetFromOutside(field))
                return false;

            if (field.DeclaredAccessibility != Accessibility.Public &&
                !HasAttribute(field, "UnityEngine.SerializeField"))
            {
                return false;
            }

            if (HasAttribute(field, "UnityEngine.HideInInspector"))
                return false;

            // Unity does not save these, so their value comes from the code and not from the inspector.
            if (GetSyncMode(field) == null && (field.IsReadOnly || HasAttribute(field, "System.NonSerializedAttribute")))
                return false;

            return true;
        }

        /// <summary>Whether the inspector and the network could write the variable, going by its type.</summary>
        private static bool CanBeSetFromOutside(IFieldSymbol field)
        {
            // Auto property backing fields are not Unity serialised, so they cannot be edited through
            // the component's inspector. They still work as heap variables.
            if (field.AssociatedSymbol != null)
                return false;

            // List<T> lives on the heap in a compiler specific layout, so it cannot round-trip through
            // the inspector either.
            if (IsListType(field.Type, out _))
                return false;

            // Unity does not serialise nullables or tuples.
            if (UdonTypeSystem.IsNullable(field.Type, out _) || field.Type is INamedTypeSymbol { IsTupleType: true })
                return false;

            // Delegates are runtime callable state, not a serialisable Udon public variable.
            if (field.Type.TypeKind == TypeKind.Delegate)
                return false;

            if (field.Type is IArrayTypeSymbol delegateArray &&
                delegateArray.ElementType.TypeKind == TypeKind.Delegate)
                return false;

            // Unity does not serialize them either.
            if (IsMultidimensional(field.Type))
                return false;

            // Objects are created by the program. The inspector cannot make one.
            return !HoldsObjects(field.Type);
        }

        private static string GetSyncMode(IFieldSymbol field)
        {
            AttributeData attribute = field.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "BetterUdon.BetterUdonSyncedAttribute");

            if (attribute == null)
                return null;

            int mode = 0;
            if (attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Value is int value)
                mode = value;

            switch (mode)
            {
                case 1: return "linear";
                case 2: return "smooth";
                default: return "none";
            }
        }

        /// <summary>
        /// Udon only synchronises a fixed set of types. That is checked here so the problem is a compile error
        /// instead of a silent value that never arrives (or a world build that refuses to upload).
        /// </summary>
        private void ValidateSyncedField(IFieldSymbol field, string syncMode)
        {
            SyntaxNode location = field.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();

            if (IsMultidimensional(field.Type))
            {
                AddError($"'{field.Name}' has several dimensions, and Udon can only synchronise arrays with one.", location);
                return;
            }

            if (!CanBeSetFromOutside(field))
            {
                AddError($"'{field.Name}' is marked [BetterUdonSynced], but Udon cannot synchronise auto properties, " +
                         "List<T>, nullable values, tuples, delegates or objects.", location);
                return;
            }

            // Structs are handled by their mirrors; the leaves are validated while the mirror is built.
            if (IsSyncedStructField(field))
            {
                if (syncMode != "none")
                {
                    AddError($"'{field.Name}' is a struct, and Udon can only interpolate single values. " +
                             "Use [BetterUdonSynced] without an interpolation mode.", location);
                }

                return;
            }

            Type type = UdonTypeSystem.ToSystemType(field.Type);

            if (type == null)
            {
                AddError($"'{field.Name}' has type '{field.Type.ToDisplayString()}', which could not be resolved.", location);
                return;
            }

            // User enums are lowered to their underlying integer, so that is what gets synced.
            if (field.Type.TypeKind == TypeKind.Enum && UdonTypeSystem.IsUserEnum(field.Type))
            {
                type = Enum.GetUnderlyingType(type);
            }
            else if (field.Type is IArrayTypeSymbol arrayType &&
                     arrayType.ElementType.TypeKind == TypeKind.Enum &&
                     UdonTypeSystem.IsUserEnum(arrayType.ElementType))
            {
                type = Enum.GetUnderlyingType(type.GetElementType()).MakeArrayType();
            }

            if (!VRC.Udon.UdonNetworkTypes.CanSync(type))
            {
                AddError($"'{field.Name}' has type '{field.Type.ToDisplayString()}', which Udon cannot synchronise.", location);
                return;
            }

            if (syncMode == "linear" && !VRC.Udon.UdonNetworkTypes.CanSyncLinear(type))
            {
                AddError($"'{field.Name}' cannot use linear interpolation: '{field.Type.ToDisplayString()}' is not supported.", location);
            }
            else if (syncMode == "smooth" && !VRC.Udon.UdonNetworkTypes.CanSyncSmooth(type))
            {
                AddError($"'{field.Name}' cannot use smooth interpolation: '{field.Type.ToDisplayString()}' is not supported.", location);
            }
        }

        /// <summary>
        /// Reads <c>[BetterUdonBehaviourSyncMode]</c> from the behaviour or a base behaviour.
        /// </summary>
        private void ReadSyncModeOverride() => SyncModeOverride = GetSyncMode(_behaviourType);

        private static int GetSyncMode(INamedTypeSymbol behaviourType)
        {
            for (INamedTypeSymbol current = behaviourType; current != null; current = current.BaseType)
            {
                AttributeData attribute = current.GetAttributes().FirstOrDefault(a =>
                    a.AttributeClass?.ToDisplayString() == "BetterUdon.BetterUdonBehaviourSyncModeAttribute");

                if (attribute != null && attribute.ConstructorArguments.Length > 0 &&
                    attribute.ConstructorArguments[0].Value is int value)
                {
                    return value;
                }
            }

            return 0;
        }

        /// <summary>
        /// Checks that the forced mode is compatible with the synced fields, mirroring UdonSharp's
        /// validation.
        /// </summary>
        private void ValidateSyncModeOverride()
        {
            SyntaxNode location = _behaviourType.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();

            switch (SyncModeOverride)
            {
                case 1: // None
                    if (HasSyncedVariables)
                        AddError("This behaviour is [BetterUdonBehaviourSyncMode(None)], so it cannot have synced variables.", location);
                    SyncNeedsContinuous = false;
                    break;

                case 2: // NoVariableSync
                    if (HasSyncedVariables)
                        AddError("This behaviour is [BetterUdonBehaviourSyncMode(NoVariableSync)], so it cannot have synced variables.", location);
                    // Network events still need a sync mode.
                    SyncNeedsContinuous = true;
                    break;

                case 3: // Continuous
                    if (HasSyncedStructs)
                        AddError("Structs need manual sync; a Continuous behaviour cannot synchronise them.", location);
                    SyncNeedsContinuous = true;
                    break;

                case 4: // Manual
                    if (_interpolatedSyncField != null)
                    {
                        AddError($"'{_interpolatedSyncField.Name}' asks for interpolation, which needs Continuous sync. " +
                                 "Switch the behaviour to Continuous or drop the interpolation mode.",
                                 _interpolatedSyncField.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax());
                    }

                    SyncNeedsContinuous = false;
                    break;
            }
        }

        private static bool HasAttribute(ISymbol symbol, string attributeTypeName)
        {
            return symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == attributeTypeName);
        }

        /// <summary>
        /// Replaces type parameters with the concrete arguments of the active generic instantiation.
        /// Inlined generic method bodies are bound to the generic definition, so every symbol type that
        /// escapes the body has to be rewritten before it becomes a slot or an extern signature.
        /// </summary>
        private ITypeSymbol Substitute(ITypeSymbol type)
        {
            if (type == null)
                return null;

            switch (type)
            {
                case ITypeParameterSymbol typeParameter:
                    for (int i = _typeParameterMaps.Count - 1; i >= 0; i--)
                    {
                        if (_typeParameterMaps[i].TryGetValue(typeParameter, out ITypeSymbol replacement))
                            return replacement;
                    }

                    return typeParameter;

                case IArrayTypeSymbol array:
                {
                    ITypeSymbol element = Substitute(array.ElementType);
                    if (SymbolEqualityComparer.Default.Equals(element, array.ElementType))
                        return array;

                    return _model.Compilation.CreateArrayTypeSymbol(element, array.Rank);
                }

                case INamedTypeSymbol _ when TryGetKeyValuePairTypes(type, out ITypeSymbol keyType, out ITypeSymbol valueType):
                    return MakePairType(Substitute(keyType), Substitute(valueType));

                case INamedTypeSymbol { IsAnonymousType: true } anonymous:
                    return MakeAnonymousType(anonymous);

                case INamedTypeSymbol named when named.IsGenericType:
                {
                    bool changed = false;
                    ITypeSymbol[] arguments = new ITypeSymbol[named.TypeArguments.Length];

                    for (int i = 0; i < arguments.Length; i++)
                    {
                        arguments[i] = Substitute(named.TypeArguments[i]);
                        changed |= !SymbolEqualityComparer.Default.Equals(arguments[i], named.TypeArguments[i]);
                    }

                    if (!changed)
                        return named;

                    try
                    {
                        return named.ConstructedFrom.Construct(arguments);
                    }
                    catch
                    {
                        return named;
                    }
                }

                default:
                    return type;
            }
        }

        private void PushTypeParameterMap(IMethodSymbol method)
        {
            Dictionary<ITypeParameterSymbol, ITypeSymbol> map =
                new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);

            if (method.IsGenericMethod)
            {
                // The body names the type parameters of the definition. 'Box<int>.Map<T>' has a 'T' of its own.
                IMethodSymbol definition = method.OriginalDefinition;

                for (int i = 0; i < definition.TypeParameters.Length && i < method.TypeArguments.Length; i++)
                    map[definition.TypeParameters[i]] = Substitute(method.TypeArguments[i]);
            }

            INamedTypeSymbol containingType = method.ContainingType;
            if (containingType != null && containingType.IsGenericType)
            {
                INamedTypeSymbol definition = containingType.ConstructedFrom ?? containingType;

                for (int i = 0; i < definition.TypeParameters.Length && i < containingType.TypeArguments.Length; i++)
                    map[definition.TypeParameters[i]] = Substitute(containingType.TypeArguments[i]);
            }

            _typeParameterMaps.Add(map);
        }

        private void PushTypeParameterMap(INamedTypeSymbol type)
        {
            Dictionary<ITypeParameterSymbol, ITypeSymbol> map =
                new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);

            for (int i = 0; type != null && i < type.TypeParameters.Length; i++)
                map[type.OriginalDefinition.TypeParameters[i]] = type.TypeArguments[i];

            _typeParameterMaps.Add(map);
        }

        private void PopTypeParameterMap()
        {
            _typeParameterMaps.RemoveAt(_typeParameterMaps.Count - 1);
        }

        private Slot NewSlot(ITypeSymbol type, string hint = null)
        {
            type = Substitute(type);
            string name = "__" + UdonTypeSystem.Sanitize(hint ?? "tmp") + "_" + (_slotCounter++);
            Slot slot = _asm.AddSlot(name, UdonTypeSystem.GetStorageTypeName(type), type);
            slot.Reusable = true;
            _currentBlock?.Locals.Add(slot);
            return slot;
        }

        private IArrayTypeSymbol MakeArrayType(ITypeSymbol elementType)
        {
            return _model.Compilation.CreateArrayTypeSymbol(elementType);
        }

        private Slot NewObjectArraySlot(int size, ITypeSymbol type = null)
        {
            Slot slot = NewSlot(type, "struct");
            CreateObjectArray(slot, size);
            return slot;
        }

        private string NewLabel(string hint)
        {
            return "__" + UdonTypeSystem.Sanitize(hint) + "_" + (_labelCounter++);
        }

        #endregion

        #region Constants and conversions

        private Slot ConstantSlot(ITypeSymbol type, object value, string udonType = null)
        {
            udonType = udonType ?? UdonTypeSystem.GetStorageTypeName(type);
            string key = udonType + "|" + DescribeConstant(value);

            // The type of the slot decides how the value prints, and an enum prints a name.
            if (UdonTypeSystem.IsUserEnum(type))
                key += "|" + type.ToDisplayString();

            if (_constantSlots.TryGetValue(key, out Slot existing))
                return existing;

            Slot slot = _asm.AddSlot("__const_" + (_constantSlots.Count), udonType, type);
            slot.InitialValue = value;
            slot.IsConstant = true;
            _constantSlots.Add(key, slot);

            return slot;
        }

        private static string DescribeConstant(object value)
        {
            if (value == null)
                return "null";

            if (value is float f)
                return "f" + f.ToString("R", CultureInfo.InvariantCulture);

            if (value is double d)
                return "d" + d.ToString("R", CultureInfo.InvariantCulture);

            if (value is Array array)
            {
                // ToString() on arrays is not unique, and struct constants are object[]s, so the
                // contents have to describe the value.
                System.Text.StringBuilder builder = new System.Text.StringBuilder();
                builder.Append(value.GetType().Name).Append('[');

                foreach (object item in array)
                    builder.Append(DescribeConstant(item)).Append(',');

                return builder.Append(']').ToString();
            }

            return value.GetType().Name + ":" + Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private Slot EmitConstant(Slot target, object rawValue, ITypeSymbol type)
        {
            object value = MaterializeConstant(rawValue, type);
            Slot constant = ConstantSlot(type, value);

            if (target != null && target != constant)
                _asm.Copy(constant, target);

            return target ?? constant;
        }

        private object MaterializeConstant(object rawValue, ITypeSymbol type)
        {
            if (rawValue == null)
                return null;

            if (type != null && type.TypeKind == TypeKind.Enum)
            {
                // User enums are stored as their underlying integer, so the constant must not be boxed
                // as an enum value.
                if (UdonTypeSystem.IsUserEnum(type))
                    return ConvertConstant(rawValue, NumericStorageType(type).SpecialType) ?? rawValue;

                Type enumType = UdonTypeSystem.ToSystemType(type);
                if (enumType != null)
                    return Enum.ToObject(enumType, rawValue);

                return rawValue;
            }

            // A constant keeps the type it was written with ('public float speed = 5' yields an int),
            // but the heap slot needs a value of the declared type.
            return IsNumeric(type) ? ConvertConstant(rawValue, type.SpecialType) ?? rawValue : rawValue;
        }

        /// <summary>
        /// Converts a value so it can be used where <paramref name="targetType"/> is expected.
        /// </summary>
        private Slot ConvertTo(Slot value, ITypeSymbol targetType, bool cloneStructs = true)
        {
            if (value == null || targetType == null)
                return value;

            ITypeSymbol sourceType = value.Type;

            if (TryConvertNullable(value, targetType, out Slot nullableResult))
                return nullableResult;

            if (TryConvertToInterface(value, targetType, out Slot interfaceResult))
                return interfaceResult;

            if (sourceType != null && SymbolEqualityComparer.Default.Equals(sourceType, targetType))
                return cloneStructs ? MaybeCloneStruct(value) : value;

            if (targetType is INamedTypeSymbol { IsTupleType: true } && sourceType is INamedTypeSymbol { IsTupleType: true })
                return ConvertTuple(value, targetType);

            if (UdonTypeSystem.IsUserStruct(targetType) && sourceType != null && UdonTypeSystem.IsUserStruct(sourceType))
                return cloneStructs ? MaybeCloneStruct(value) : value;

            if (IsNumeric(sourceType) && IsNumeric(targetType))
                return EmitNumericConversion(value, sourceType, targetType);

            if (targetType.SpecialType == SpecialType.System_String && HasCompiledText(sourceType))
                return EmitCompiledText(value, null);

            if (targetType.SpecialType == SpecialType.System_String && MayPrintObject(sourceType))
                return EmitObjectToString(value, null);

            // A boxed struct has no class name to choose an implementation with.
            if (sourceType?.IsValueType == true && UdonTypeSystem.IsUserInterface(targetType))
                AddError($"The struct '{sourceType.Name}' is used as '{targetType.Name}'. An interface can only hold classes and " +
                         "behaviours. Make it a class, or use a type parameter: void Use<T>(T value) where T : " + targetType.Name + ".");

            if (IsReferenceType(sourceType) && IsReferenceType(targetType))
                return value;

            if (sourceType != null &&
                (sourceType.SpecialType == SpecialType.System_Object || targetType.SpecialType == SpecialType.System_Object))
                return value;

            if (targetType.SpecialType == SpecialType.System_String && sourceType != null &&
                sourceType.SpecialType != SpecialType.System_String)
                return EmitToString(value, sourceType, targetType);

            return value;
        }

        private Slot Rebox(Slot value, ITypeSymbol targetType)
        {
            Slot result = NewSlot(targetType);
            _asm.Copy(value, result);
            return result;
        }

        private Slot EmitConversion(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType)
        {
            Slot result = NewSlot(targetType, "conv");
            string source = UdonTypeSystem.GetUdonTypeName(sourceType);
            string target = UdonTypeSystem.GetUdonTypeName(targetType);
            string signature = $"SystemConvert.__To{GetClrName(targetType)}__{source}__{target}";

            _asm.Push(value);
            _asm.Push(result);
            Extern(signature, "numeric conversion");

            return result;
        }

        /// <summary>
        /// A C# cast truncates toward zero, while System.Convert rounds to the nearest integer.
        /// </summary>
        private Slot EmitTruncatingConversion(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType)
        {
            ITypeSymbol wideType = sourceType.SpecialType == SpecialType.System_Decimal
                ? sourceType
                : Special(SpecialType.System_Double);

            Slot wide = sourceType.SpecialType == wideType.SpecialType
                ? value
                : EmitConversion(value, sourceType, wideType);

            string wideName = UdonTypeSystem.GetUdonTypeName(wideType);
            Slot truncated = NewSlot(wideType, "trunc");
            _asm.Push(wide);
            _asm.Push(truncated);
            Extern($"SystemMath.__Truncate__{wideName}__{wideName}", "numeric truncation");

            return EmitConversion(truncated, wideType, targetType);
        }

        private Slot EmitToString(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType)
        {
            Slot result = NewSlot(targetType, "str");
            _asm.Push(value);
            _asm.Push(result);
            Extern("SystemConvert.__ToString__SystemObject__SystemString", "ToString conversion");
            return result;
        }

        private static string GetClrName(ITypeSymbol type)
        {
            switch (type.SpecialType)
            {
                case SpecialType.System_Boolean: return "Boolean";
                case SpecialType.System_Byte: return "Byte";
                case SpecialType.System_SByte: return "SByte";
                case SpecialType.System_Int16: return "Int16";
                case SpecialType.System_UInt16: return "UInt16";
                case SpecialType.System_Int32: return "Int32";
                case SpecialType.System_UInt32: return "UInt32";
                case SpecialType.System_Int64: return "Int64";
                case SpecialType.System_UInt64: return "UInt64";
                case SpecialType.System_Single: return "Single";
                case SpecialType.System_Double: return "Double";
                case SpecialType.System_Decimal: return "Decimal";
                case SpecialType.System_Char: return "Char";
                case SpecialType.System_String: return "String";
                case SpecialType.System_Object: return "Object";
                default: return UdonTypeSystem.GetUdonTypeName(type);
            }
        }

        private static bool IsIntegral(ITypeSymbol type)
        {
            if (type == null)
                return false;

            switch (type.SpecialType)
            {
                case SpecialType.System_Byte:
                case SpecialType.System_SByte:
                case SpecialType.System_Int16:
                case SpecialType.System_UInt16:
                case SpecialType.System_Int32:
                case SpecialType.System_UInt32:
                case SpecialType.System_Int64:
                case SpecialType.System_UInt64:
                    return true;
            }

            return type.TypeKind == TypeKind.Enum;
        }

        private static bool IsFloating(ITypeSymbol type)
        {
            return type != null &&
                   (type.SpecialType == SpecialType.System_Single || type.SpecialType == SpecialType.System_Double);
        }

        private static bool IsReferenceType(ITypeSymbol type)
        {
            return type != null && (type.IsReferenceType || type.TypeKind == TypeKind.Interface || type.TypeKind == TypeKind.Array);
        }

        #endregion

        #region Diagnostics

        /// <summary>The statement or expression that is being compiled, for errors that name no other place.</summary>
        private SyntaxNode _currentNode;

        private void ValidateExtern(string signature, string context)
        {
            if (!UdonRegistry.Instance.IsAvailable || UdonRegistry.Instance.HasExtern(signature))
                return;

            string advice = UdonAlternatives.GetAdvice(signature);
            AddError(advice ?? $"{context}: Udon does not expose the extern '{signature}'.");
        }

        /// <summary>Names the code that made the compiler fail, unless there is an error that explains it.</summary>
        public void ReportCrash(System.Exception exception)
        {
            if (_diagnostics.Count == 0)
                AddError("Compiler crashed: " + exception);
        }

        private void AddError(string message, SyntaxNode node = null)
        {
            node = node ?? _currentNode;
            FileLinePositionSpan span = default;
            if (node != null)
                span = node.GetLocation().GetLineSpan();

            int line = span.IsValid ? span.StartLinePosition.Line + 1 : 0;
            int column = span.IsValid ? span.StartLinePosition.Character + 1 : 0;

            foreach (CompileDiagnostic existing in _diagnostics)
            {
                if (existing.Line == line && existing.Column == column && existing.Message == message)
                    return;
            }

            _diagnostics.Add(new CompileDiagnostic
            {
                Message = message,
                Line = line,
                Column = column,
            });
        }

        #endregion
    }
}
