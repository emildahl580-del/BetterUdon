# BetterUdon — A C# to Udon Compiler for VRChat Worlds

**Version 3.1.0**

BetterUdon compiles C# into ordinary Udon assembly for VRChat worlds. It uses VRChat's assembler and
runs on the stock Udon VM. There is no BetterUdon runtime, no custom interpreter and no hidden scene
service: a BetterUdon world is a normal Udon world with a larger language in front of it.

This document explains the target runtime, how the compiler lowers C# to it, what the language
supports, and where the limits still are.

---

## 1. Why this compiler exists

UdonSharp is useful precisely because it is restricted. It binds a small C# syntax directly to Udon
and rejects anything the VM cannot express. The restriction is real in some places, but in many places
it is a limitation of the transpiler's representation:

- Udon's heap can hold arbitrary CLR object references, including arrays.
- Udon's `EXTERN` instruction can call anything registered by the SDK.
- Udon has `JUMP_INDIRECT`, so a software call/return convention is possible.
- Udon can express user data as arrays of heap values.

BetterUdon starts from those facts. It uses **Roslyn** to understand the project's real C# and lowers a
much larger language onto the same VM. The result is still stock Udon; the gain is in the compiler.

### What 3.1 adds

| Area | Before | 3.1 |
| --- | --- | --- |
| Code that waits | Delayed events | Coroutines, `async` and `await` |
| Speed | | 38% fewer instructions over the benchmarks |
| Networking mistakes | A line in VRChat's log, or nothing | Compile errors with the line in your code |
| Late joiners | Could keep old values of synced structs | Get the values and `OnChange` |
| `GetComponent` variants | One component | Arrays too, and your own behaviours by a base type |

### What 3.0 adds

| Area | Before | 3.0 |
| --- | --- | --- |
| Your own classes | None | Objects, inheritance, interfaces, records and static helper classes |
| Values | Structs | Tuples, nullable values, anonymous types and `int[,]` |
| Queries | None | LINQ and `from ... select`, compiled to loops |
| Recursion | `[RecursiveMethod]` | Found by the compiler, no attribute needed |
| Lambdas | Copied captured variables | Share them with the method, as in C# |
| Collection errors | A default value or a wrong length | Log an error and end the event, like an exception |

### What 2.0 adds

| Area | Before | 2.0 |
| --- | --- | --- |
| Value types | User structs | Structs, nesting, arrays, constructors, methods, `Equals` |
| Collections | `List<T>` | `List`, `Dictionary`, `HashSet`, `Queue`, `Stack`, keys/values, trimming |
| Generics | None | Generic methods and structs, monomorphised |
| Recursion | Direct self-recursion | Direct and mutual recursion |
| Calls | Inlining only | Closed-world virtual/interface dispatch, properties and indexers |
| Callbacks | None | Delegates, events, lambdas, closures, cross-behaviour targets |
| Iteration | `foreach` over built-ins | `yield` state machines, coroutines |
| Patterns | Basic switch | Type/declaration/property patterns and switch expressions |
| Tooling | Assembly view | Complexity budget bar and code-size guards |

---

## 2. The runtime we target

### 2.1 Heap

The Udon heap is a flat array of `(object value, Type type)` pairs. Every variable in a program is an
index into that array. There are no call-stack locals: a program's heap variables *are* its storage.

Values cross the ABI by heap address. An extern receives addresses and casts the boxed values to its
parameter types. A slot's declared type is an initial hint; an assignment can change the runtime type.
If a value is not castable when an extern runs, the VM halts the behaviour.

Two consequences drive the whole compiler:

1. A heap slot can hold any CLR object, including arrays. Structs and collections are represented this
   way.
2. Copying C# value semantics must be explicit. The heap stores references, so a struct copy is a deep
   clone of its field array.

### 2.2 Instructions

The VM is a small stack machine with no native call/return:

| Opcode | Operand | Effect |
| --- | --- | --- |
| `PUSH` | heap index | push an address |
| `POP` | — | discard |
| `COPY` | — | copy the value at the popped address |
| `JUMP` | address | unconditional branch |
| `JUMP_IF_FALSE` | address | pop and branch on `SystemBoolean` |
| `JUMP_INDIRECT` | heap index | branch to an address read from the heap |
| `EXTERN` | heap index | call an SDK function; the operand is rewritten with a cached delegate |
| `NOP` / `ANNOTATION` | — | padding |

`JUMP, 0xFFFFFFFC` means "return": it jumps past the end of the bytecode and halts the invocation.

### 2.3 Externs

An extern name has the form:

```
SomeUdonType.__Method__ParamType1_ParamType2__ReturnType
```

`Ref` is appended for by-reference parameters, `ctor` is used for constructors, and generic arguments
appear as invisible `SystemType` parameters. The runtime resolves the string to a generated wrapper
and caches it.

The compiler validates every signature against the installed SDK's node registry. A missing extern
becomes a compile error naming the exact signature instead of a runtime halt.

### 2.4 Events

An entry point is an `.export`ed label. The VM calls it by name and writes arguments into named heap
symbols such as `onPlayerJoinedPlayer`. Custom events are entry points without a leading underscore.

---

## 3. Compiler architecture

```
BetterUdonBehaviour (C# subclass)
        │
        ▼
┌────────────────────────┐
│ Front end              │  Roslyn: parse Assets/**, build the semantic model,
│ BetterUdonCompiler     │  find BetterUdonBehaviour types
└───────────┬────────────┘
            ▼
┌────────────────────────┐
│ Lowering               │  expressions → slots, statements → labels,
│ BehaviourCodeGenerator │  structs, collections, generics, calls, events
└───────────┬────────────┘
            ▼
┌────────────────────────┐
│ Emission               │  AssemblyBuilder: labels, instruction sizes,
│ AssemblyBuilder        │  data section, heap size
└───────────┬────────────┘
            ▼
┌────────────────────────┐
│ Assembly               │  UAssemblyAssembler + fixed-size heap factory
│ BetterUdonAssembler    │
└───────────┬────────────┘
            ▼
   SerializedUdonProgramAsset → stock Udon VM
```

### 3.1 Front end

The compiler builds a `CSharpCompilation` from every `.cs` file under `Assets/` (excluding `Editor`
folders) plus metadata references to the loaded editor assemblies. The project has already compiled
that code for Unity, so Roslyn gives BetterUdon real overload resolution, conversions and type
inference.

Each class deriving from `BetterUdonBehaviour` is compiled independently. Sources are re-parsed per
compile pass because Roslyn nodes cannot be moved between trees. Results are cached by the newest
source timestamp.

### 3.2 Lowering

The generator is a recursive emitter. Every expression becomes a **slot** (a heap variable), and every
statement becomes control flow over labels.

