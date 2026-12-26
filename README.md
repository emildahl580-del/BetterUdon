# BetterUdon

### Write C#. Run Udon.

BetterUdon is a C#-to-Udon compiler for VRChat worlds. It targets the stock Udon VM, uses VRChat's
own assembler, and adds none of its own runtime code. You write the C# you already know; BetterUdon
turns it into ordinary Udon assembly and the world runs it exactly like any other Udon program.

The interesting part is what you no longer have to work around. UdonSharp is a deliberately small
language: no user-defined value types, no collections, no generics, no recursion, no delegates, no
iterators, and no synchronous cross-behaviour calls. BetterUdon compiles a much larger slice of C#.

## At a glance

- **Structs with real value semantics**: constructors, fields, mutating methods, nesting, arrays and
  member-wise equality.
- **Objects of your own classes**: `new Enemy()` with constructors, methods, properties, indexers and events,
  shared by reference and stored in variables, collections and other behaviours. They can inherit from each other
  and implement interfaces.
- **Records**: `record Item(string Name, int Price)` with equality by value, `with`, deconstruction, inheritance
  and `ToString`.
- **Grids**: `int[,]` and arrays with more dimensions, with initializers, `GetLength` and `foreach`.
- **Collections**: `List<T>`, `Dictionary<K,V>`, `HashSet<T>`, `Queue<T>`, `Stack<T>`, `KeyValuePair`,
  `Keys`/`Values`, `foreach`, set operations such as `UnionWith`, `TryAdd`, `TryDequeue` and `string.Join`.
- **Enums**: names, flags, `Enum.GetValues`, `Enum.TryParse` and `HasFlag`, for your own and Unity's enums.
- **Generics**: generic methods and generic structs, monomorphised per instantiation, including
  `default(T)`, `new T()`, `typeof(T)`, `T[]` and `ref`/`out T`.
- **Recursion**: methods, properties, constructors and local functions that call themselves or each other, without an
  attribute, on a growable runtime frame stack.
- **C# call semantics**: `ref`, `out`, `in`, `out var`, `out _`, `ref` variables, named and optional arguments, `params`, local
  functions with captures, and implicit numeric conversions such as passing `int` where a `float` is
  expected.
- **Unity-style fields**: public fields and private `[SerializeField]` fields both appear in the normal
  inspector and become Udon public variables; you do not need to make a reference public just to use it
  from the program.
- **Properties**: auto properties, private setters, expression-bodied properties and properties with
  explicit getter/setter bodies.
- **Delegates and events**: `Action`, `Action<T>`, `Func<..., TResult>`, your own delegate types with
  `ref`/`out` parameters, method groups, capturing
  lambdas, `+=`/`-=`, multicast events and cross-behaviour targets. Lambdas work as constructor and
  method arguments as well as assignments.
- **Iterators**: `yield return` and `yield break`, lowered to a resumable state machine, on behaviours, your own
  classes and extension methods.
- **Coroutines**: `StartCoroutine`, `StopCoroutine`, `WaitForSeconds`, `WaitUntil`, nested coroutines, `IEnumerator Start()`,
  and `IEnumerator` objects that you can store and pass on.
- **async and await**: `Task`, `Task<T>`, `Task.Delay`, `Task.Yield`, `Task.WhenAll`, `Task.WhenAny` and
  `TaskCompletionSource<T>`, also in lambdas.
- **LINQ**: `Where`, `Select`, `OrderBy`, `GroupBy`, `Join`, `First`, `Sum`, `ToList` and most other methods, and
  `from ... where ... select`. A chain of them compiles to one loop.
- **Anonymous types**: `new { item.Name, item.Price }`.
- **Interfaces of collections**: variables and parameters of type `IEnumerable<T>`, `IReadOnlyList<T>`, `IList<T>`,
  `IDictionary<K,V>` and similar.
- **Interfaces and inheritance**: virtual, override, abstract and interface calls for methods,
  properties and indexers, resolved against the behaviours and classes in the project.
- **Pattern matching**: type, declaration, property, tuple, relational, `and`/`or`/`not` and `var`
  patterns, in `is`, `switch` statements and switch expressions.
