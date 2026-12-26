using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Dictionary&lt;K,V&gt; implemented as three heap arrays:
    ///
    ///   [0] = K[] keys
    ///   [1] = V[] values
    ///   [2] = int count
    ///
    /// Lookup is linear. That is slower than the BCL hash table but keeps equality and hashing
    /// monomorphised and correct for primitives and user structs without adding a runtime service.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private const int DictionaryKeysIndex = 0;
        private const int DictionaryValuesIndex = 1;
        private const int DictionaryCountIndex = 2;
        private const int DictionaryCollectionDictionaryIndex = 0;
        private const int DictionaryCollectionKindIndex = 1;

        private static bool TryGetDictionaryTypes(ITypeSymbol type, out ITypeSymbol keyType, out ITypeSymbol valueType)
        {
            keyType = null;
            valueType = null;

            if (!(type is INamedTypeSymbol named) || !named.IsGenericType || named.TypeArguments.Length != 2)
                return false;

            if (named.ConstructedFrom?.ToDisplayString() != "System.Collections.Generic.Dictionary<TKey, TValue>" && !IsDictionaryInterface(type))
                return false;

            keyType = named.TypeArguments[0];
            valueType = named.TypeArguments[1];
            return true;
        }

        private static bool TryGetDictionaryCollectionTypes(ITypeSymbol type, out ITypeSymbol keyType,
            out ITypeSymbol valueType, out bool keys)
        {
            keyType = null;
            valueType = null;
            keys = false;

            if (!(type is INamedTypeSymbol named) || named.ContainingType == null)
                return false;

            if (!TryGetDictionaryTypes(named.ContainingType, out keyType, out valueType))
                return false;

            if (named.Name == "KeyCollection")
            {
                keys = true;
                return true;
            }

            if (named.Name == "ValueCollection")
                return true;

            return false;
        }

        private Slot CreateDictionaryCollection(Slot dictionary, ITypeSymbol collectionType, bool keys)
        {
            Slot wrapper = NewSlot(collectionType, keys ? "keys" : "values");
            CreateObjectArray(wrapper, 2);
            StoreStructField(wrapper, DictionaryCollectionDictionaryIndex, dictionary);
            StoreStructField(wrapper, DictionaryCollectionKindIndex, IntConstant(keys ? 1 : 0));
            return wrapper;
        }

        private Slot DictionaryOfCollection(Slot wrapper)
        {
            Slot dictionary = NewSlot(_objectType, "collectionDictionary");
            PushObjectArrayIndex(wrapper, DictionaryCollectionDictionaryIndex, dictionary);
            return dictionary;
        }


        private Slot CreateDictionary(ITypeSymbol keyType, ITypeSymbol valueType, Slot capacity)
        {
            Slot dictionary = NewSlot(null, "dictionary");
            CreateObjectArray(dictionary, 3);

            Slot keys = NewSlot(MakeArrayType(keyType), "dictionaryKeys");
            CreateArray(keys, MakeArrayType(keyType), capacity);
            StoreStructField(dictionary, DictionaryKeysIndex, keys);

            Slot values = NewSlot(MakeArrayType(valueType), "dictionaryValues");
            CreateArray(values, MakeArrayType(valueType), capacity);
            StoreStructField(dictionary, DictionaryValuesIndex, values);

            StoreStructField(dictionary, DictionaryCountIndex, IntConstant(0));
            return dictionary;
        }

        private Slot DictionaryKeys(Slot dictionary)
        {
            Slot keys = NewSlot(null, "dictionaryKeys");
            PushObjectArrayIndex(dictionary, DictionaryKeysIndex, keys);
            return keys;
        }

        private Slot DictionaryValues(Slot dictionary)
        {
            Slot values = NewSlot(null, "dictionaryValues");
            PushObjectArrayIndex(dictionary, DictionaryValuesIndex, values);
            return values;
        }

        private Slot DictionaryCount(Slot dictionary)
        {
            Slot count = NewSlot(_intType, "dictionaryCount");
            PushObjectArrayIndex(dictionary, DictionaryCountIndex, count);
            return count;
        }

        private void SetDictionaryCount(Slot dictionary, Slot count)
        {
            StoreStructField(dictionary, DictionaryCountIndex, count);
        }

        private void SetDictionaryKeys(Slot dictionary, Slot keys)
        {
            StoreStructField(dictionary, DictionaryKeysIndex, keys);
        }

        private void SetDictionaryValues(Slot dictionary, Slot values)
        {
            StoreStructField(dictionary, DictionaryValuesIndex, values);
        }

        private void EmitEnsureDictionaryCapacity(Slot dictionary, ITypeSymbol keyType, ITypeSymbol valueType, Slot requiredCount)
        {
            ITypeSymbol keysType = MakeArrayType(keyType);
            ITypeSymbol valuesType = MakeArrayType(valueType);

            Slot keys = DictionaryKeys(dictionary);
            Slot values = DictionaryValues(dictionary);
            Slot capacity = ArrayLength(keys);

            string noGrowLabel = NewLabel("dictGrowEnd");
            Slot needsGrow = EmitBinaryOperator(capacity, requiredCount, _intType, "op_LessThan", _boolType, null);
            _asm.JumpIfFalse(needsGrow, noGrowLabel);

            Slot doubled = EmitBinaryOperator(capacity, IntConstant(2), _intType, "op_Multiply", _intType, null);
            Slot belowFour = EmitBinaryOperator(doubled, IntConstant(4), _intType, "op_LessThan", _boolType, null);
            Slot newCapacity = NewSlot(_intType, "dictCapacity");
            Copy(IntConstant(4), newCapacity);

            string useDoubled = NewLabel("dictUseDoubled");
            string capacityChosen = NewLabel("dictCapacityChosen");
            _asm.JumpIfFalse(belowFour, useDoubled);
            _asm.Jump(capacityChosen);
            _asm.MarkLabel(useDoubled);
            Copy(doubled, newCapacity);
            _asm.MarkLabel(capacityChosen);

            Slot tooSmall = EmitBinaryOperator(newCapacity, requiredCount, _intType, "op_LessThan", _boolType, null);
            string capacityReady = NewLabel("dictCapacityReady");
            _asm.JumpIfFalse(tooSmall, capacityReady);
            Copy(requiredCount, newCapacity);
            _asm.MarkLabel(capacityReady);

            Slot grownKeys = NewSlot(keysType, "dictKeysGrown");
            CreateArray(grownKeys, keysType, newCapacity);
            Slot grownValues = NewSlot(valuesType, "dictValuesGrown");
            CreateArray(grownValues, valuesType, newCapacity);

            Slot count = DictionaryCount(dictionary);
            Slot index = NewSlot(_intType, "i");
            Copy(IntConstant(0), index);

            string loopLabel = NewLabel("dictCopyLoop");
            string loopEnd = NewLabel("dictCopyEnd");
            _asm.MarkLabel(loopLabel);
            Slot inRange = EmitBinaryOperator(index, count, _intType, "op_LessThan", _boolType, null);
            _asm.JumpIfFalse(inRange, loopEnd);

            ArrayElementLValue sourceKey = new ArrayElementLValue(this, keys, index, keysType, keyType);
            ArrayElementLValue targetKey = new ArrayElementLValue(this, grownKeys, index, keysType, keyType);
            targetKey.Set(sourceKey.Get(true));

            ArrayElementLValue sourceValue = new ArrayElementLValue(this, values, index, valuesType, valueType);
            ArrayElementLValue targetValue = new ArrayElementLValue(this, grownValues, index, valuesType, valueType);
            targetValue.Set(sourceValue.Get(true));

            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, null), index);
            _asm.Jump(loopLabel);
            _asm.MarkLabel(loopEnd);

            SetDictionaryKeys(dictionary, grownKeys);
            SetDictionaryValues(dictionary, grownValues);
            _asm.MarkLabel(noGrowLabel);
        }

        private Slot EmitDictionaryFindIndex(Slot dictionary, ITypeSymbol keyType, Slot key, SyntaxNode node)
        {
            Slot result = NewSlot(_intType, "dictIndex");
            Copy(IntConstant(-1), result);

            Slot keys = DictionaryKeys(dictionary);
            Slot count = DictionaryCount(dictionary);
            Slot index = NewSlot(_intType, "i");
            Copy(IntConstant(0), index);

            ITypeSymbol keysType = MakeArrayType(keyType);
            string loopLabel = NewLabel("dictFindLoop");
            string nextLabel = NewLabel("dictFindNext");
            string endLabel = NewLabel("dictFindEnd");

            _asm.MarkLabel(loopLabel);
            Slot inRange = EmitBinaryOperator(index, count, _intType, "op_LessThan", _boolType, node);
            _asm.JumpIfFalse(inRange, endLabel);

            ArrayElementLValue keyElement = new ArrayElementLValue(this, keys, index, keysType, keyType);
            Slot equal = EmitValueEquality(keyElement.Get(true), key, keyType, node);
            _asm.JumpIfFalse(equal, nextLabel);

            Copy(index, result);
            _asm.Jump(endLabel);

            _asm.MarkLabel(nextLabel);
            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, node), index);
            _asm.Jump(loopLabel);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitDictionaryGet(Slot dictionary, ITypeSymbol keyType, ITypeSymbol valueType, Slot key, SyntaxNode node)
        {
            Slot index = EmitDictionaryFindIndex(dictionary, keyType, key, node);
            EmitWhen(IsLess(index, IntConstant(0), node), () =>
                EmitFailure(Concatenate(Concatenate(ConstantSlot(_stringType, "KeyNotFoundException: The given key '"),
                    EmitText(key, node), node), ConstantSlot(_stringType, "' was not present in the dictionary."), node)));

            return CopyToTemporary(DictionaryValueAt(dictionary, valueType, index).Get(true));
        }

        private LValue DictionaryValueAt(Slot dictionary, ITypeSymbol valueType, Slot index) =>
            ItemAt(new Sequence { Items = DictionaryValues(dictionary), ElementType = valueType }, index);

        private void EmitDictionarySet(Slot dictionary, ITypeSymbol keyType, ITypeSymbol valueType, Slot key, Slot value, SyntaxNode node)
        {
            Slot index = EmitDictionaryFindIndex(dictionary, keyType, key, node);

            string addLabel = NewLabel("dictAdd");
            string endLabel = NewLabel("dictSetEnd");
            _asm.JumpIfFalse(IsLess(IntConstant(-1), index, node), addLabel);
            DictionaryValueAt(dictionary, valueType, index).Set(value);
            _asm.Jump(endLabel);
            _asm.MarkLabel(addLabel);
            EmitDictionaryAppend(dictionary, keyType, valueType, key, value, node);
            _asm.MarkLabel(endLabel);
        }

        /// <summary><c>Add</c>, which is an error when the key is already there.</summary>
        private void EmitDictionaryAdd(Slot dictionary, ITypeSymbol keyType, ITypeSymbol valueType, Slot key, Slot value, SyntaxNode node)
        {
            EmitWhen(IsLess(IntConstant(-1), EmitDictionaryFindIndex(dictionary, keyType, key, node), node), () =>
                EmitFailure(Concatenate(ConstantSlot(_stringType,
                    "ArgumentException: An item with the same key has already been added. Key: "), EmitText(key, node), node)));
            EmitDictionaryAppend(dictionary, keyType, valueType, key, value, node);
        }

        /// <summary>Adds a key that is known to be new.</summary>
        private void EmitDictionaryAppend(Slot dictionary, ITypeSymbol keyType, ITypeSymbol valueType, Slot key, Slot value, SyntaxNode node)
        {
            Slot count = DictionaryCount(dictionary);
            Slot required = EmitBinaryOperator(count, IntConstant(1), _intType, "op_Addition", _intType, node);
            EmitEnsureDictionaryCapacity(dictionary, keyType, valueType, required);

            Slot keys = DictionaryKeys(dictionary);
            ArrayElementLValue newKey = new ArrayElementLValue(this, keys, count, MakeArrayType(keyType), keyType);
            newKey.Set(key);

            Slot newValues = DictionaryValues(dictionary);
            ArrayElementLValue newValue = new ArrayElementLValue(this, newValues, count, MakeArrayType(valueType), valueType);
            newValue.Set(value);

            SetDictionaryCount(dictionary, required);
        }

        /// <summary><c>new Dictionary&lt;K, V&gt;(entries)</c>.</summary>
        private void EmitDictionaryCopy(Slot dictionary, ITypeSymbol keyType, ITypeSymbol valueType, Slot source, ITypeSymbol sourceType,
            SyntaxNode node)
        {
            if (TryGetDictionaryTypes(sourceType, out _, out _))
            {
                // Setting the capacity copies the entries to arrays of its own.
                SetDictionaryKeys(dictionary, DictionaryKeys(source));
                SetDictionaryValues(dictionary, DictionaryValues(source));
                SetDictionaryCount(dictionary, DictionaryCount(source));
                EmitDictionarySetCapacity(dictionary, keyType, valueType, DictionaryCount(source));
                return;
            }

            QueryOf(source, sourceType, node).Each(entry =>
                EmitDictionaryAdd(dictionary, keyType, valueType, ReadPairPart(entry, "Key"), ReadPairPart(entry, "Value"), node));
        }

        private LValue EmitOutArgument(ExpressionSyntax expression)
        {
            if (expression is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax _ } declaration)
            {
                ILocalSymbol local = GetDeclaredSymbol(declaration.Designation) as ILocalSymbol;
                if (local == null)
                    return null;

                ITypeSymbol type = Substitute(local.Type);
                Slot slot = DeclareLocal(local, type, local.Name);
                EmitDefaultValue(slot, type);
                BoxIfCaptured(local);
                return LocalLValue(FindLocal(local));
            }

            return EmitLValue(expression);
        }

        private readonly Dictionary<ILocalSymbol, KeyValueSlots> _dictionaryForeachValues =
            new Dictionary<ILocalSymbol, KeyValueSlots>(SymbolEqualityComparer.Default);

        private sealed class KeyValueSlots
        {
            public Slot Key;
            public Slot Value;
        }

        private static bool TryGetKeyValuePairTypes(ITypeSymbol type, out ITypeSymbol keyType, out ITypeSymbol valueType)
        {
            keyType = null;
            valueType = null;

            if (!(type is INamedTypeSymbol named) || !named.IsGenericType || named.TypeArguments.Length != 2)
                return false;

            if (named.ConstructedFrom?.ToDisplayString() != "System.Collections.Generic.KeyValuePair<TKey, TValue>")
                return false;

            keyType = named.TypeArguments[0];
            valueType = named.TypeArguments[1];
            return true;
        }

        private bool TryGetDictionaryPairValue(IPropertySymbol property, ExpressionSyntax receiver, out Slot value)
        {
            value = null;

            if (property == null || !TryGetKeyValuePairTypes(property.ContainingType, out _, out _))
                return false;

            ILocalSymbol local = GetSymbolInfo(receiver).Symbol as ILocalSymbol;
            if (local == null || !_dictionaryForeachValues.TryGetValue(local, out KeyValueSlots slots))
            {
                value = ReadPairPart(EmitStructContainer(receiver, GetType(receiver)), property.Name);
                return true;
            }

            value = property.Name == "Key" ? slots.Key : slots.Value;
            return true;
        }

        private bool TryEmitDictionaryCollectionMethod(IMethodSymbol method, InvocationExpressionSyntax invocation,
            out Slot result)
        {
            result = null;

            if (!(invocation.Expression is MemberAccessExpressionSyntax memberAccess))
                return false;

            ITypeSymbol collectionType = GetType(memberAccess.Expression);
            if (!TryGetDictionaryCollectionTypes(collectionType, out ITypeSymbol keyType, out ITypeSymbol valueType,
                    out bool keys))
            {
                if (!TryGetDictionaryCollectionTypes(method.ContainingType, out keyType, out valueType, out keys))
                    return false;
            }

            if (method.Name != "Contains" && method.Name != "ToArray" && method.Name != "CopyTo")
                return false;

            Slot collection = EmitExpression(memberAccess.Expression);
            if (collection == null)
                return false;

            Slot dictionary = DictionaryOfCollection(collection);
            ITypeSymbol elementType = keys ? keyType : valueType;
            ITypeSymbol arrayType = MakeArrayType(elementType);

            switch (method.Name)
            {
                case "Contains":
                {
                    Slot value = ConvertTo(EmitCollectionArgument(invocation.ArgumentList.Arguments[0].Expression, elementType), elementType);
                    result = NewSlot(_boolType, "collectionContains");

                    if (keys)
                    {
                        Slot index = EmitDictionaryFindIndex(dictionary, keyType, value, invocation);
                        Copy(EmitBinaryOperator(index, IntConstant(0), _intType, "op_GreaterThanOrEqual",
                            _boolType, invocation), result);
                        return true;
                    }

                    Slot array = DictionaryValues(dictionary);
                    Slot count = DictionaryCount(dictionary);
                    Slot indexValue = NewSlot(_intType, "i");
                    Copy(IntConstant(0), indexValue);
                    Copy(ConstantSlot(_boolType, false), result);

                    string loopLabel = NewLabel("valuesContainsLoop");
                    string endLabel = NewLabel("valuesContainsEnd");
                    _asm.MarkLabel(loopLabel);
                    Slot inRange = EmitBinaryOperator(indexValue, count, _intType, "op_LessThan", _boolType, invocation);
                    _asm.JumpIfFalse(inRange, endLabel);

                    ArrayElementLValue element = new ArrayElementLValue(this, array, indexValue, arrayType, elementType);
                    Slot equal = EmitValueEquality(element.Get(true), value, elementType, invocation);
                    string nextLabel = NewLabel("valuesContainsNext");
                    _asm.JumpIfFalse(equal, nextLabel);
                    Copy(ConstantSlot(_boolType, true), result);
                    _asm.Jump(endLabel);
                    _asm.MarkLabel(nextLabel);
                    Copy(EmitBinaryOperator(indexValue, IntConstant(1), _intType, "op_Addition", _intType, invocation),
                        indexValue);
                    _asm.Jump(loopLabel);
                    _asm.MarkLabel(endLabel);
                    return true;
                }

                case "ToArray":
                case "CopyTo":
                {
                    Slot source = keys ? DictionaryKeys(dictionary) : DictionaryValues(dictionary);
                    Slot count = DictionaryCount(dictionary);

                    if (method.Name == "ToArray")
                    {
                        result = NewSlot(arrayType, "collectionArray");
                        CreateArray(result, arrayType, count);
                    }
                    else
                    {
                        result = null;
                        Slot target = EmitExpression(invocation.ArgumentList.Arguments[0].Expression);
                        Slot offset = ConvertTo(EmitExpression(invocation.ArgumentList.Arguments[1].Expression), _intType);
                        CopyArrayToOffset(source, target, arrayType, elementType, count, offset, invocation);
                        return true;
                    }

                    Slot index = NewSlot(_intType, "i");
                    Copy(IntConstant(0), index);
                    string loopLabel = NewLabel("collectionCopyLoop");
                    string endLabel = NewLabel("collectionCopyEnd");
                    _asm.MarkLabel(loopLabel);
                    Slot inRange = EmitBinaryOperator(index, count, _intType, "op_LessThan", _boolType, invocation);
                    _asm.JumpIfFalse(inRange, endLabel);
                    ArrayElementLValue sourceElement = new ArrayElementLValue(this, source, index, arrayType, elementType);
                    ArrayElementLValue targetElement = new ArrayElementLValue(this, result, index, arrayType, elementType);
                    targetElement.Set(sourceElement.Get(true));
                    Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, invocation), index);
                    _asm.Jump(loopLabel);
                    _asm.MarkLabel(endLabel);
                    return true;
                }
            }

            return false;
        }

        private void CopyArrayToOffset(Slot source, Slot target, ITypeSymbol arrayType, ITypeSymbol elementType,
            Slot count, Slot offset, SyntaxNode node)
        {
            Slot index = NewSlot(_intType, "i");
            Copy(IntConstant(0), index);
            string loopLabel = NewLabel("copyToLoop");
            string endLabel = NewLabel("copyToEnd");
            _asm.MarkLabel(loopLabel);
            Slot inRange = EmitBinaryOperator(index, count, _intType, "op_LessThan", _boolType, node);
            _asm.JumpIfFalse(inRange, endLabel);

            Slot targetIndex = EmitBinaryOperator(offset, index, _intType, "op_Addition", _intType, node);
            ArrayElementLValue sourceElement = new ArrayElementLValue(this, source, index, arrayType, elementType);
            ArrayElementLValue targetElement = new ArrayElementLValue(this, target, targetIndex, arrayType, elementType);
            targetElement.Set(sourceElement.Get(true));

            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, node), index);
            _asm.Jump(loopLabel);
            _asm.MarkLabel(endLabel);
        }

        private void EmitDictionarySetCapacity(Slot dictionary, ITypeSymbol keyType, ITypeSymbol valueType,
            Slot requestedCapacity)
        {
            ITypeSymbol keysType = MakeArrayType(keyType);
            ITypeSymbol valuesType = MakeArrayType(valueType);
            Slot count = DictionaryCount(dictionary);
            Slot capacity = NewSlot(_intType, "capacity");
            Copy(requestedCapacity, capacity);

            Slot tooSmall = EmitBinaryOperator(capacity, count, _intType, "op_LessThan", _boolType, null);
            string capacityReady = NewLabel("dictCapacityReady");
            _asm.JumpIfFalse(tooSmall, capacityReady);
            Copy(count, capacity);
            _asm.MarkLabel(capacityReady);

            Slot oldKeys = DictionaryKeys(dictionary);
            Slot oldValues = DictionaryValues(dictionary);
            Slot newKeys = NewSlot(keysType, "dictKeysResized");
            CreateArray(newKeys, keysType, capacity);
            Slot newValues = NewSlot(valuesType, "dictValuesResized");
            CreateArray(newValues, valuesType, capacity);

            Slot index = NewSlot(_intType, "i");
            Copy(IntConstant(0), index);
            string loopLabel = NewLabel("dictResizeLoop");
            string endLabel = NewLabel("dictResizeEnd");
            _asm.MarkLabel(loopLabel);
            Slot inRange = EmitBinaryOperator(index, count, _intType, "op_LessThan", _boolType, null);
            _asm.JumpIfFalse(inRange, endLabel);

            ArrayElementLValue sourceKey = new ArrayElementLValue(this, oldKeys, index, keysType, keyType);
            ArrayElementLValue targetKey = new ArrayElementLValue(this, newKeys, index, keysType, keyType);
            targetKey.Set(sourceKey.Get(true));
            ArrayElementLValue sourceValue = new ArrayElementLValue(this, oldValues, index, valuesType, valueType);
            ArrayElementLValue targetValue = new ArrayElementLValue(this, newValues, index, valuesType, valueType);
            targetValue.Set(sourceValue.Get(true));

            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, null), index);
            _asm.Jump(loopLabel);
            _asm.MarkLabel(endLabel);

            SetDictionaryKeys(dictionary, newKeys);
            SetDictionaryValues(dictionary, newValues);
        }

        private void EmitDictionaryTrimExcess(Slot dictionary, ITypeSymbol keyType, ITypeSymbol valueType)
        {
            Slot count = DictionaryCount(dictionary);
            Slot capacity = ArrayLength(DictionaryKeys(dictionary));
            Slot hasExcess = EmitBinaryOperator(capacity, count, _intType, "op_GreaterThan", _boolType, null);
            string endLabel = NewLabel("dictTrimEnd");
            _asm.JumpIfFalse(hasExcess, endLabel);
            EmitDictionarySetCapacity(dictionary, keyType, valueType, count);
            _asm.MarkLabel(endLabel);
        }

        private bool TryEmitDictionaryMethod(IMethodSymbol method, InvocationExpressionSyntax invocation, out Slot result)
        {
            result = null;

            // d.GetValueOrDefault(key) is an extension method.
            ITypeSymbol ownerType = !method.IsStatic
                ? OwnerOf(method, invocation)
                : GetFullName(method.ContainingType) == "System.Collections.Generic.CollectionExtensions" &&
                  invocation.ArgumentList.Arguments.Count < method.Parameters.Length
                    ? (invocation.Expression as MemberAccessExpressionSyntax)?.Expression is ExpressionSyntax receiver ? GetType(receiver) : _conditionalReceiver?.Type
                    : null;

            if (!TryGetDictionaryTypes(ownerType, out ITypeSymbol keyType, out ITypeSymbol valueType))
                return false;

            Slot dictionary = EmitCallReceiver(invocation);
            if (dictionary == null)
                return false;

            SeparatedSyntaxList<ArgumentSyntax> syntax = invocation.ArgumentList.Arguments;

            if (syntax.Count == 2 && !syntax[1].RefKindKeyword.IsKind(SyntaxKind.None))
            {
                Slot key = Hold(ConvertTo(EmitCollectionArgument(syntax[0].Expression, keyType), keyType));
                LValue target = EmitOutArgument(syntax[1].Expression);
                Slot index = EmitDictionaryFindIndex(dictionary, keyType, key, invocation);
                Slot isFound = result = CopyToTemporary(IsLess(IntConstant(-1), index, invocation));
                Slot value = NewSlot(valueType, "found");
                EmitDefaultValue(value, valueType);

                EmitWhen(isFound, () =>
                {
                    Copy(DictionaryValueAt(dictionary, valueType, index).Get(true), value);

                    if (method.Name == "Remove")
                        EmitDictionaryRemoveAt(dictionary, keyType, valueType, index, invocation);
                });

                target?.Set(value);
                return true;
            }

            List<Slot> arguments = EmitCollectionArguments(invocation, method);

            switch (method.Name)
            {
                case "Add":
                    EmitDictionaryAdd(dictionary, keyType, valueType,
                        ConvertTo(arguments[0], keyType), ConvertTo(arguments[1], valueType), invocation);
                    return true;

                case "set_Item":
                    EmitDictionarySet(dictionary, keyType, valueType,
                        ConvertTo(arguments[0], keyType), ConvertTo(arguments[1], valueType), invocation);
                    return true;

                case "TryAdd":
                {
                    Slot key = ConvertTo(arguments[0], keyType);
                    Slot isNew = result = CopyToTemporary(IsLess(EmitDictionaryFindIndex(dictionary, keyType, key, invocation), IntConstant(0), invocation));
                    EmitWhen(isNew, () =>
                        EmitDictionaryAppend(dictionary, keyType, valueType, key, ConvertTo(arguments[1], valueType), invocation));
                    return true;
                }

                case "GetValueOrDefault":
                {
                    Slot index = EmitDictionaryFindIndex(dictionary, keyType, ConvertTo(arguments[0], keyType), invocation);
                    Slot value = result = NewSlot(valueType, "valueOrDefault");

                    if (arguments.Count > 1)
                        Copy(ConvertTo(arguments[1], valueType), value);
                    else
                        EmitDefaultValue(value, valueType);

                    EmitWhen(IsLess(IntConstant(-1), index, invocation), () =>
                        Copy(DictionaryValueAt(dictionary, valueType, index).Get(true), value));
                    return true;
                }

                case "ContainsValue":
                {
                    Slot wanted = ConvertTo(arguments[0], valueType);
                    Sequence values = new Sequence { Items = DictionaryValues(dictionary), ElementType = valueType };
                    result = EmitContainsAny(new Query
                    {
                        ElementType = valueType,
                        Each = body => EmitCountedLoop(DictionaryCount(dictionary), invocation, index =>
                        {
                            Slot value = ItemAt(values, index).Get(false);
                            EmitWhen(EmitValueEquality(value, wanted, valueType, invocation), () => body(value));
                        }),
                    });
                    return true;
                }

                case "EnsureCapacity":
                    EmitEnsureDictionaryCapacity(dictionary, keyType, valueType, ConvertTo(arguments[0], _intType));
                    result = ArrayLength(DictionaryKeys(dictionary));
                    return true;

                case "get_Item":
                    result = EmitDictionaryGet(dictionary, keyType, valueType,
                        ConvertTo(arguments[0], keyType), invocation);
                    return true;

                case "ContainsKey":
                    result = NewSlot(_boolType, "containsKey");
                    {
                        Slot index = EmitDictionaryFindIndex(dictionary, keyType, ConvertTo(arguments[0], keyType), invocation);
                        Copy(EmitBinaryOperator(index, IntConstant(0), _intType, "op_GreaterThanOrEqual",
                            _boolType, invocation), result);
                    }
                    return true;

                case "Remove":
                {
                    Slot index = EmitDictionaryFindIndex(dictionary, keyType, ConvertTo(arguments[0], keyType), invocation);
                    Slot isFound = result = CopyToTemporary(IsLess(IntConstant(-1), index, invocation));
                    EmitWhen(isFound, () => EmitDictionaryRemoveAt(dictionary, keyType, valueType, index, invocation));
                    return true;
                }

                case "Clear":
                    SetDictionaryCount(dictionary, IntConstant(0));
                    return true;

                case "TrimExcess":
                    EmitDictionaryTrimExcess(dictionary, keyType, valueType);
                    return true;

                default:
                    return false;
            }
        }

        private void EmitDictionaryRemoveAt(Slot dictionary, ITypeSymbol keyType, ITypeSymbol valueType, Slot index, SyntaxNode node)
        {
            Slot count = DictionaryCount(dictionary);
            Slot next = Calculate(index, "op_Addition", IntConstant(1), node);
            Slot moved = Calculate(count, "op_Subtraction", next, node);
            Sequence keys = new Sequence { Items = DictionaryKeys(dictionary), ElementType = keyType };
            Sequence values = new Sequence { Items = DictionaryValues(dictionary), ElementType = valueType };

            EmitCountedLoop(moved, node, offset =>
            {
                Slot from = Calculate(next, "op_Addition", offset, node);
                Slot to = Calculate(index, "op_Addition", offset, node);
                ItemAt(keys, to).Set(ItemAt(keys, from).Get(true));
                ItemAt(values, to).Set(ItemAt(values, from).Get(true));
            });

            SetDictionaryCount(dictionary, Calculate(count, "op_Subtraction", IntConstant(1), node));
        }

        private Slot EmitDictionaryCollectionProperty(SyntaxNode access, IPropertySymbol property, Slot collection)
        {
            if (property.Name == "Count")
                return DictionaryCount(DictionaryOfCollection(collection));

            if (property.Name == "IsReadOnly")
                return ConstantSlot(_boolType, true);

            AddError($"{property.ContainingType?.Name}.{property.Name} is not supported by the BetterUdon compiler.", access);
            return NewSlot(property.Type, "bad");
        }

        private Slot EmitDictionaryProperty(SyntaxNode access, IPropertySymbol property, Slot dictionary)
        {
            if (property.Name == "Count")
                return DictionaryCount(dictionary);

            if (property.Name == "Capacity")
                return ArrayLength(DictionaryKeys(dictionary));

            if (IsDictionaryInterface(dictionary.Type) && (property.Name == "Keys" || property.Name == "Values"))
                return EmitDictionaryPart(dictionary, property, access);

            if (property.Name == "Keys")
                return CreateDictionaryCollection(dictionary, property.Type, true);

            if (property.Name == "Values")
                return CreateDictionaryCollection(dictionary, property.Type, false);

            AddError($"Dictionary.{property.Name} is not supported by the BetterUdon compiler.", access);
            return NewSlot(property.Type, "bad");
        }
    }
}