- **Slot allocation** — one slot per field, local, parameter, temporary and constant, with stable
  names (`__tmp_17`, `__const_3`, `slots`, …).
- **Lvalues** — assignments use an `LValue` abstraction: plain slot, array element, struct field,
  extern member, callback property or list element.
- **Conversions** — `ConvertTo` maps implicit and explicit C# conversions to
  `SystemConvert.__ToX__` externs, with reference conversions free and struct copies explicit.
- **Inlining** — normal user calls, constructors, local functions and property accessors are expanded
  at the call site. Methods that call themselves, and `[RecursiveMethod]` methods,
  are compiled once as callable blocks.
- **Extern construction** — `UdonExternSignatures` builds signatures from Roslyn symbols and validates
  them against the SDK.
- **Monomorphisation** — generic type arguments are substituted through inlined bodies, slots, arrays,
  defaults and extern signatures.

### 3.3 Emission

`AssemblyBuilder` tracks the byte address of each instruction so jumps can resolve. The size table
mirrors the VM:

```
PUSH 8   POP 4   COPY 4   JUMP 8   JUMP_IF_FALSE 8   EXTERN 8   JUMP_INDIRECT 8
```

Labels and exports add no instruction size. An entry point emits `.export name` followed by `name:`.

### 3.4 Assembly and heap sizing

`UdonEditorManager.Assemble` uses a fixed default heap that larger programs overflow. BetterUdon builds
its own `UAssemblyAssembler` with a heap factory sized to the generated slots plus unique externs,
mirroring UdonSharp's approach.

### 3.5 Validation

Before a program is stored, BetterUdon:

1. Checks every extern against the SDK node registry.
2. Serializes and deserializes the program with Udon's serializer.
3. Reports any symbol-table loss as a compile error naming the asset.

The serializer fails softly — it logs a bad value and loses the symbol table — so this round trip is
required for reliable assets.

### 3.6 Output optimization

After lowering, `UdonAssemblyOptimizer` may rewrite the structured instruction list before addresses
are resolved. The passes are independent and controlled by `UdonOptimizationFlags` stored on the
program asset:

| Flag | Work performed |
| --- | --- |
| `Peephole` | Removes NOPs, self copies, push/pop pairs, jumps to the next instruction and repeated tests of a condition. Jumps on the opposite of an `int` comparison where that saves a jump |
| `DeadCode` | Removes instructions after an unconditional jump or halt, threads jump chains and drops unused compiler slots |
| `CopyPropagation` | Replaces copies from constants, event arguments and `this`. Within a block it reads the source of a copy instead of the copy, and lets a call write directly to where its result is copied to. Removes copies whose result is not read before the next write |
| `SlotReuse` | Computes a control-flow graph, live-in/live-out sets and an interference graph, then coalesces copy pairs and colours same-typed temporaries |

`Recommended` is all four; `None` leaves the lowering untouched. The inspector sets
`BetterUdonProgramAsset.OptimizationFlags`, recompiles immediately when a box changes and redraws the
complexity bar from the new metrics.

Safety rules:

- Exported fields, synced variables, constants, event arguments and recursion return-address slots
  are never reused or removed.
- Only compiler-generated locals and temporaries (`__…` slots) are candidates.
- Two slots are shared only when their Udon storage type matches and their live ranges do not overlap.
- The parser follows Udon's evaluation stack, including values carried across an extern call. It uses
  the SDK node registry for each extern's input/output arity and treats `ref`/`out` operands as writes.
- An indirect jump lists the call sites it can return to, so callable blocks are analysed like other code.
- If an arity is unknown, the lifetime and copy passes
  decline to run for that program rather than guessing. Peephole and unreachable-code removal are
  still safe and still run.

---

## 4. Value types

### 4.1 Representation

A user struct is lowered to an `object[]` whose elements are its fields in declaration order:

```csharp
public struct InventorySlot          // object[] { itemId, durability, filled }
{
    public int itemId;
    public float durability;
    public bool filled;
}
```

Nested structs are arrays inside arrays. Struct fields of a behaviour are heap slots holding the field
array. Any field type Udon can store can live inside a struct: primitives, Unity structs, strings,
references and other structs.

### 4.2 Copy semantics

Every C# operation that copies a value performs an explicit deep clone:

| C# operation | Lowered operation |
| --- | --- |
| `b = a` | `b = Clone(a)` |
| `f(a)` | parameter slot = `Clone(a)` |
| `return a` | result slot = `Clone(a)` |
| `var x = s.field` | `x = Clone(Get(s, index))` |
| `s.field = v` | `Set(s, index, Clone(v))` |
| `arr[i] = v` | `Set(arr, i, Clone(v))` |

Reference-typed fields are copied as references, as C# requires.

### 4.3 Lvalues

A write through a struct chain must not copy intermediate values:

```csharp
stats.weapon.itemId = 42;

// ref := stats            (no copy)
// ref := Get(ref, 0)      (no copy: the nested array itself)
// Set(ref, 0, 42)
```

The lvalue chain therefore uses non-copying reads. Only the final store copies.

### 4.4 Struct methods and constructors

A struct method call binds `this` to the receiver's storage and inlines the body, so field mutations
are visible to the caller when the receiver is a variable. A call on a temporary — a method result or
a property — operates on a copy, matching C#.

Constructors allocate the field array, fill defaults, and inline the constructor body with `this`
bound to it.

### 4.5 Equality

A user struct's `Equals` and collection equality are member-wise. `List<MyStruct>.Contains`,
`IndexOf`, `Remove`, dictionary keys and `HashSet` membership all use the same value comparison.

---

## 5. Collections

Udon has no collection nodes. All collections are compiler intrinsics built from plain arrays.

### 5.1 `List<T>`

`List<T>` is a two-element heap object:

```
[0] = T[] items
[1] = int count
```

It is a reference type: assignment aliases, mutations are visible through every reference, and
`List<MyStruct>` stores cloned elements.

| Member | Implementation |
| --- | --- |
| `Count` | stored count |
| `Capacity` | element-array length; settable |
| `Add` | grow if needed, store, increment |
| `AddRange`, `InsertRange`, `new List<T>(items)` | copy an array, list, queue, set, or the keys or values of a dictionary |
| `Sort` | `Array.Sort` for numbers, otherwise a merge sort that keeps the order of equal items |
| `Find...`, `Exists`, `TrueForAll`, `FindAll`, `RemoveAll`, `ForEach`, `ConvertAll` | loop that calls the delegate |
| `Reverse`, `GetRange`, `RemoveRange`, `LastIndexOf` | loop |
| `Insert` | grow, shift up, store |
| `RemoveAt` | shift down, decrement |
| `Remove` | `IndexOf` then `RemoveAt` |
| `Contains` / `IndexOf` | linear scan with value equality |
| `Clear` | count = 0 |
| `ToArray` | allocate and copy |
| `TrimExcess` | shrink the backing array to the count |
| `this[i]` | array element read/write |
| `foreach` | index loop over live count |