- **Tuples and nullables**: named tuples, deconstruction and swaps, `int?` with lifted operators, `??`
  and `.Value`.
- **Cross-behaviour C#**: synchronous methods, properties, indexers and fields on another BetterUdon
  behaviour, with arguments, return values and private state behaving like normal C#.
- **Several behaviours on one object**, including two components of the same type.
- **Networking**: synced structs and struct arrays, interpolation, sync modes, `OnChange` callbacks
  and parameterised `[NetworkCallable]` events.
- **Editor tooling**: generated assembly and disassembly in the inspector, a compile button and a
  green-to-red complexity bar.

## A small example

A backpack is a good test: it needs a value type, two collections, an event, a pattern match and a
synced value, without any boilerplate for Udon's heap.

```csharp
using BetterUdon;
using System;
using System.Collections.Generic;

public struct Item
{
    public string name;
    public int value;

    public Item(string name, int value)
    {
        this.name = name;
        this.value = value;
    }

    public void Upgrade(int amount)
    {
        value += amount;
    }
}

public class Backpack : BetterUdonBehaviour
{
    [BetterUdonSynced] public int coins;

    public List<Item> items;
    public Dictionary<string, int> counts;

    public event Action<Item> ItemAdded;

    private void Start()
    {
        items = new List<Item>();
        counts = new Dictionary<string, int>();

        Add(new Item("Sword", 10));
        Add(new Item("Potion", 3));
    }

    public void Add(Item item)
    {
        items.Add(item);
        counts[item.name] = counts.ContainsKey(item.name) ? counts[item.name] + 1 : 1;
        ItemAdded?.Invoke(item);
    }

    public Item Best()
    {
        Item best = items[0];

        foreach (Item item in items)
        {
            if (item.value > best.value)
                best = item;
        }

        return best;
    }

    public void SellBest()
    {
        Item item = Best();
        coins += item.value;
        items.Remove(item);
        RequestSerialization();
    }

    public string Rarity(Item item) => item.value switch
    {
        > 50 => "rare",
        > 10 => "uncommon",
        _ => "common",
    };
}
```

The details that matter:

- `Item` is a struct, so `best`, `item` and `items[0]` are independent values. Copying one never aliases
  another.
- `List<Item>` and `Dictionary<string, int>` work without boxing wrappers or manual array bookkeeping.
- `ItemAdded` is a multicast event. `?.Invoke` calls one subscriber, ten, or none, as in C#.
- `Rarity` uses a switch expression and relational patterns.
- `coins` is a synced public field. `RequestSerialization()` is the only network call in the example.
- `Start` creates the collections. `private List<Item> items = new List<Item>();` works too, for variables that
  are neither synced nor shown in the inspector.

## Install

BetterUdon needs Unity 2022.3 and the **VRChat SDK - Worlds 3.8.1 or newer**, in a world project made with the VRChat
Creator Companion. Unity's Package Manager does not check the SDK version: with an older SDK the Console shows compile
errors about `UdonNetworkCalling`. Update the SDK in the Creator Companion first.