Growth doubles capacity with a floor of 4, matching the BCL policy.

### 5.2 Other collections

| Type | Representation | Coverage |
| --- | --- | --- |
| `Queue<T>` | `[T[] items, int count]` | `Enqueue`, `Dequeue`, `Peek`, `Count`, `Contains`, `Clear`, `ToArray`, `CopyTo`, `TryDequeue`, `TryPeek`, `TrimExcess` |
| `Stack<T>` | `[T[] items, int count]` | `Push`, `Pop`, `Peek`, `Count`, `Contains`, `Clear`, `ToArray`, `CopyTo`, `TryPop`, `TryPeek`, `TrimExcess` |
| `HashSet<T>` | `[T[] items, int count]` | `Add`, `Remove`, `RemoveWhere`, `Contains`, `Count`, `Clear`, `CopyTo`, `UnionWith`, `IntersectWith`, `ExceptWith`, `SymmetricExceptWith`, `Overlaps`, `SetEquals`, `IsSubsetOf` and its variants, `TrimExcess` |
| `Dictionary<K,V>` | `[K[] keys, V[] values, int count]` | indexer, `Add`, `TryAdd`, `ContainsKey`, `ContainsValue`, `TryGetValue`, `GetValueOrDefault`, `Remove` with and without `out`, copy constructor, `Count`, `Clear`, `TrimExcess`, `KeyValuePair` foreach |

Queue dequeue shifts the live elements down with one `Array.Copy`; Stack uses the tail as its top. Dictionary and
HashSet use member-wise equality and a linear scan instead of a hash table. This is slower than the BCL but
keeps equality correct for primitives, strings and user structs without a runtime service. For numbers, `bool`,
`char`, strings and user enums the scan is one call of `Array.IndexOf` when the SDK exposes it, and a loop otherwise.

What throws in C# logs the same error and ends the event, like `throw` does: reading a key that is not in the
dictionary, `Add` with a key that is already there, `Dequeue`, `Pop` and `Peek` on an empty collection, and `Insert` and
`RemoveAt` with an index outside the list. `list[i]` is not checked against `Count`, because that would slow down every
loop: an index between `Count` and the capacity reads an old or empty value. After a removal, values keep the order in
which they were added, while a .NET set or dictionary may put the next new value in the gap.

### 5.3 Dictionary keys and values

`dictionary.Keys` and `dictionary.Values` are stored wrappers around the dictionary:

```csharp
Dictionary<int, string> map = new Dictionary<int, string>();
map[1] = "one";
map[2] = "two";

Dictionary<int, string>.KeyCollection keys = map.Keys;
int count = keys.Count;              // 2
if (keys.Contains(2)) { ... }
int[] copy = keys.ToArray();

foreach (int key in keys)
    sum += key;
```

`Count`, `Contains`, `ToArray`, `CopyTo` and `foreach` are supported for both collections.

### 5.4 Capacity and trimming

`List<T>.Capacity` is settable and preserves live elements. `TrimExcess()` is implemented for `List`,
`Queue`, `Stack`, `HashSet` and `Dictionary`.

Unity's .NET profile does not expose `Queue<T>.Capacity` or `Dictionary<K,V>.Capacity`, so those
properties cannot be written in source even though the underlying representation has a capacity.

### 5.5 Collection performance

The important cost is not the representation but the generated code. Every list operation is inlined;
a loop that calls `Add` per element expands code, and `foreach` over a dictionary is linear. The
inspector complexity bar exists to make that growth visible.

### 5.6 Delegates in collections

Delegate element types are stored as `SystemObject` values, so a collection of delegates is an
`object[]` of the compiler's delegate invocation arrays. `List<Action>`, `Dictionary<string, Action>`,
`Queue<Action>`, `Stack<Action>`, `HashSet<Action>` and `Action[]` all accept method groups, lambdas
and existing delegate variables:

```csharp
List<Action> callbacks = new List<Action>();
callbacks.Add(OnOpen);
callbacks.Add(() => count++);
callbacks[0]();

Dictionary<string, Action> map = new Dictionary<string, Action>();
map["open"] = OnOpen;
map["open"] += OnClose;
```

Indexer reads and writes, `Add`, `Insert`, `Remove`, `Contains`, `AddRange`, `ToArray`, `foreach`,
`Enqueue`/`Dequeue`, `Push`/`Pop` and `TryGetValue` all use the same delegate lowering. Delegate
equality compares the invocation entries (method ID, target and closure reference), which makes
`Contains`, `Remove`, `HashSet` membership and delegate dictionary keys match C#. Delegates are runtime
state, not inspector-serialisable; create and populate the collection in `Start`.

---

## 6. Language coverage

### 6.1 Expressions and statements

| Feature | Lowering |
| --- | --- |
| `ref` / `out` / `out var` / `out _` | inline, copy in, copy back after the call |
| `ref int x = ref a[i]` | `x` stands for the element, with the array and index of that moment |
| Implicit numeric conversions | integral → floating and floating → `double`, including extern constructor arguments |
| `in` | inline, copy in only |
| Named / optional / `params` | argument-to-parameter binding, constants, packing |
| Local functions | inlined; captures resolve to enclosing slots; as a delegate they work like a lambda |
| Tuples | `object[]`, like a struct |
| Objects of your own classes | `object[]` with the class name, the fields and the events; never copied, methods inlined |
| Records | objects of a class with generated `Equals`, `==`, `ToString`, `Deconstruct` and `with` |
| `int[,]` | `object[]` with one array of all elements, then the length of each dimension |
| `KeyValuePair<K,V>` | `object[]`, like a tuple |
| Text of structs, tuples and collections | built by the compiler from the static type |
| `T?` | object slot holding null or the boxed value; operators test for null first |
| Auto properties | backing field slot |
| Properties with bodies | accessor bodies inlined on get and set |
| `?.` | null test and guarded block |
| `??` / `??=` | control flow |
| `is null` / `is not null` | equality against an object-typed null constant |
| `switch` / `when` | chain of pattern tests with guards |
| `?:` | branch and convert both arms to the result type |
| `nameof(x)` | compile-time string |
| String interpolation | string `op_Addition` concatenation, `String.Format` for `{value,alignment:format}` |
| Casts between number types | truncate and wrap like unchecked C#; tested against the range of the type inside `checked` |
| Struct operators and conversions | inlined |
| `foreach` over collections, strings, grids and `transform`, also with `var (a, b)` | index loop |
| LINQ and `from ... select` | one loop per chain; lambdas are inlined; sorting and grouping use lists |
| `new { a, b }` | `object[]`, like a tuple that can be null |
| `IEnumerable<T>`, `IReadOnlyList<T>`, `IList<T>` | a `List<T>`; an array gets a list object around the same array |
| `a[^1]`, `a[1..3]` | length minus index, `Array.Copy` or `Substring` |
| `value is int` on an `object` | `Type.IsInstanceOfType` |
| `typeof(T)` | `System.Type` heap constant |
| `GetComponent<T>()`, `GetComponentsInChildren<T>()` and the other variants | Udon `SystemType` overload / marker lookup for behaviours |
| `base.Method()` | inlined like a local method |
| Methods that call themselves, `[RecursiveMethod]` | jumpable block with software frames |
| Generic methods and structs | monomorphised |
| Virtual and interface calls | closed-world type-marker dispatch |
| User enums | underlying integer; the names are only compiled in where a value is printed |
| Extern enums (`KeyCode`, `Space`) | real Udon enum type; `==` uses `Object.Equals`, a number becomes an enum through a table |
| `text[0]`, `vector[1]`, `match.Groups[1]` | the `get_Item` function of Udon, or `get_Chars` |
| Extern struct initialisers | `new Color(...)`, `new Vector3(...)` baked as values |