The git install needs [Git](https://git-scm.com/) on your computer. `main` is the 3.x line; use a pinned tag if you want
a fixed point.

1. Open **Window > Package Manager**.
2. Press **+** → **Add package from git URL…**
3. Paste one of these:

   Main line:

   ```
   https://github.com/emildahl580-del/BetterUdon.git
   ```

   Pinned 3.0 release:

   ```
   https://github.com/emildahl580-del/BetterUdon.git#v3.0.0
   ```

### Other installs

- **Local clone** — `git clone https://github.com/emildahl580-del/BetterUdon.git Packages/com.betterudon`.
- **Zip** — take `BetterUdon-3.0.0.zip` from the
  [releases page](https://github.com/emildahl580-del/BetterUdon/releases) and extract it into `Packages/`, so that
  `Packages/com.betterudon/package.json` exists.
- **Copy** — copy the package folder into your project's `Packages/` directory.

Use one of these routes, not two: a folder in `Packages/` wins over a git URL.

## Update

1. Back up or commit your project, and read **Changed** for the new version in the [changelog](CHANGELOG.md).
2. Replace the package. Your behaviours, their values and the programs in `Assets/BetterUdonPrograms` stay.
   - **Git URL** — add the URL with the new tag again, or change the tag in `Packages/manifest.json`. Without a tag, press
     **Update** in Package Manager.
   - **Folder** — close Unity, delete `Packages/com.betterudon` and extract the new zip. For a clone, run `git pull`.
3. Run `Tools > BetterUdon > Compile All Programs`, also when nothing looks wrong. Programs of different versions
   cannot always work together, and a build does not recompile prefabs that are not in the scene.
4. Look at the Console. A program that does not compile is reported there, and keeps its old version until you fix it.

## Getting started

1. Add a component deriving from `BetterUdon.BetterUdonBehaviour` to a GameObject.
2. Write normal C#. Public fields become Udon public variables.
3. Press **Recompile** in the component Inspector, or run
   `Tools > BetterUdon > Compile All Programs`.
4. Press Play. ClientSim runs the generated program exactly like a normal Udon behaviour.

The **Program** box shows the generated assembly and disassembly. It also contains a complexity bar
that fills from green to red as the program approaches BetterUdon's own budgets for heap slots,
instruction words and generic instantiations. Those are guidance values, not hard Udon limits.

`Tools > BetterUdon > Run Diagnostics` compiles every behaviour and writes the generated assembly,
errors, entry points and initial heap values to `Library/BetterUdonReport.txt`.

## What UdonSharp cannot do

This is the practical difference, not a marketing table:

| UdonSharp restriction | BetterUdon |
| --- | --- |
| No user-defined structs | Structs with constructors, mutating methods, nesting and value semantics |
| No objects of your own classes | `new Enemy()` with constructors, methods, properties, events, inheritance and interfaces, shared by reference |
| No collections | `List<T>`, `Dictionary<K,V>`, `HashSet<T>`, `Queue<T>`, `Stack<T>` |
| No generics | Generic methods and generic structs, monomorphised |
| No recursion | Direct and mutual recursion, without an attribute |
| No `ref` / `out` | `ref`, `out`, `in`, `out var`, copy-in/copy-back |
| No local functions | Local functions with captures |
| No delegates or events | Method groups, lambdas, capturing closures, multicast events |
| No iterators | `yield return` / `yield break` for `foreach` and LINQ |
| No coroutines | `StartCoroutine`, `WaitForSeconds`, `WaitUntil` and the rest |
| No `async` | `async` / `await` on the main thread |
| No LINQ | LINQ, compiled to loops |
| No interface or virtual dispatch | Closed-world dispatch for methods, properties and indexers |
| No cross-behaviour methods | Synchronous inlined calls with arguments and return values |
| No multiple behaviours per object | Several behaviours, including duplicates of the same type |
| No pattern matching | `is` patterns, property patterns, switch expressions |
| No tuples or `int?` | Tuples, deconstruction and nullable values |
| No `?.` / `??=` | Supported |
| No `typeof` | Supported, including generic `typeof(T)` |

## How it works

BetterUdon asks **Roslyn** for the semantic model of the project's actual C# sources. It then lowers
each behaviour into a Udon program:

1. **Front end** — parse every `.cs` file under `Assets/`, resolve real C# symbols, overloads and
   conversions.
2. **Lowering** — turn expressions, statements, structs, collections, generics, calls and events into
   heap slots and labels. Normal calls are inlined; methods that call themselves become callable blocks.
3. **Emission** — build Udon assembly, validate every extern signature against the installed SDK, and
   assemble it with VRChat's toolchain.
4. **Storage** — serialize the resulting `UdonProgram` into a normal Udon program asset.

Nothing custom runs in the world. At runtime it is stock Udon: the same VM, heap and externs as any
other world.

### Output optimization

The compiled program is optimized by default. The behaviour inspector's **Program** box has four
independent tick boxes, and changing one recompiles the program immediately so the complexity bar shows
the effect:

| Toggle | What it removes |
| --- | --- |
| Remove redundant instructions | NOPs, self copies, push/pop pairs, jumps to the next instruction and repeated tests of a condition |
| Remove unreachable code | Code after an unconditional jump or halt, plus unused compiler temporaries |
| Propagate copies | Copies into temporaries that only repeat another value, copies of a result to where it belongs, and dead copies |
| Reuse heap slots | Compiler temporaries whose live ranges do not overlap |

**Recommended** enables all four; **None** leaves the raw lowering untouched. The optimizer never
removes or shares an exported field, a synced variable, a constant or an event argument, so the
inspector's public variables and the network layout keep working. It only rewrites compiler-generated
locals and temporaries.

Slot reuse uses a control-flow and liveness analysis. Two slots are only shared when their live ranges
do not overlap and their Udon storage type is identical. Programs whose extern metadata is unavailable
skip the lifetime rewrites instead of guessing. When a call can start another event of the same behaviour,
such as `SendCustomEvent`, the values that are still needed are saved while that event runs.

## Feature notes

### Structs and value semantics

A struct is stored as an `object[]` of its fields. Every operation that C# would copy does an explicit
deep copy: assignment, argument passing, returning, reading an array element, writing a struct field.
Lvalue chains skip the copy until the final write, so `stats.weapon.itemId = 42` still writes through.

### Collections

`List<T>` is a two-element heap object: `[T[] items, int count]`. `Queue<T>`, `Stack<T>` and
`HashSet<T>` use the same shape. `Dictionary<K,V>` is `[K[] keys, V[] values, int count]`.

Dictionary and set lookup use member-wise equality with a linear scan. That is intentionally simple:
it keeps primitives, strings and user structs correct without a runtime service. Hash-table speed is
traded for predictability and zero extra runtime code.

`Dictionary.Keys` and `Dictionary.Values` are stored collection values supporting `Count`,
`Contains`, `ToArray`, `CopyTo` and `foreach`.

Delegates are valid collection values. `List<Action>`, `Dictionary<string, Action>`, `Queue<Action>`,
`Stack<Action>` and `HashSet<Action>` work with method groups and lambdas directly:

```csharp
List<Action> callbacks = new List<Action>();
callbacks.Add(OnOpen);
callbacks.Add(() => count++);
callbacks[0]();

Dictionary<string, Action> map = new Dictionary<string, Action>();
map["open"] = OnOpen;
map["open"]();

Action[] array = callbacks.ToArray();
```

Delegate equality compares the invocation list (method, target and closure), so `Contains`, `Remove`,
`HashSet` membership and delegate dictionary keys behave like C#. Delegates are stored as the same
compiler invocation arrays used for delegate locals and fields; they are not inspector-serialisable, so
create and populate collections in `Start`.

### Generics

Generic methods and generic structs are monomorphised. `Box<int>` and `Box<string>` become separate
struct layouts; `Identity<int>(7)` and `Identity<string>("x")` become separate inlined bodies. There
is no runtime generic construction — every instantiation must be visible at build time.

### Recursion

A method that calls itself, directly or through others, is found by the compiler and compiled once as a labelled
block. Calls store a return address and jump; re-entry saves the caller's live slots on a growable heap stack. This
also works for generic methods, `ref` and `out` parameters, other behaviours and `[NetworkCallable]` methods. A method
with `yield` can only call itself when it returns `IEnumerator`. `[RecursiveMethod]` is optional and compiles any method once instead of at every call.

### Delegates and events

A delegate stores an invocation array of `(target, method ID, closure)` entries. `+=` and `-=` add and
remove entries. Every delegate signature has one dispatcher block that runs the targets synchronously, so a
call reaches all of them, and a delegate can call others or itself. Method groups,
capturing lambdas, multicast events and cross-behaviour targets are supported. A captured variable is
shared between the method and its lambdas, as in C#: it moves into a small heap array that both point to.

### Iterators

An iterator is compiled into the method that loops over it as a resumable block. A heap state
slot records the last `yield`; locals live on the heap. Nested loops, arguments and `yield break` are
supported.

A method with `yield` that returns `IEnumerator` gives an object with a resume address and the variables it still needs.
Coroutines are these objects, and a small scheduler goes on with them through delayed events. Only behaviours that use
coroutines contain it. See section 10 of the [technical documentation](Documentation~/index.md).

### Interfaces, inheritance and dispatch

Every BetterUdon behaviour in the project is visible to the compiler. A virtual, override, abstract or
interface call switches on the receiver's hidden type marker and inlines the matching implementation.
This keeps the call synchronous and preserves arguments, return values and private fields. Properties
and indexers use the same mechanism. `is` and `as` use the same marker table.

Your own classes work the same way: an object starts with the name of its class, and a virtual or interface call
picks the implementation by that name. An interface can be implemented by behaviours and classes at once, and its
methods can have a body. Virtual and interface methods can be generic and take `ref` and `out` parameters.

`base.Method()` is statically bound and is not dispatched.

### Cross-behaviour calls

With a reference to another BetterUdon behaviour, fields, properties, indexers and methods behave like
C#. The callee body is inlined against the receiver, so calls are synchronous. `SendCustomEvent` calls an event
by name, and `SendCustomEventDelayedSeconds` and `SendCustomEventDelayedFrames` run one later.

`Instantiate` also understands behaviour references:

```csharp
[SerializeField] private BetterUdonCubeBehaviour cubePrefab;

public void Spawn()
{
    BetterUdonCubeBehaviour clone = Instantiate(cubePrefab);
    clone.Tint(Color.red);                    // ordinary cross-behaviour call

    GameObject cloneObject = Instantiate(cubePrefab.gameObject);
    BetterUdonCubeBehaviour lookup = cloneObject.GetComponent<BetterUdonCubeBehaviour>();

    Destroy(clone.gameObject);
}
```

`Instantiate(behaviour)` clones the backing GameObject and resolves the clone's own backing
`UdonBehaviour`, so the returned reference is usable immediately. `Instantiate(gameObject)` returns the
clone GameObject. The C# component on the clone is only the edit-time view; runtime values live in the
clone's Udon heap. Multi-argument `Instantiate(original, parent/position/rotation)` is not supported yet;
instantiate first, then set the transform. `Destroy(clone)` destroys only the component, so use
`Destroy(clone.gameObject)` to remove the spawned object.

### Networking

`[BetterUdonSynced]` marks synced fields. Structs and struct arrays are flattened into hidden syncable
mirrors automatically. Interpolation modes, `[BetterUdonBehaviourSyncMode]` and
`[BetterUdonSynced(OnChange = nameof(...))]` match UdonSharp's sync model. `SendCustomNetworkEvent`
supports parameterised `[NetworkCallable]` entry points.

`OnChange` runs after all values have arrived, for each variable that received another value. A property setter still
finds the old value in the variable.

Sync mode belongs to the GameObject, not the behaviour: several BetterUdon behaviours on one object
share one sync mode.

## UdonSharp compatibility

Everything UdonSharp can express is covered:

| UdonSharp feature | BetterUdon equivalent |
| --- | --- |
| `[UdonSynced]` + interpolation | `[BetterUdonSynced]` |
| `[FieldChangeCallback]` | `[BetterUdonSynced(OnChange = nameof(...))]` |
| `[UdonBehaviourSyncMode]` | `[BetterUdonBehaviourSyncMode]` |
| `SendCustomNetworkEvent` | Same, with `[NetworkCallable]` parameters |
| `[RecursiveMethod]` | Not needed for recursion. It compiles a method once instead of at every call |
| Udon events (`OnPlayerJoined`, …) | Same event names |
| `SendCustomEvent`, delayed variants, `Get`/`SetProgramVariable` | Same |
| Inheritance between behaviours | Same, with base fields and methods inlined |

## Limits

BetterUdon is a compiler, not a new runtime. It cannot add capabilities the VM does not have.

- No `catch`: after an exception Udon never runs that behaviour again, so nothing could catch it. `throw new ...` logs the message as an error
  and ends the event. The behaviour keeps working, but a behaviour that called this one continues after the call, and
  `finally` and `using` blocks of calling methods do not run.
- No threads: `async` and `await` run on the main thread, without `Task.Run`. In coroutines, `WaitForFixedUpdate`, `WaitForEndOfFrame` and
  `CustomYieldInstruction` are not supported.
- No runtime generics or generic behaviour components.
- No `unsafe`, threads or native code.
- `record struct` needs C# 10 and list patterns need C# 11; the project compiles as C# 9, so those
  syntaxes are unavailable.
- `checked` is not supported, because Udon does not detect overflow. `^1` and `1..3` only work directly inside `[...]`.
- An `object` cannot be tested for one of your own structs or enums, or for a collection such as `List<int>`: Udon stores
  those as another type. One of your own enums in an `object` counts as a number, for `is int` and when printed.
- Static helper classes work: methods, extension methods, properties, fields and events. **Each behaviour has its
  own copy of a static variable**, because Udon programs cannot share memory. To share a value, keep it on one
  behaviour and reference that. Static
  constructors and initializers run before the first event the behaviour receives, not at the first use.
- Reading a missing dictionary key, adding a key twice, `Dequeue` and `Pop` on an empty collection log an error and end the
  event, as an exception would. Reading `list[i]` beyond `Count` is not detected and can give an old value.
- `ref` and `out` parameters are copied back when the method returns, so a method that changes the same variable in
  another way as well does not see it at once. A `ref` variable cannot be pointed at another variable later, and
  methods cannot return a `ref`.
- Records with parameters and `init` properties need a type that Unity's .NET version lacks. Add it once to your project:
  `namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }`. The `GetHashCode` that a
  record gets from C#, your own `PrintMembers` and your own copy constructors are not supported.
- `int[,]` cannot be synced, shown in the inspector or passed to Unity and .NET methods. An index that is too large for
  its row reads the next row; Udon only stops when the index is outside the whole grid.
- A struct, tuple or collection prints as in C# when the compiler knows its type. In a variable of type `object` it
  prints as `System.Object[]`.
- A LINQ query and the values of a method with `yield` can be used by `foreach`, by LINQ, as the argument of a .NET
  method, and as the value of a new variable. To store them in a field, pass them to your own method or return them from
  a longer method, add `.ToList()`. A method that only returns a query works. A method with `yield` cannot call itself
  or be virtual, unless it returns `IEnumerator`.
- `ToLookup`, comparers and the `GetEnumerator()` of a collection are not supported. `Sum` does not notice overflow, and `Zip` reads
  the second collection completely before it starts.
- A `Stack<T>`, a dictionary, and its `Keys` and `Values` cannot be stored as `IEnumerable<T>`. Use `.ToList()`.
- Calling a delegate or event that is null does nothing, where C# throws an exception.
- Finalizers of your own classes never run. A struct cannot be stored as an interface that a class
  implements too.
- Objects are created by the program: the inspector cannot show them and they cannot be synced. They can be
  passed to other behaviours, including their events and delegates.
- The callable BCL/Unity surface is the set of externs exposed by the installed SDK, plus the
  collection and language intrinsics BetterUdon implements itself.
- Generic constraint calls work on your own structs and classes, and as `IComparable<T>.CompareTo` on numbers.
- Auto-property and collection fields are heap variables with non-serialisable backings, so the inspector does not
  show them. An initializer such as `= new List<int>()` runs before the first event the behaviour receives.
- BetterUdon's compiler guard rejects programs over 20,000 heap slots or 256 generic instantiations.
  The inspector warning also includes a 50,000 instruction-word guidance budget. These are BetterUdon
  guardrails, not Udon limits.

## Documentation

- `Documentation~/index.md` — the compiler and runtime model, lowering strategies, language coverage,
  networking and limits.
- `Documentation~/aot-expansion.md` — the working checklist of what is implemented and what is blocked.

## Tests

`dotnet run --project Tests~` runs the regression tests without Unity. See
[Tests~/README.md](Tests~/README.md) for how to add one and what a green run does not prove.

## License

MIT. See `LICENSE.md`.