### 6.2 Functions and properties

Local functions are inlined and can capture enclosing locals. Properties work whether they are auto
properties, have explicit getter/setter bodies, or are expression-bodied. Private setters and accessor
bodies behave like normal C#.

### 6.3 Patterns and switch expressions

`is`, `switch` statements and switch expressions share the same patterns: constant, relational, type,
declaration, `var`, property, tuple, and combinations with `and`, `or` and `not`:

```csharp
if (target is Enemy enemy)
    enemy.Damage(10);

if (target is Enemy { Health: > 0 })
    ...
```

Property patterns read through the same dispatch/storage paths as ordinary property access. The matched
value is evaluated once and compared in its own type:

```csharp
string label = health switch
{
    > 75 => "healthy",
    > 25 => "hurt",
    _ => "critical",
};
```

### 6.4 Enums, types and Unity helpers

User-defined enums are stored as their underlying integer, so comparisons, casts, `[Flags]` and switch
work as C# expects. Extern enums keep their Udon enum type but have no operators in the registry. The compiler compares
them with `Object.Equals` and calculates with them as numbers. Udon cannot make such an enum from a number, so the program
gets a table with all values. That works for enums without negative values and up to 4095.

Udon has no function of `System.Enum`. `GetValues`, `GetNames`, `GetName`, `IsDefined`, `Parse`, `TryParse`, `ToObject`,
`HasFlag` and `CompareTo` are compiled from the declaration, so the enum has to be known: `typeof(Rank)` or a type
parameter, not a variable of type `Type`.

`typeof(T)` produces a real `System.Type` heap constant. `GetComponent<T>()` and its common variants
work for BetterUdon behaviours and normal Unity component types.

### 6.5 Exceptions and unsupported syntax

There is no `catch`, and there cannot be one. When an extern fails, for example at a null object or an index past the end,
the VM ends the event, and `UdonBehaviour` marks the behaviour as failed. From then on it runs no event of that behaviour,
so no compiled code can react. A `catch` that only worked for your own `throw` would look like protection without
giving it, so the compiler rejects every `catch`. Check first: `!= null`, `Utilities.IsValid`, `index < array.Length`,
`TryGetValue`, `int.TryParse`.

`throw new SomeException("text")` logs `SomeException: text` as an error and ends the event. The behaviour keeps
working. A behaviour that called this one continues after the call, because Udon cannot unwind it, and the
`finally` and `using` blocks of calling methods do not run. Within a method, `using` and `finally` run on every
other way out: at the end, and on `return`, `break`, `continue`, `goto case` and `throw`.

Udon does not detect overflow, so inside `checked` the program tests each result itself, and ends the event with an
`OverflowException` like `throw` does. That makes the calculation slower, most of all for `long` and `ulong`.
As in C#, methods that are called from a `checked` block are not checked. `unsafe` is outside the compiler's model.

---

## 7. Generics

Generic methods and generic structs are monomorphised. The compiler substitutes the concrete type
arguments into the inlined body and emits a specialised copy:

```csharp
private T Identity<T>(T value) => value;

int a = Identity(7);
string b = Identity("hello");
```

Each call gets its own slots and conversions. `Box<int>` and `Box<string>` are separate struct layouts.

Supported inside generic bodies:

- `default(T)`, `new T()` for value types, `typeof(T)`
- `T[]` creation and element access
- `List<T>` and other generic collections
- `ref` / `out` / `in` parameters
- nested generic calls, including calls to other generic methods
- `where T : struct`, `class`, `new()` constraints that only need substitution
- `IComparable<T>.CompareTo` for numeric types and user structs

There is no runtime generic instantiation. Every concrete instantiation must be visible at compile
time. Generic `BetterUdonBehaviour` components are not supported.

Because every call site can produce a specialised body, generic breadth affects code size. The
compiler reports an error above 256 generic instantiations in one behaviour, and the inspector bar
shows the same ratio.

---

## 8. Recursion

Udon has no native call stack, and BetterUdon normally inlines a method where it is called. A method that calls
itself, directly or through others, cannot be inlined. The compiler finds these methods by itself:

```csharp
private int Factorial(int n) => n <= 1 ? 1 : n * Factorial(n - 1);

private bool IsEven(int n) => n == 0 || IsOdd(n - 1);
private bool IsOdd(int n) => n != 0 && IsEven(n - 1);
```

When inlining reaches a method that is already being inlined, the behaviour is compiled again with that method as a
labelled block. A call stores a return address and jumps to the block; the block returns with `JUMP_INDIRECT`. When a
call can lead back to the block it is in, the caller's slots are pushed onto a growable heap stack first and restored
after the call returns.

This works for methods, properties, operators, constructors and local functions, with `ref` and `out` parameters, for
generic methods (one block for each set of type arguments), on your own classes and structs, on other behaviours, and
for events with arguments and `[NetworkCallable]` methods.

`[RecursiveMethod]` is optional. On a method that does not call itself it gives one block instead of a copy at every
call, which makes a program smaller when a long method is called from many places.

Restrictions:

- a method that never stops calling itself logs an error and ends the event when the stack holds a million values.

The frame stack grows to twice the size the current frame needs when it fills up.

---

## 9. Delegates, events and closures

Delegates are represented as an invocation array. Each entry contains a target behaviour, a method ID
and an optional closure object. Invoking one calls the dispatcher of its signature, a callable block like a
recursive method, which holds each target's code once.

Supported delegate shapes include:

- `System.Action`
- `System.Action<T>` and other `Action<...>` overloads
- `System.Func<TResult>` and `System.Func<..., TResult>`
- your own delegate types, also with `ref` and `out` parameters

Generic methods can be delegates: `Func<int, int> f = Same;`. All reference types share a signature, which is why
an `Action<Animal>` can be used as an `Action<Dog>`, like in C#.

A delegate value can come from a method group or a lambda. Lambdas are accepted wherever a delegate
value is expected, including constructor and method arguments:

```csharp
private Action onReady;
private Func<int, int> transform;

private void Ready() { ... }

private void Configure()
{
    onReady = Ready;
    onReady += () => Debug.Log("ready");

    transform = value => value * 2;

    var item = new CallbackBox((Transform thing) => thing.position = Vector3.zero);
}
```

`+=` and `-=` add and remove subscribers. Invocation loops over the entries and inlines each target.
A captured variable is shared: it lives in a one element `object[]` that the method and every lambda
point to. A new one is created each time the declaration runs, so each loop iteration has its own.

`event` fields use the same representation, so multi-subscriber events work:

```csharp
public event Action<Item> ItemAdded;

ItemAdded?.Invoke(item);   // zero, one or many subscribers
```

Cross-behaviour method groups are supported: the entry stores the target behaviour and invokes the
target body against that receiver.

---

## 10. Iterators

An iterator used directly in `foreach` is compiled into a resumable state machine in the caller:

```csharp
private IEnumerable<int> Numbers(int count)
{
    for (int i = 0; i < count; i++)
        yield return i;
}

foreach (int number in Numbers(4))
    total += number;
```

A state slot records which `yield` was reached. Locals live on the heap, so re-entering the block jumps
back after the previous yield. Nested loops, arguments, locals, struct elements and `yield break` work.

An iterator can be a method of a behaviour, of your own class or struct, an extension method or a local function. It
can loop over another iterator, and LINQ can use it: `Numbers(9).Where(i => i > 2).Sum()`.

### 10.1 LINQ

A query is not an object. The compiler knows for each LINQ method how to emit its loop, and emits what happens with a
value inside the loop that produces it. `enemies.Where(e => e.IsAlive).Select(e => e.Health).Sum()` is one loop
with the condition and the addition in it, in the same order as in C#. `OrderBy`, `GroupBy`, `Reverse` and `Join` collect
the values in a list first.

`var alive = enemies.Where(...)` names the query. It runs each time the variable is used, and sees the changes to
the list since then. Because a query is only known while compiling, the variable cannot be replaced or used in a lambda,
and a query cannot be stored in a field. `ToList()` makes a normal list of it. `Distinct`, `Union`, `Intersect`, `Except`,
`GroupBy`, `ToLookup`, `lookup[key]` and `ToDictionary` compare each value with all earlier ones, so they are slow for more than about a hundred.

An iterator that loops over itself, or has a `yield` inside `try`, `finally` or `using`, cannot be placed inside the loop. It
becomes an object, as in 10.2, which costs a little more. One with such a `try` can only be used by `foreach`, not by LINQ.

### 10.2 Enumerator objects

A method with `yield` that returns `IEnumerator` or `IEnumerator<T>` gives a real object. It can be stored in a field, an
array or a list, passed to other methods and behaviours, and used with `MoveNext`, `Current` and `Dispose`. Each call
gives an object of its own, so any number of them can be busy at once, and the method can be virtual or call itself.

```csharp
private IEnumerator<int> Numbers(int count)
{
    for (int i = 0; i < count; i++)
        yield return i;
}

IEnumerator<int> numbers = Numbers(4);
while (numbers.MoveNext())
    total += numbers.Current;
```

The object is an `object[]` with the address where the method goes on and the variables that it still needs there.
`yield` inside `try`/`finally` and `using` works, and `Dispose` runs the `finally` blocks. Your own classes can implement
`IEnumerator` as well.

### 10.3 Coroutines

`StartCoroutine`, `StopCoroutine` and `StopAllCoroutines` work as in Unity:

```csharp
private IEnumerator Fade(float seconds)
{
    for (float t = 0; t < seconds; t += Time.deltaTime)
    {
        _light.intensity = 1f - t / seconds;
        yield return null;
    }
}

public override void Interact() => StartCoroutine(Fade(2f));
```

| `yield return` | Goes on |
| --- | --- |
| `null`, or another value | in the next frame |
| `new WaitForSeconds(2f)`, `new WaitForSecondsRealtime(2f)` | in the first frame after that time |
| `new WaitUntil(() => ...)`, `new WaitWhile(() => ...)` | when the condition is true or false. It is asked once per frame |
| your own class that derives from `CustomYieldInstruction` or implements `IEnumerator` | when `keepWaiting` or `MoveNext` is false |
| `Other()`, `StartCoroutine(Other())`, or a `Coroutine` | when that coroutine has ended |

`IEnumerator Start()` works, and so do `OnTrigger...`, `OnCollision...` and `OnMouse...` events that return `IEnumerator`.
`other.StartCoroutine(...)` runs a coroutine on another behaviour. Coroutines stop when their GameObject becomes inactive,
and go on when only the component is disabled.

The timing is that of Unity 2022.3, which was measured: every `yield return` costs at least one frame, also when the
condition is already true or the other coroutine has already ended. `StopCoroutine` also stops what `yield return Other()`
runs, but not what `yield return StartCoroutine(Other())` started, and it does not run `finally` blocks. Only one
coroutine can wait for another one.

Every coroutine that waits uses one delayed event of VRChat per wait. A coroutine that waits for seconds therefore costs
nothing in the meantime, and one that waits for a frame or a condition costs a little every frame.

What is different from Unity:

- `WaitForFixedUpdate` and `WaitForEndOfFrame` are errors while compiling. VRChat has no delayed event that arrives at those
  moments of the same frame;
- the name in `StartCoroutine("Fade")` and `StopCoroutine("Fade")` has to be known while compiling;
- a `throw` in a coroutine ends the event that runs it. In the part before the first `yield`, that includes the method
  that called `StartCoroutine`;
- coroutines only run for the local player, like all code. Sync the state that the others have to see.

Anything can change while a coroutine or an `async` method waits. Synced variables and the owner have the values of now
afterwards, so check `Networking.IsOwner(gameObject)` again before you change synced variables. A player can have left:
check `Utilities.IsValid(player)`. `NetworkCalling.CallingPlayer` is only known until the first wait, so store it in a
variable before that. Arguments and local variables keep their values.

### 10.4 `async` and `await`

An `async` method can return `void`, `Task` or `Task<T>`, and can be a lambda or a local function:

```csharp
private async Task<int> Countdown(int seconds)
{
    for (; seconds > 0; seconds--)
        await Task.Delay(1000);

    return Networking.LocalPlayer.playerId;
}

public override async void Interact() => Debug.Log(await Countdown(3));
```

| Supported | |
| --- | --- |
| Waiting | `Task.Delay(milliseconds)`, `Task.Yield()`, any `Task` or `Task<T>` |
| Together | `Task.WhenAll`, `Task.WhenAny`, with tasks, an array or a list |
| Your own | `TaskCompletionSource<T>` with `Task`, `SetResult` and `TrySetResult` |
| Ready ones | `Task.CompletedTask`, `Task.FromResult`, `IsCompleted`, `Result` |

`await` works everywhere in an expression and inside `try`/`finally`. A method goes on at once when the task has already
ended. Everything runs on the main thread, so `Task.Run`, `Wait` and `ContinueWith` are errors while compiling, and so are
`ValueTask`, `await foreach` and cancellation tokens. `Result` of a task that has not ended would wait for ever; it logs an
error and ends the event.

Different from .NET: a `throw` ends the event that is running, as everywhere in Udon. The task then never ends, and what waits
for it does not go on. When a `Task.Delay`, a `Task.Yield` and a coroutine are due in the same frame, the order between them
can differ from Unity. An `async` method does not stop when its GameObject becomes inactive. That is the same in Unity, and
different from a coroutine.

---

## 11. Inheritance, interfaces and dispatch

Every BetterUdon behaviour in the project is visible at compile time. A polymorphic call is lowered to
a switch over the receiver's hidden `__betterUdonType` marker. Each branch inlines the concrete
implementation against the receiver.

This covers:

- `virtual`, `override`, `abstract` and interface methods;
- virtual/interface properties;
- virtual/interface indexers;
- `is` and `as` against known behaviour, class and interface types.

```csharp
public interface IDamageable
{
    void Damage(int amount);
    int Health { get; }
}

public class Target : BetterUdonBehaviour, IDamageable
{
    public int health;
    public virtual void Damage(int amount) => health -= amount;
    public virtual int Health => health;
}

public class ArmoredTarget : Target
{
    public override void Damage(int amount) => health -= amount / 2;
    public override int Health => health;
}
```

`base.Damage(...)` is statically bound and is not dispatched. A null receiver runs no branch.

Objects of your own classes use the class name in their first element instead of `__betterUdonType`. A member that a
class overrides, or that is called through an interface, gets one callable block per program. It compares the name
with every class of the project that fits and runs the matching implementation, so an implementation can call the same
member on other objects. A member that nothing overrides is inlined. When behaviours and
classes implement the same interface, the program first checks which of the two the receiver is. Calling a member on a
null object stops the program. A generic method has one block for each set of type arguments, and `ref` and `out`
parameters are copied back from the block after the call.

An interface method with a body runs for every type that does not implement it. What the body uses of the interface
is dispatched again.

The possible classes include every constructed generic class that any script can reach, such as a `Box<string>` that
a generic method creates, so a behaviour can use objects that another one made. A value of type `object` is turned
into text the same way: if it is one of your objects its `ToString` runs.

An object stores the variables of its base classes first, so code of a base class finds them in the same place.
Variable initializers, base constructors and constructor bodies run in the same order as in C#.

Structs are only dispatched as the type argument of a constrained generic method. BCL runtime type tests are outside
this closed-world model.

---

## 12. Cross-behaviour calls

A reference to another BetterUdon behaviour behaves like a normal C# reference for the supported member
kinds. The callee body is inlined with the receiver bound as `this`, so calls are synchronous.

```csharp
public class Door : BetterUdonBehaviour
{
    public Lever lever;

    public void Open()
    {
        if (!lever.pulled)
            return;

        lever.uses = lever.uses + 1;   // field read/write
        lever.Total = 5;               // property
        int marks = lever.Play(3);     // method with argument and return value
        marks += lever[0];             // indexer
    }
}
```

Supported:

- fields, including struct copies across the behaviour boundary;
- methods with arguments and return values;
- properties and indexers;
- private fields and nested calls inside the inlined body;
- `transform`, `gameObject`, `enabled`, `SendCustomEvent`, `GetProgramVariable` and
  `SetProgramVariable` resolve against the receiver;
- typed `GetComponent<T>()` using the hidden type marker.

A call is synchronous because the code is inlined. `SendCustomEvent` is synchronous too: it runs the event of that name
before the next statement. Use `SendCustomEventDelayedSeconds` or `SendCustomEventDelayedFrames` to run one later.

`GetComponentInChildren`, `GetComponentInParent`, `GetComponents`, `GetComponentsInChildren` and `GetComponentsInParent`
find behaviours too, also by a base type. Udon cannot search by behaviour type, so they look at every `UdonBehaviour` they
find. Keep the result in a variable instead of searching in `Update`. The versions that fill a `List<T>` are not supported.

### 12.1 Instantiate and Destroy

Udon only exposes `VRCInstantiate` for GameObjects. BetterUdon adds a compiler special case so a
behaviour reference can be cloned directly:

```csharp
[SerializeField] private BetterUdonCubeBehaviour cubePrefab;

public void Spawn()
{
    BetterUdonCubeBehaviour clone = Instantiate(cubePrefab);
    clone.Tint(Color.red);

    GameObject cloneObject = Instantiate(cubePrefab.gameObject);
    BetterUdonCubeBehaviour lookup = cloneObject.GetComponent<BetterUdonCubeBehaviour>();
}
```

The lowering is:

1. read the original behaviour's `gameObject`;
2. call `VRCInstantiate.Instantiate` on it;
3. resolve the clone's backing `UdonBehaviour` with the same type-marker scan as
   `GetComponent<T>()`.

`Instantiate(gameObject)` returns the clone GameObject. The clone's C# component values are the
edit-time surface; the running program uses the clone's own Udon heap. `Destroy(clone)` removes only the
component, exactly like Unity, so use `Destroy(clone.gameObject)` to remove the spawned object.
`Instantiate` overloads with a parent, position or rotation are not supported yet; instantiate first and
then set the transform.

Several BetterUdon behaviours can live on one GameObject, including two components of the same type.
Each proxy owns its own backing `UdonBehaviour`.

`GetComponent<T>()` for a behaviour type returns `null` on a prefab asset. VRChat loads a program only for
objects in the scene, and `GetProgramVariable` returns `null` until then, so neither the type marker nor the
prefab's fields can be read. Read them from an instantiated copy, or keep the values in serialized arrays.

### 12.2 Editor play mode

The C# component stays on the object in editor play mode so that its inspector keeps working, but Unity
event methods such as `Awake`, `Start`, `Update` and `OnTriggerEnter` do not run on it: only the Udon
program handles them, as in a built world. Editor messages such as `OnValidate` still run, and so does any
other method called from C#, on the component's own fields.

---

## 13. Networking

### 13.1 Synced variables

`[BetterUdonSynced]` marks a public field for Udon synchronization:

```csharp
public class Door : BetterUdonBehaviour
{
    [BetterUdonSynced] public bool open;
    [BetterUdonSynced] public SyncSample state;

    public void Toggle()
    {
        TakeOwnership();
        open = !open;
        RequestSerialization();
    }
}
```

The compiler generates the sync metadata and any entry points needed to pack/unpack structs. You do
not write serialization callbacks unless you want to observe or adjust values.

Rules:

- synced fields can be public, private or hidden; `List<T>`, auto properties, tuples and nullable values cannot be synced;
- a synced `string`, `VRCUrl` or array without a starting value starts empty, because VRChat does not send a behaviour while
  one of its synced variables is null. If one of them, or an element, is null when it is sent, it becomes empty;
- the field type must be syncable (`UdonNetworkTypes.CanSync`);
- synced fields are stored with their precise Udon type, not `SystemObject`;
- interpolation is requested per field with `BetterUdonSyncMode.Linear` or `Smooth`.

### 13.2 Sync modes

`[BetterUdonBehaviourSyncMode]` accepts `Any`, `None`, `NoVariableSync`, `Continuous` and `Manual`,
with the same validation UdonSharp applies.

| Mode | Effect |
| --- | --- |
| `Any` | default, derived from synced fields |
| `Manual` | values sent on `RequestSerialization()`; no interpolation |
| `Continuous` | forces continuous sync; arrays and structs are rejected |
| `None` | no sync and no network events |
| `NoVariableSync` | network events only |

Sync mode belongs to the **GameObject**, not the behaviour. Udon's `SyncMethod` setter applies to every
`UdonBehaviour` on the object, so several behaviours on one object share one mode. A behaviour without synced variables
follows the others. When one needs `Manual` and another `Continuous`, the editor logs a warning: put them on two objects.
VRChat does not allow manual sync next to `VRCObjectSync`, so `Any` becomes `Continuous` there. Arrays and structs cannot be
synced that way and need another object.

### 13.3 Network events and callables

`SendCustomNetworkEvent(NetworkEventTarget.All, "Open")` works on any behaviour with a sync mode other
than `None`. Parameters are supported on `[NetworkCallable]` entry points:

```csharp
[NetworkCallable(30)]
public void Apply(int amount, string label) { ... }

public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Apply), 9, "net");
```

The compiler validates public, non-static, void, at most eight parameters, no `ref`/`out`/`params`/
defaults, no overloads, and a rate from 1 to 100 events per second (5 if you leave it out). Enums of your own are sent as
numbers. When the name is known while compiling, as with `nameof`, the number and types of the arguments are checked too:
VRChat does not convert them, so an `int` for a `float` parameter needs a cast. The method itself is checked as well: it has
to exist, and without `[NetworkCallable]` it has to be a public void method without parameters. These mistakes are errors because
VRChat only writes them to the log. `NetworkCalling.SendCustomNetworkEvent(door.udonBehaviour, ...)` gets the same checks.
Parameter symbols are named `<Method>_<parameter>__param` and the client metadata uses the same names.

Things to know about network events in VRChat:

- `NetworkCalling.CallingPlayer` is the player who sent the event. Store it in a variable first: it is null again after a
  `yield` or `await`, and after an event that this one sends to the local player.
- An event for the local player, with `All` or `Self`, can run at once, before the line after `SendCustomNetworkEvent`.
- Events also run for a player who is still loading, before `OnEnable` and `Start`. Variables with an initializer are ready
  then, but what `Start` sets is not.
- A method without `[NetworkCallable]` runs on every behaviour of the GameObject that has a method with that name. With
  `[NetworkCallable]` only the behaviour that the event was sent to runs it.
- Events above the rate of a method wait in a queue. `NetworkCalling.GetQueuedEvents` tells how many.

### 13.4 Change callbacks

`[BetterUdonSynced(OnChange = nameof(Handler))]` runs a parameterless method or property setter after
another value of that variable arrives:

```csharp
[BetterUdonSynced(OnChange = nameof(OnHealthChanged))] public int health;

private void OnHealthChanged()
{
    UpdateBar();
}
```

The callbacks run on `OnDeserialization`, when all variables have their new values and struct mirrors are unpacked, and
before the user's `OnDeserialization` body. `_onVarChange_<name>` notes which variables changed. Values that arrive before
`Start` are reported after it, and values that VRChat delivers without `OnDeserialization` in the next frame.

An object that is inactive in the scene does not start, and VRChat does not call `OnDeserialization` or
`OnPreSerialization` on it until it does. `OnChange` runs all the same, before `Start`, so a callback can activate its own
object: `gameObject.SetActive(visible)`. Synced structs are sent and received there too. Do not count on something that `Start`
prepares in such a callback.

- They do not run for the player who changes the variable, and not when the same value arrives again. Someone who joins
  late gets a callback for each variable that differs from its starting value.
- While a property setter runs, the variable still has its old value. The setter stores the new one; if it does not, the
  new value is stored after it.
- Structs and arrays are compared by their contents. Variables with interpolation are not compared: their callback runs
  each time values arrive.

### 13.5 Structs and struct arrays

A struct is an `object[]`, which Udon cannot sync directly. BetterUdon flattens it into hidden synced
scalars:

```
__sync_sample_hits              %SystemInt32       .sync
__sync_sample_seconds           %SystemSingle      .sync
__sync_sample_nested_active     %SystemBoolean     .sync
__sync_sample_nested_position   %UnityEngineVector3 .sync
```

`__sync_version` (`%SystemInt32`) goes with them. It is 0 until structs were packed, so nobody unpacks mirrors that are still
empty, and different in everything that is sent.

Struct arrays add a synced length plus parallel arrays for each leaf. Packing runs in generated
`_onPreSerialization`; unpacking runs at the top of `_onDeserialization`. Both are generated when the
script does not declare them.

Struct sync is always manual. Every leaf must be a syncable scalar; nested structs are flattened
recursively. A null struct array packs as length 0 and unpacks as an empty array.

---

## 14. Editor tooling

Selecting a BetterUdon behaviour shows:

- the normal Unity fields;
- a **BetterUdon** box with **Recompile**, **Copy Assembly** and a link to the program asset;
- a **Program** box with generated assembly and disassembly;
- a **complexity bar**.

The complexity bar combines three measurements:

| Metric | Guidance budget |
| --- | ---: |
| Heap slots | 20,000 |
| Instruction words | 50,000 |
| Generic instantiations | 256 |

It fills from green through yellow/orange to red as the worst ratio grows. Over-budget programs also
receive a compile-time diagnostic. These are BetterUdon guardrails: Udon uses 32-bit heap/program
addresses and does not impose the same counts.

Public fields and private `[SerializeField]` fields are both exported as Udon public variables, so a
private inspector reference such as

```csharp
[SerializeField] private Door target;
```

works exactly like a public field. `[HideInInspector]`, `[BetterUdonNoExport]`, auto-property backings
and `List<T>` fields are not exported.

`Tools > BetterUdon > Run Diagnostics` compiles every behaviour and writes the assembly, errors,
entry points and initial heap values to `Library/BetterUdonReport.txt`.

---

## 15. Validation and testing

Every extern signature is checked against the installed SDK's node definitions. Every compiled program
is also serialized and deserialized once with Udon's serializer before it is stored. That turns the
serializer's silent symbol-table loss into a compile error.

`dotnet run --project Tests~` runs the regression tests without Unity: each case runs as ordinary C# and as a compiled
program, and both have to log the same. `Tests~/README.md` explains what that does not prove.

---

## 16. Limits

BetterUdon cannot add capabilities the runtime lacks.

| Limit | Reason |
| --- | --- |
| No `catch` | After an exception, `UdonBehaviour` never runs the behaviour again. See 6.5 |
| A query or iterator cannot be stored in a field or returned from a longer method | It only exists while compiling; use `ToList()` |
| No virtual methods that return `IEnumerable<T>` with `yield` | The loop is placed where it is used. `IEnumerator<T>` has no such limit |
| No `GetEnumerator()` of a collection | Not implemented; reported as a compile error |
| No `StringComparer`, `Comparer<T>` or `IEqualityComparer<T>` | Udon has none of them, and every dictionary would have to carry one. Your own `IComparer<T>` classes work in `Sort`, `OrderBy` and `ThenBy` |
| No `WaitForFixedUpdate` or `WaitForEndOfFrame` | VRChat has no delayed event at those moments |
| A `Stack<T>` or dictionary cannot be stored as `IEnumerable<T>` | Udon cannot tell at runtime which collection a variable holds |
| An `object` that holds a struct, tuple or collection prints as `System.Object[]` | The array does not contain its C# type |
| `==` on two `object` variables that hold numbers can give another result than in C# | It compares whether both are the same box, and Udon makes boxes at other moments. Use `Equals`, which compares the numbers |
| A behaviour prints as an `UdonBehaviour` | Udon has one component type for all behaviours. Print `name` or `GetType().Name` |
| No record `GetHashCode`, own `PrintMembers` or own copy constructor | Not implemented; reported as a compile error |
| `int[,]` cannot be synced, inspected or passed to .NET methods | It is an `object[]` that only the program understands |
| An index past the end of a row in `int[,]` is not detected | Only the array that holds all elements checks its bounds |
| No `is` test on an `object` for own structs, own enums and collections | They are arrays and numbers in Udon |
| `list[i]` between `Count` and the capacity is not detected | A check would slow down every loop |
| No runtime generic construction | Udon cannot instantiate a generic type at runtime |
| No generic behaviour components | Unity component types cannot be generic |
| No `unsafe`, threads or native code | Not exposed by Udon. `lock` runs its body, because nothing else runs at the same time |
| No struct in a variable of an interface type | An interface can only hold classes and behaviours, which know their type at runtime |
| Changing a list during `foreach` over it is not detected | A check would slow down every loop |
| Calling a null delegate or event does nothing, where C# throws | The call loops over the handlers, and there are none |
| Finalizers never run | Udon does not tell when an object is no longer used |
| Casts between behaviours are not checked | A wrong cast gives a behaviour of the wrong type; use `is` or `as` |
| No `record struct` | Requires C# 10; the project compiles as C# 9 |
| No list patterns | Require C# 11; the project compiles as C# 9 |
| Static variables are per behaviour | Udon programs cannot share memory, so `Score.Total` is separate in each behaviour |
| Static constructors run early | They run before the first event, not at the first use of the type |
| No `ref` returns, and a `ref` variable cannot change its target | A reference is resolved by the compiler, it does not exist in Udon |
| Objects cannot be synced or edited in the inspector | An object is an `object[]` that only the program understands |
| A null object is not always noticed | A method called on null only stops the program when it uses a field |
| BCL surface is limited | Only SDK externs and implemented intrinsics are callable |
| No open-world type checks | Dispatch and `is`/`as` use the project's closed-world type table |

### What to use instead

The compiler reports these with the line in your code and the same advice.

| Not supported | Use |
| --- | --- |
| `Task.Run`, `Thread` | An `async` method or a coroutine, which run on the main thread |
| `ValueTask` | `Task` |
| `WaitForFixedUpdate`, `WaitForEndOfFrame` | `yield return null` |
| `LinkedList<T>` | `List<T>`, `Queue<T>` or `Stack<T>` |
| `SortedDictionary`, `SortedList`, `SortedSet`, `PriorityQueue` | `List<T>` with `Sort`, or `OrderBy` |
| `ArrayList`, `Hashtable` | `List<object>`, `Dictionary<object, object>` |
| `Span<T>`, `Memory<T>`, `ArraySegment<T>` | An array, or `array[start..end]` |
| `Tuple<int, string>` | `(int, string)` |
| `Lazy<T>` | `value ??= Create()` |
| `MathF` | `Mathf` |
| `HashCode.Combine(a, b)` | `a * 31 + b` |
| `Console`, `Environment` | `Debug.Log`, `Time.time`, `"\n"` |
| `StringComparer`, `Comparer<T>`, `IEqualityComparer<T>` | A lambda or your own `IComparer<T>` class in `Sort`, or changed keys such as `ToLowerInvariant()` |
| `list.GetEnumerator()` | `foreach` |
| `GetInvocationList` | A `List<Action>` |
| `HttpClient`, `Uri` | `VRCStringDownloader`, `VRCImageDownloader`, `VRCUrl` |
| `PlayerPrefs`, `Resources` | `PlayerData`, a public field |
| `Awake` | `Start` or `OnEnable` |
| `OnGUI` | A Canvas |
| `OnApplicationPause`, `OnApplicationQuit` | `OnPlayerSuspendChanged`, `OnPlayerLeft` |
| `OnVideoPlay`, `OnVideoPause` | `OnVideoStart`, the video player's `IsPlaying` in `Update` |

Additional authoring notes:

- initialisers of synced and inspector variables must be compile-time constants. Other initialisers can be any
  expression and run before the first event that the behaviour receives, so not while its GameObject is inactive;
- auto property and collection backings are not Unity-serializable;
- Unity object references are not baked into program assets; Udon fills them from public variables;
- `SendCustomEvent` runs the event at once, also from `Start`.

---

## 17. Conclusion

The Udon VM is a capable heap machine with a small instruction set and a registry of callable
functions. Most of what UdonSharp forbids is not forbidden by that machine; it is absent because the
transpiler has no representation for it.

BetterUdon shows that a real semantic front end and deliberate lowering can support value types,
generic containers, recursion, delegates, iterators, pattern matching and synchronous cross-behaviour
calls while still producing stock Udon programs.
