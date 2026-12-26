# Changelog

## 3.1.0

This version adds coroutines and `async`, makes programs faster and fixes many bugs, most of them in networking. Some
mistakes that compiled and did nothing are compile errors now, so a script can need a small change: the error says what
to write. Recompile after the update with **Tools > BetterUdon > Compile All Programs**.

### Added

- Coroutines: `StartCoroutine`, `StopCoroutine` and `StopAllCoroutines`, on this and on other behaviours, with
  `yield return null`, `WaitForSeconds`, `WaitForSecondsRealtime`, `WaitUntil`, `WaitWhile`, your own
  `CustomYieldInstruction` classes, and other coroutines to wait for. `IEnumerator Start()` works too.
- `IEnumerator` and `IEnumerator<T>` objects from methods with `yield`: `MoveNext`, `Current` and `Dispose`, in variables,
  fields, arrays and lists. These methods can be virtual or call themselves, and can use `yield` inside `try`/`finally`.
- Methods with `yield` that return `IEnumerable<T>` can loop over themselves, and `yield` inside `try`, `finally` and `using`.
- `async` and `await` with `Task` and `Task<T>`, in methods, events, lambdas and local functions: `Task.Delay`, `Task.Yield`,
  `Task.WhenAll`, `Task.WhenAny`, `Task.FromResult`, `Task.CompletedTask` and `TaskCompletionSource<T>`.
- `checked`: arithmetic and casts that overflow end the event with an `OverflowException`.
- Your own `IComparer<T>` classes in `List.Sort`, `Array.Sort`, `OrderBy` and `ThenBy`.
- `ToLookup` and `ILookup<TKey, TElement>`.

### Changed

- Compiled programs run fewer instructions for the same work: 38% fewer over the benchmarks in `Tests~/Benchmarks`, and
  31% fewer calls of Unity and .NET functions. In a test in the Unity editor, list code that adds, removes and searches
  was 9 times faster, recursion 4 times, dictionaries and queues 3 times, and structs almost 3 times. Simple loops take
  as long as before.
- `Contains`, `IndexOf`, `Remove` and dictionary lookups with numbers, text, characters or your own enums search with one
  call of `Array.IndexOf` where the SDK has it.
- `list.IndexOf(float.NaN)` finds `NaN` when that function is used, like in C#.
- Synced strings, `VRCUrl`s and arrays that are null when they are sent, and null elements in them, become empty. VRChat
  does not send a behaviour while a synced array is null.
- Behaviours with synced variables next to `VRCObjectSync` use continuous sync, because VRChat does not build a world with
  manual sync there. Arrays, structs and `[BetterUdonBehaviourSyncMode(Manual)]` still need another object, and the editor
  says so.
- Synced structs send four more bytes. They tell whether the sender filled them in, and one update from another. Data that
  VRChat saved for player objects with synced structs in an older version may not load.
- Sending an event or a network event to a method that is missing, private or has the wrong form is a compile error, and so
  are events that Udon never runs, such as `Awake`. The list is under **Fixed**.

### Fixed

- Late joiners, and players for whom the object was still inactive, kept the starting values of synced structs and got no
  `OnChange` until something was sent again, when the values arrived before `Start` or without `OnDeserialization`.
- Synced structs became 0 for others when the program of their owner had not run yet.
- `OnChange` could run much later for a change that the player had made through another behaviour, or not run when the next
  owner set the old value again.
- Synced structs that were changed on an object that has been inactive since the world loaded did not reach the others.
- On such an object, `OnChange` of a variable with interpolation did not run for the values that a late joiner gets.
- `OnChange` waits for `Start` on an active object, also when `Start` runs some frames after the values arrived.
- A synced variable that was null in the scene, such as a `[NonSerialized]` array, stopped the whole behaviour from syncing.
- Two synced structs whose fields lead to the same hidden name, such as a field `length` in a struct array or private
  fields with the same name in a base class, stopped the compiler.
- `OnDeserialization()` without a parameter compiles, as in UdonSharp.
- Static synced variables, and arrays in structs of a synced array, are errors now. They compiled and did not sync.
- Sync settings are saved in instances of prefabs.
- Network events that VRChat refuses while the world runs are errors now: to a method that does not exist, is private,
  static or returns a value, to a built-in event such as `Interact`, to a behaviour with sync mode `None`, with null for a
  number, and with a value that cannot be sent. Before, VRChat only wrote a line to its log. The checks now also cover
  `other?.SendCustomNetworkEvent`, `NetworkCalling.SendCustomNetworkEvent`, named arguments and names chosen with `? :`.
- `other?.SendCustomNetworkEvent(...)` was compared with a method of the sender that has the same name.
- Named arguments in another order, as in `SendCustomNetworkEvent(eventName: ..., target: ...)`, stopped the behaviour. This
  was wrong for all methods of `BetterUdonBehaviour`.
- A behaviour with network events and no synced variables gets a sync mode, also when its object was set to `None`.
- Using a private or `[NonSerialized]` variable such as `List<string> items = new List<string>()` through another
  behaviour before that one had its first frame found null, or lost the value that was written. This happened in `Start`,
  with objects that were never active, and in network events for a player who is still loading.
- A built-in event that runs again inside itself, such as `OnOwnershipTransferred` that calls `SetOwner`, kept the arguments
  of the inner one.
- `udonBehaviour` of a behaviour works in code, for example for `NetworkCalling.SendCustomNetworkEvent`.
- Events with parameters, `[NetworkCallable]` methods and lambdas in generic base classes compile.
- `[NetworkCallable]` on a static or abstract method is an error instead of being ignored.
- A third argument for `SendCustomEventDelayedSeconds` and `SendCustomEventDelayedFrames` of an `UdonBehaviour` was ignored.
- `SendCustomEvent` as a delegate is an error with advice. It compiled to a program that stopped.
- `SendCustomEvent`, `SendCustomEventDelayedSeconds` and `SendCustomEventDelayedFrames` with a name that Udon cannot call
  compiled and then silently did nothing. A method that is missing, not public, static or generic, or that has parameters
  or a return value, is now an error. `SendCustomEvent(nameof(Interact))` and other built-in events now run.
- `SetProgramVariable` and `GetProgramVariable` with the name of a variable that does not exist, or a value of the wrong
  type, are now errors. A number of another type is converted, such as an `int` for a `float` variable.
- A method with `yield` that loops over itself used the parameters of the inner call inside that loop.
- Local functions with `yield` that loop over themselves, or that use `yield` inside `try`, can use the variables around them.
- A method with an `out` parameter of your own struct type could stop the program when the variable had no value yet, as in
  `Get(out var item)`.
- Calling a delegate with `params`, optional or named arguments works. A single value for `params` was passed as the array.
- An array of a derived type for `params`, such as a `string[]` for `params object[]`, was put into another array.
- A named `params` argument also took the arguments after it.
- `GetType()` of a behaviour was always `UdonBehaviour`. Its name and comparisons with `typeof` now use your class.
- When code with an error makes the compiler itself fail, the error is reported instead of only "Compiler crashed". The
  other behaviours in the file are still compiled.
- Coroutines that a trigger, `FixedUpdate` or anything else before `Update` started no longer wait forever.
- `OnChange` with the name of a coroutine is an error now. It compiled, but the coroutine never ran.
- `TrackingData`, `PlayerData.Info`, `DataToken` and the other structs of the VRChat SDK were compiled like structs of
  your own, so their values were wrong or the program stopped.
- `new GameObject[n]` and other arrays of Unity objects have their exact type, so SDK members such as
  `Renderer.sharedMaterials` and `VRCObjectPool.Pool` accept them.
- Events that Udon never runs, such as `Awake`, `OnApplicationQuit` and `OnVideoPlay`, are reported with what to use
  instead. They compiled and did nothing.
- Events with wrong arguments, and `OnOwnershipRequest` that does not return `bool`, are reported.
- `OnJointBreak` and `OnJointBreak2D` receive their argument.
- `foreach` over `PlayerData.GetKeys` works.
- `GetComponentInChildren<T>(true)` and `GetComponentInParent<T>(true)` include inactive objects.
- `GetComponents<T>`, `GetComponentsInChildren<T>` and `GetComponentsInParent<T>` compile. They and the versions for one
  component also find your own behaviours.
- `GetComponent<T>` with a base behaviour finds the behaviours that inherit from it. It returned null.
- Members of `VRCPickup`, `VRCStation` and the video players that come from their base classes, `==` between two
  `DataToken`, and `base.OnDeserialization(...)` compile.
- Scripts that call functions with `out` arguments, such as `TryGetValue` of a `DataDictionary`, are optimized too.

## 3.0.0

This version adds most of everyday C#, and many programs that compiled but gave wrong results now match C#. Some worlds
can behave differently after the update, because they relied on the old results: read **Changed** before you update.
Recompile afterwards with **Tools > BetterUdon > Compile All Programs**.

### Added

- Objects of your own classes: `new Enemy("Bob")` with constructors, initializers, methods, properties, events,
  operators, generics, `ToString`, `Equals` and `[RecursiveMethod]`. They are shared by reference and can be stored in
  variables, arrays, collections and other behaviours.
- Your own classes can inherit from each other and implement interfaces: `virtual`, `abstract`, `override`, `base`,
  `is`, `as`, casts and patterns. An interface can be implemented by classes and behaviours at the same time.
- Indexers on your own classes and structs.
- Variables of a behaviour can be initialized with any expression, such as `new List<int>()`, unless they are synced
  or shown in the inspector.
- `a?.b.c`, `a?.b?.c` and `list?.Count`, and method names as return values: `return OnHit;`.
- Static helper classes: methods, `[RecursiveMethod]`, extension methods, properties, fields and events. Static
  variables of behaviours and structs work too. Each behaviour has its own copy of a static variable.
- Tuples: literals, named elements, returns, parameters, fields, equality, collections, deconstruction and swaps.
  Structs with a `Deconstruct` method can be deconstructed too.
- Nullable values (`int?`, `Vector3?`, your own structs and enums) with lifted operators, `??`, `??=`,
  `HasValue`, `Value` and `GetValueOrDefault`.
- `case > 3`, `case 1 or 2`, `case int n when ...`, `and`/`or`/`not`, `var`, tuple and property patterns with fields,
  in `is`, `switch` statements and switch expressions alike.
- `foreach (var (key, value) in dictionary)` and other deconstruction in `foreach`, and `foreach` over a string.
- `goto`, `goto case`, `goto default`, `unchecked`, `using`, `try` / `finally`, and `throw new ...` as a statement or an
  expression. A `throw` logs the message as an error and ends the event.
- `a[^1]`, `a[1..3]`, `text[0]` and `a?[0]`.
- `List<T>`: `Sort`, `Reverse`, `Find`, `FindIndex`, `FindAll`, `Exists`, `TrueForAll`, `RemoveAll`, `ForEach`,
  `ConvertAll`, `GetRange`, `InsertRange`, `RemoveRange`, `LastIndexOf`, `AddRange` with another collection, and
  `new List<T>(items)`. The same searches, `Sort`, `Resize`, `Fill` and `Reverse` work on arrays.
- Collections inside collections, such as `Dictionary<string, List<int>>`.
- Local functions as delegates: `button.Clicked += Handle;`.
- `&`, `|` and `^` on `bool?`, and the operators of your own structs on nullable values.
- Static constructors, and static variables of generic types.
- Nested initializers: `new Outer { inner = { sizes = { [1] = 4 }, list = { 2, 3 } } }`.
- Array initializers without `new`: `int[] a = { 1, 2 };`, for locals and fields.
- Virtual and interface methods that are generic or have `ref`/`out` parameters, on classes and behaviours, and
  interface methods with a body.
- `[RecursiveMethod]` with `ref` and `out` parameters.
- `ref` variables: `ref int x = ref values[i];`, `out _`, and `ref`/`out` parameters of constructors.
- Delegates with `ref`/`out` parameters, generic methods as delegates, and assigning an `Action<Animal>` to an
  `Action<Dog>` or a `Func<Dog>` to a `Func<Animal>`.
- `Deconstruct` as an extension or virtual method, and in positional patterns: `size is (1, var height)`.
- Lambdas as return values, and the `default` literal.
- LINQ: about 60 methods of `System.Linq`, and `from ... where ... orderby ... select`. A chain compiles to one loop.
- Anonymous types: `new { item.Name, item.Price }`.
- Static .NET and Unity methods as delegates: `values.Select(Mathf.Abs)`, `names.ForEach(Debug.Log)`.
- `foreach` over `HashSet<T>`, `Queue<T>`, `Stack<T>`, `transform` and your own classes with a `GetEnumerator` that uses
  `yield`.
- Methods with `yield` on your own classes, on other behaviours, as extension methods and local functions, and inside each
  other.
- Variables, parameters and results of type `IEnumerable<T>`, `IReadOnlyList<T>`, `IList<T>`, `ICollection<T>`,
  `IDictionary<K,V>`, `IReadOnlyDictionary<K,V>` and `ISet<T>`.
- `new Bag { "a", "b" }` for your own classes with an `Add` method, and `ToString` and `Equals` on nullable values.
- Records: `record Item(string Name, int Price)` with `==`, `Equals`, `ToString`, `with`, deconstruction, generics and
  inheritance.
- Multidimensional arrays such as `int[,]`, with initializers, `GetLength`, `Length` and `foreach`.
- `KeyValuePair` as a value: in variables, fields, lists and parameters, and deconstructed.
- `string.Join` with lists, sets, dictionary keys and arrays of any type.
- Lists, dictionaries, tuples and nullable values in public variables of another behaviour can be used directly.
- `HashSet<T>`: `UnionWith`, `IntersectWith`, `ExceptWith`, `SymmetricExceptWith`, `Overlaps`, `SetEquals`, `IsSubsetOf`
  and its variants, and `RemoveWhere`. `Dictionary<K,V>`: `TryAdd`, `GetValueOrDefault`, `ContainsValue`,
  `Remove(key, out value)` and `new Dictionary<K,V>(other)`. `TryDequeue`, `TryPop`, `TryPeek`, and `CopyTo` on all of them.
- `Enum.GetValues`, `GetNames`, `GetName`, `IsDefined`, `Parse`, `TryParse`, `ToObject`, `HasFlag` and `CompareTo`.
- `==`, `switch`, `+`, `|` and casts to and from numbers for enums of Unity and .NET, such as `DayOfWeek`.
- Indexers of Unity and .NET types: `vector[0]`, `matrix[1, 2]`, `builder[3]`, `match.Groups[1]`, and `foreach` over
  `MatchCollection` and similar.
- `Math.Clamp`, `StringBuilder.AppendJoin` and `string.Concat` with a collection, sorting by `DateTime` and `TimeSpan`, and
  `%` on `long`, `uint` and `ulong`.
- Recursion without `[RecursiveMethod]`: methods, properties, operators, constructors and local functions that call
  themselves or each other, also generic ones, on other behaviours, and in events with arguments and `[NetworkCallable]`
  methods. Endless recursion logs an error and ends the event.
- Events with their own `add` and `remove`, `+` and `-` on delegates, and `new Action(Method)`.
- Indexers on behaviours, `List<T>.BinarySearch`, `lock`, `operator true`, `new A { [3] = 9 }` with your own indexer, and
  comparing, printing and naming the types of objects: `a.GetType() == typeof(Dog)`, `a.GetType().Name`.
- Errors for unsupported parts of .NET and Unity name the line and what to use instead.
- Programs that do not compile are reported in the Console by **Compile All Programs**, when play mode starts and in a
  build. Before, the error was only in the inspector and the old program stayed in use without a message.

### Changed

- Reading a key that is not in the dictionary, `Add` with a key that is already there, `Dequeue`, `Pop` and `Peek` on an
  empty collection, and `Insert` and `RemoveAt` with a wrong index now log an error and end the event, like an exception in
  C#. They used to give a default value, replace the old value or leave the list with a wrong length. Use `TryGetValue` or
  `GetValueOrDefault` where a key can be missing.
- Delegate targets are compiled once per signature instead of at every call, and programs with recursion or
  delegates are optimized like others. Both need far fewer instructions and heap slots.
- Variables captured by a lambda are shared with the method, as in C#. `Action a = () => count++;` now changes
  `count`, and every loop iteration captures its own variable. They used to be copied.
- Large behaviours compile much faster. Sharing heap slots between temporaries took most of the time, and more than twice as
  long for a program of twice the size. The generated programs are the same.
- `[RecursiveMethod]` is no longer needed for recursion. It still compiles a method once instead of at every call.
- A struct in a variable of an interface type is a compile error.
- The package asks for VRChat SDK - Worlds 3.8.1 or newer. It said 3.5, but does not compile with 3.8.0 and older.
- `[BetterUdonNoExport]` works. It was ignored: the variable was still public in the Udon program. Using such a variable
  from another behaviour is a compile error now.
- **Run Diagnostics** covers every behaviour in the project. It only looked in `Assets/BetterUdonTests`. **Setup Test
  Scene** is gone from the menu, because it was for developing BetterUdon and saved the open scene.
- `OnChange` runs only when that variable received another value, like `FieldChangeCallback` in UdonSharp. It used to run
  for every synced variable each time anything arrived. A property setter still sees the old value in the variable. Use
  `OnDeserialization` for code that has to run every time. Variables with interpolation are not compared.
- A synced `string` or array without a starting value starts empty instead of as `null`.
- Network events that VRChat would refuse are compile errors: a wrong number or type of arguments, a method that needs
  `[NetworkCallable]`, an overloaded or built-in one, and a rate that is not between 1 and 100 per second.

### Fixed

- Assigning a part of a Unity struct, such as `point.x = 5f`, could change every later `default(Vector3)` and the
  parameters of later calls. This happened with the recommended optimizer settings when the variable was a parameter that
  got a constant, or was declared without a value.
- `handler.Invoke(1)` calls the delegate or event, like `handler(1)`. Only `handler?.Invoke(1)` compiled.
- Two behaviours with the same name in different namespaces get a program each. They shared one, so one of them ran the
  other's code.
- Changing a variable with several objects selected updates the Udon variables of all of them, not only the first.
- `other.TakeOwnership()` takes the object of the other behaviour. It took the object of the behaviour that called it.
- A behaviour with a synced string, `VRCUrl`, array or struct that had not been set yet did not sync, because VRChat sends
  nothing while one of the variables is null.
- `SendCustomNetworkEvent` accepts five to eight arguments, and your own enums can be arguments.
- A `[NetworkCallable]` method keeps its parameters when it sends an event to the local player, and lambdas can use them.
- `OnChange` finds methods and properties of a base class.
- Synced variables can be private or have `[HideInInspector]`.
- A behaviour without synced variables no longer changes the sync mode of the others on its GameObject. With
  `NoVariableSync` it switched them to continuous sync, which stopped arrays and structs. A warning says when two
  behaviours on one GameObject need different modes.
- A base behaviour that reads or writes one of its own `virtual` properties reaches the override. It used its own version,
  and an `abstract` property did not compile.
- An override with only a getter or only a setter keeps the other one of the base type. Writes through a base variable were
  lost.
- `base[i]` in an indexer of your own class is the indexer of the base class. The program did not stop.
- A behaviour can have a private variable, auto property or overridden auto property with the same name as one in its base
  behaviour.
- `(Item)value` copies a struct of your own out of an `object`. Changing the result changed the object too.
- `this = value` in a struct method changes the struct when it is an array element, a part of another struct or object, or a
  variable of another behaviour. The change was lost.
- A struct method that changes its struct works on a copy for `readonly` fields, properties and `in` parameters, as in C#.
  `Position.Move()` changed the property itself. A getter or indexer that changes its struct does so for variables.
- `enemy.LastHit.damage` compiles when `LastHit` is a property of another behaviour with only a getter.
- `[NonSerialized] public` and `public readonly` variables start with the value from the code and are not shown in the
  inspector. Any initializer works for them.
- Generic methods of your own generic classes, such as `box.Map(x => x.Name)` on a `Box<T>`, return their value. Their type
  parameters were unknown, so a delegate in them was never called and the result was empty.
- `unit.stats.hp -= unit.Hit()` changes the current struct when `Hit` puts another one in `unit.stats`. The change was
  lost.
- `~value` compiles, so `mask &= ~flag` works. Udon has no such operator.
- `Sort`, `OrderBy` and `CompareTo` on `char` compile. Udon has no `<` and `>` for characters.
- `value is > 5` and `long and > 5` on an `object` compile and look at the type of the value first.
- Named arguments inside a nested lambda compile: `y => Area(height: y)`.
- `default(Stats?)?.hp` compiles.
- `list.Add(value)` and other members of generic .NET types inside a generic method. They stopped the program.
- `new T()` runs the constructor and starting values of your own class.
- `Equals` of your own structs is used by collections, `Contains`, `IndexOf` and `object.Equals`. They compared every field.
- `onDone += callback` with a variable adds all its handlers, and `-=` removes the last match, as in C#.
- A wrong cast of an object of your own classes logs an error and ends the event, instead of going on with the wrong type.
- Methods that change a Unity struct, such as `v.Set(1, 2, 3)`, `v.Normalize()`, `v.Scale(s)`, `bounds.Encapsulate(p)`
  and `plane.Flip()`, change it. In VRChat they had no effect. `Matrix4x4.SetRow` and `SetColumn` are reported as errors.
- Arrays of a behaviour compile before Unity has loaded its script.
- `is`, `as` and patterns on a value of type `object` or `Component` look at the value. `o is int` was always false.
- `Stack<T>.ToArray` returns the values from the top down.
- Calculating with `(int)day`, where `day` is an enum of Unity or .NET, stopped the behaviour in VRChat.
- `&=` and `|=` on enums that are stored as a `byte` or `short` compile.
- A `yield` inside a `foreach` over another iterator crashed the compiler.
- Tuples, structs and collections print as in C#. They used to print `System.Object[]`.
- `Clone`, `CopyTo`, `Array.Copy` and `Array.Clear` copy and clear the structs in an array. The copies used to share
  their structs with the original.
- Your own enums print their names instead of numbers, `[Flags]` included.
- `foreach (float x in ints)` converts the elements.
- Events of a base behaviour, such as `Start` or a method called by name, run on the behaviours that inherit them.
- Delegates and events work between behaviours: `other.Rang += Hear`, a delegate passed as an argument, and a public
  delegate variable. The handler runs in the behaviour that created it.
- `SendCustomEventDelayedSeconds` and `SendCustomEventDelayedFrames` compile. They named a function Udon does not have.
- A `[RecursiveMethod]` with struct variables no longer halts after another event used the same heap slots.
- `List<string>`, `HashSet<string>` and `Dictionary<string, V>` find text that was built at runtime. They compared
  references, so `counts["a" + number]` was not found and could be added twice. The same goes for `List<object>`.
- `points[i].y = 5` and `points[i].Normalize()` change the array element. They changed a copy. The same goes for a
  `Vector3` inside a struct.
- An auto property of a behaviour can be read and written through an interface. Writes were lost.
- An unsupported delegate target is reported as such. It could crash the compiler.
- A struct method that calls another method of the struct keeps its changes.
- `a?.b.Method()` calls the method on `b` instead of `a`.
- `other.Method` as a delegate targets `other` when it has the same type as this behaviour.
- In editor play mode, Unity events run only in the Udon program and no longer also on the C# component, so
  `Start` and `Update` run once, as in a built world (#5).
- Delegate calls reach targets that are assigned further down in the program. They used to be skipped silently.
- A delegate can call another one with the same signature, or itself. Lambdas work inside generic methods.
- Locals keep their value when a method starts another event of its behaviour, for example with
  `SendCustomEvent`. With slot reuse on, that event could overwrite them.
- A `[RecursiveMethod]` can pass its own parameters in another order, as in `Swap(n - 1, b, a)`.
- Auto properties of a behaviour start with their initializer: `public int Lives { get; set; } = 3;` was 0.
- Casting a `float` or `double` to an integer type truncates toward zero like C#; `(int)2.7f` was 3.
- `++` and `--` on `uint`, `byte`, `sbyte`, `short`, `ushort` and `char` use correctly typed operands.
- Collection initializers on `List<T>`, `HashSet<T>` and `Dictionary<K,V>` add their elements instead of
  silently producing an empty collection.
- `Next() is Foo f` calls `Next()` once instead of twice.
- `switch` compares in the type of its value: `case 1` no longer matches `1.5f`.
- `text is string` is false for null.
- Auto properties used inside their own struct without `this.` compile to the struct's field.
- `||` evaluates its right side when the left side is false. It used to jump over it unconditionally, so
  guards such as `if (cell < 0 || occupancy[cell] != 0) return;` ignored the second condition (#3).
- Inside a method inlined from another behaviour, members of other objects are read from those objects:
  `transform.GetChild(i).gameObject` is the child's GameObject, not the receiver's (#4). Reading an auto
  property of another instance of the same class also no longer returns this behaviour's own value.
- Expression-bodied properties (`public int X => x;`) compile, both on the behaviour itself and across
  behaviours (#1).
- `List<T>` arguments to Unity setters such as `Mesh.SetVertices`, `SetTriangles` and `SetUVs` are passed to
  the matching array overload. Methods without one, such as `Mesh.GetVertices(List<Vector3>)`, report a clear
  error (#6).
- Operands, arguments, receivers and indices are evaluated left to right and keep their value when a later
  operand changes the variable, as in `i + Next()`, `values[i] = Next()` and `Foo(i, i++)`.
- The value of an assignment is the assigned value; a property's getter no longer runs for `P = value`.
- `foreach` over an array or `List<T>` keeps its collection when the body reassigns the variable.
- Narrowing casts and `++`/`--` wrap like C# where they used to stop the program with an overflow, and casts
  involving `char`, `decimal` and enums with another underlying type produce a value of the right type.
- Compound assignment on types narrower than `int` computes as `int`.
- Fields such as `public float speed = 5` start with a value of the declared type.
- Operators and conversions declared on structs run; they had no effect before. Implicit extern conversions
  (`Vector3` to `Vector2`, `if (someObject)`) are applied.
- Struct constructors honour `: this(...)`, named arguments, default values and `params`, and initializers can
  set auto properties. A struct field initializer that cannot be evaluated while compiling is now an error
  instead of a wrong value.
- `new Vector3 { x = 1 }` applies its initializer.
- Interpolated strings apply alignment and format (`{value:F2}`) and unescape `{{` and `}}`.
- `a?.b` is reset when `a` is null, and `other?.Method(...)` always targets `other`.
- `out` and `ref` arguments of Unity and .NET calls are written back to array elements and properties.
- Operators with two different operand types, such as `Vector3 * float`, compile.
- Arrays of behaviours (`public MyBehaviour[] others`) use a type that Udon has.

## 2.3.0

### Added

- Delegate values in collections. `List<T>`, `Dictionary<K,V>`, `Queue<T>`, `Stack<T>`, `HashSet<T>` and
  arrays now accept delegate element types. Method groups and lambdas can be passed directly to
  `Add`, `Insert`, indexer assignment, `Enqueue`, `Push`, `HashSet.Add`, `Dictionary.Add` and
  `TryGetValue`.
- Delegate indexer reads and invocations work through collections: `callbacks[0]()`,
  `map["open"]()`, `foreach (var pair in map) pair.Value()` and `Queue<Action>.Dequeue()()`.
- `+=` and `-=` work on delegate collection elements and dictionary entries.
- Delegate equality compares the invocation list (method ID, target and closure reference), so
  `Contains`, `Remove`, `IndexOf`, `HashSet` membership and delegate dictionary keys match C#.
- Delegate arrays use `SystemObjectArray`/`SystemObject`, so `Action[]`, `ToArray`, `AddRange` and
  collection growth work correctly.
- Delegate fields and delegate arrays are excluded from inspector public variables; they are runtime
  callable state, not serialisable Udon values.

### Fixed

- Delegate invocations on properties, fields and dictionary `KeyValuePair.Value` now use the delegate
  expression itself rather than its receiver.
- Delegate initializers from method invocations (`Action a = GetAction();`) no longer mistake the
  invoked method for a method group.
- Delegate assignment and `+=`/`-=` on list, dictionary and array elements now write back through the
  lvalue instead of a temporary read.

## 2.2.0

### Added

- `Instantiate` support for BetterUdon behaviour references. `Instantiate(aCube)` clones the backing
  GameObject and returns the clone's own backing `UdonBehaviour`, typed as the behaviour, so methods and
  fields can be used immediately. `Instantiate(gameObject)` returns the clone GameObject.
- `GetComponent<T>()` on the cloned object continues to resolve the backing behaviour through the
  type-marker lookup, and `Destroy(clone.gameObject)` removes the spawned object.
- The cross-behaviour documentation explains cloning, the edit-time C# component versus the runtime Udon
  heap, and the currently unsupported `Instantiate` overloads with parent/position/rotation.

## 2.1.0

### Added

- Compiler output optimization with four independent toggles in the behaviour inspector's **Program**
  box: remove redundant instructions, remove unreachable code, propagate copies and reuse heap slots.
  The inspector recompiles immediately when a toggle changes, so the complexity bar shows the effect.
  The recommended set is enabled by default; an explicit **None** is preserved.
- Slot reuse performs control-flow and liveness analysis and only shares same-typed compiler
  temporaries whose live ranges do not overlap. Exported, synced, constant and event-argument slots are
  never shared. Copy propagation is limited to values that cannot change during the invocation.
- The optimizer reconstructs Udon's evaluation stack, including values carried across extern calls and
  `ref`/`out` operands, by reading each extern's input/output arity from the SDK node registry.

### Fixed

- Programs whose extern metadata is unavailable, or that carry values across a recursive jump, skip the
  lifetime and copy passes instead of producing an unsafe program.

## 2.0.0

### Added

- Mutual recursion between `[RecursiveMethod]` methods. A call now saves the caller's frame regardless
  of whether the target is the same block, so cycles such as `A → B → A` unwind correctly. Parameter
  and return slots are allocated before any block is emitted, so a forward call to a recursive method
  whose block has not been compiled yet still resolves.
- Monomorphised generic methods and generic structs. Type arguments are substituted through inlined
  bodies, slots, arrays, defaults, `typeof`, constructors and nested generic calls; `Box<int>` and
  `Box<string>` get independent layouts. Numeric `IComparable<T>.CompareTo` constraints lower to
  direct comparisons.
- Closed-world dispatch for `virtual`, `override`, `abstract` and interface method calls. Receiver
  type markers select a branch that inlines the concrete implementation, keeping calls synchronous.
  Virtual and interface properties/indexers use the same dispatch for getters and setters. `is`/`as`
  against known behaviour types use the marker table.
- Switch expressions with constant, relational, `when` and discard patterns, plus type, declaration
  and property patterns in `is` expressions.
- User structs implementing `IComparable<T>` can be used with generic `CompareTo` constraints; the
  implementation is inlined.
- `Queue<T>`, `Stack<T>`, `HashSet<T>` and `Dictionary<K,V>` intrinsics, including growth, struct
  elements/values, string keys, `TryGetValue`, `KeyValuePair` foreach, stored `Keys`/`Values`
  collections and `TrimExcess`. `List<T>.Capacity` is settable.
- Generic/code-size guard: programs over 20,000 heap slots or 256 generic instantiations fail with a
  clear diagnostic instead of silently producing an oversized program. The component inspector shows
  a green-to-red complexity bar for the same budgets plus instruction words.
- Synchronous iterator lowering: `foreach` over a local iterator method compiles `yield return` /
  `yield break` into a resumable state machine with nested loops, arguments, locals and struct elements.
- An `Action`, `Action<T>` and `Func<..., TResult>` delegate subset: method groups and lambdas on
  this or another behaviour store method IDs and invoke synchronously through the generated switch.
  Multicast `+=`/`-=`, multi-subscriber events, capturing closures and cross-behaviour targets are
  supported.
- Virtual and interface indexers use the same closed-world type-marker dispatch as methods and
  properties.
- Dictionary `KeyValuePair` foreach and `Keys`/`Values` foreach.

### Fixed

- Implicit numeric conversions are applied to extern constructor arguments. `new Vector3(0, 0, 0)` and
  similar Unity struct constructors now convert integer arguments to `float` instead of passing boxed
  integers to a `SystemSingle` extern.
- Parenthesized, expression-bodied and simple lambdas are accepted as delegate arguments to user
  constructors and methods, in addition to assignments and local initializers.
- Private `[SerializeField]` fields are exported as Udon public variables, so inspector-assigned
  references and values work without changing the C# field to `public`.
- Delegate `==` / `!=` compares heap references, so `if (callback != null)` and `action == null` work.
- `-=` removes a delegate subscriber only when both the method ID and target behaviour match.
- Lambdas are accepted in object and array initializers, not only constructor and method arguments.

## 1.6.1

Bug sweep across the language, struct, recursion and cross-behaviour paths.

### Fixed

- `foreach` over an **array** emitted an invalid `op_LessThan` extern (it used the element type and an
  int result), so any array `foreach` failed to compile. It now compares the index.
- Calls to **base-behaviour methods** (`BaseMethod()`, `base.BaseMethod()`) were rejected as
  cross-behaviour calls. They are inlined like the behaviour's own methods.
- A **recursive method returning a struct** crashed the VM: pushing a frame cloned the return slot
  before any invocation had assigned it (a null `object[]`). Return slots are now initialised to their
  default value, and frame pushes skip cloning when the slot is still null.
- Recursive frame-stack growth doubled the *old* capacity, which could remain smaller than the frame;
  it now grows past the size the frame needs.
- Two proxies of the **same behaviour type on one GameObject** shared a single backing
  `UdonBehaviour`. Backings are now claimed per proxy, and a behaviour without a program asset no
  longer gets an extra `UdonBehaviour` on every setup pass.
- `[NetworkCallable]` parameter variables are now named per method
  (`Method_parameter__param`), so two network methods can reuse a parameter name with different types.

### Verified during the sweep (no change needed)

Struct copy semantics through locals, arrays, lists, params and recursion; `ref`/`out` structs;
`List.Contains`/`IndexOf`/`Remove` with struct elements; ternary, string `switch`, `nameof`, compound
assignment, multi-declarator `for`, `out var`, casts, `Mathf.Clamp`, `string.IsNullOrEmpty`.

## 1.6.0

### Added

- `[RecursiveMethod]`: the method is compiled once as a labelled block. A call pushes its return
  address on Udon's evaluation stack, jumps to the block, and the block returns with `JUMP_INDIRECT`.
  Re-entering the block saves the caller's live slots on a growable heap stack and restores them
  afterwards, so direct recursion (and deep recursion) works with the usual semantics.
- Several BetterUdon behaviours can live on one GameObject. Each proxy gets its own backing
  `UdonBehaviour`, and a typed `GetComponent<T>()` scans the components and returns the one whose
  hidden type marker matches, or null.
- `[NetworkCallable]` network events with parameters: up to eight arguments, validated like
  UdonSharp's (public, non-static, void, no `ref`/`out`/`params`/defaults, no overloads), with the
  entry point's parameter symbols and the client metadata kept in sync.

### Fixed

- Event and network parameters were bound to mangled heap names, so arguments delivered by the VM
  (`onPlayerJoinedPlayer`, `amount__param`, ...) never reached the method. Parameter symbols now use
  the exact names the VM writes.
- Existing scenes keep working: a proxy now looks up the backing with its own program asset instead of
  taking the first `UdonBehaviour` on the object.

## 1.5.0

Closes the remaining UdonSharp API gaps (recursion and multiple behaviours per GameObject are still
open, see below).

### Added

- `SendCustomNetworkEvent(NetworkEventTarget, string)`, on this behaviour or another one, compiled to
  Udon's network event extern. Works on any sync mode except `None`.
- `[BetterUdonBehaviourSyncMode]` with `Any`, `None`, `NoVariableSync`, `Continuous` and `Manual`,
  including the validation UdonSharp performs (no variables on `None`/`NoVariableSync`, no arrays in
  continuous, no interpolation in manual, no structs in continuous).
- `[BetterUdonSynced(OnChange = nameof(Handler))]`: a method or property setter runs after synced
  values arrive (UdonSharp's `FieldChangeCallback`). The callback runs after struct mirrors are
  unpacked and before the user's `OnDeserialization`.
- `nameof(...)` is now a compile-time string everywhere, not only in attributes.

### Fixed

- Heap initial values are declared with the type their symbol already has. Udon's serialiser loses the
  symbol table for some mismatched combinations (array types, boxed enums next to strings), which
  previously made a program with a `SendCustomNetworkEvent` constant unreadable.

## 1.4.0

### Added

- Cross-behaviour method calls with arguments and return values: `int hits = other.GetHits()` and
  `other.Add(3)` work synchronously. The method body is inlined into the caller with the receiver
  bound as `this`, so its field accesses become `GetProgramVariable`/`SetProgramVariable` on the
  receiver. Nested calls and private fields work; the body runs immediately.
- Cross-behaviour properties: auto properties read and write their backing variable, properties with
  accessor bodies are inlined like methods.
- Inside an inlined body, `transform`, `gameObject`, `enabled`, `SendCustomEvent`,
  `GetProgramVariable` and `SetProgramVariable` all act on the receiver rather than the caller.

### Changed

- Cross-behaviour calls are no longer raised as events (the 1.3.0 behaviour). They execute
  synchronously; use `SendCustomEvent` explicitly when you want an asynchronous notification.

## 1.3.0

### Added

- Calling a public, parameterless `void` method on another BetterUdon behaviour (`lever.Pull()`)
  compiles to `SendCustomEvent` on that behaviour. It is asynchronous, because Udon has no call stack:
  the method runs on the other behaviour after the caller yields.
- Cross-behaviour call errors now explain the alternative instead of a generic message: methods that
  take arguments or return a value say to pass data through public fields.

## 1.2.0

### Added

- Cross-behaviour field access. `other.value` on another BetterUdon behaviour reads and writes its
  public variables through Udon's `GetProgramVariable`/`SetProgramVariable`, so no manual
  `GetProgramVariable("value")` calls are needed. Structs are copied on read and write, keeping value
  semantics. Fields must be public variables; anything else is a compile error naming the field.
- `GameObject.GetComponent<T>()` for a BetterUdon behaviour resolves the backing `UdonBehaviour` and
  verifies it against a hidden type marker, so the wrong behaviour yields `null` instead of the wrong
  heap. `GetComponentInChildren`/`InParent` for behaviour types are rejected with guidance.
- Public fields typed as a BetterUdon behaviour are stored as the backing `UdonBehaviour`, which is
  what survives in a built world (the C# component is removed).

### Fixed

- `GetComponent<T>` / `GetComponentInChildren<T>` error paths returned no value, which crashed the
  compiler with a `NullReferenceException` instead of reporting the diagnostic.
- Assigning a field through another instance of the same behaviour wrote to `this`, because the
  lvalue path ignored the receiver.
- A struct field's heap default was declared as an array type, which made Udon's serialiser lose the
  symbol table when the stored program was read back. Object slots keep their symbol type now.

## 1.1.0

### Added

- Network synced variables. `[BetterUdonSynced]` marks a public field; the compiler emits Udon's
  `.sync` metadata, stores the field with its precise Udon type so the serialiser can encode it, and
  switches the backing `UdonBehaviour` to manual sync. `[BetterUdonSynced(BetterUdonSyncMode.Linear)]`
  and `Smooth` select continuous sync with interpolation.
- Synced user structs and struct arrays. The compiler flattens each struct into hidden `__sync_*`
  variables (one per leaf field, one array per leaf plus a length for struct arrays), packs them in a
  generated `_onPreSerialization` and unpacks them at the start of `_onDeserialization`. No mirror
  fields and no serialisation callbacks are needed in user code: the entry points are generated when
  absent, and user overrides are wrapped around the generated packing. Nested structs, `Vector3`,
  `bool`, and changing array lengths work.
- `RequestSerialization()`, `OnPreSerialization()`, `OnDeserialization(DeserializationResult)` and
  `OnPostSerialization(SerializationResult)` on `BetterUdonBehaviour`; the event overrides become
  entry points like `Start` and `Update`.
- `TakeOwnership()` is now callable from compiled code (it was only usable from editor code before).

### Changed

- Inspector layout, so the generated artifacts no longer blend into the script's own fields. On a
  behaviour the order is now: the fields the script exposes, a boxed **BetterUdon** section (source,
  Recompile, Copy Assembly, Program Asset, compile errors), then a separate **Program** box containing
  collapsed **Assembly** and **Disassembly** foldouts. The program asset inspector follows the same
  rhythm: BetterUdon tools, then Public Variables, then the Program box.
- Assembly and disassembly are read-only monospaced blocks inside their own box instead of editable
  text areas mixed in with the public variables.

### Validated at compile time

- A synced field must be an exported public variable, so `List<T>`, auto properties and hidden fields
  are rejected.
- The field type must satisfy `UdonNetworkTypes.CanSync`, and interpolation must be supported by the
  type (`CanSyncLinear` / `CanSyncSmooth`).
- Continuous sync cannot carry arrays, so a synced array on a behaviour that needs interpolation is
  an error.
- A synced struct's leaves must be syncable scalars. A leaf of type `object`, `List<T>`, an array or
  a Unity object reference is rejected with the field path (`'MyStruct.field' has type ...`).
- Synced structs are manual only: requesting interpolation on the same behaviour is an error.

## 1.0.1

Fixes found by building the two sample games. Several of these corrupted the stored program instead of
failing loudly, which surfaced as `SerializationException: Member 'Type' was not found` and
`NullReferenceException` inside `UdonSymbolTable` when the scene loaded.

### Fixed

- `typeof(T)` heap constants and `GetComponent<T>()` now work. The constant was written with the
  runtime type of a `System.Type` instance, which the Odin serializer cannot write; it is declared as
  `System.Type` instead.
- Heap default values never contain `UnityEngine.Object` references (including arrays of them). Those
  belong to the behaviour's public variable table; baking them into the program made the stored
  program unreadable.
- Field initialisers that construct an extern struct (`new Color(...)`, `new Vector3(...)`) are now
  evaluated for real. They used to silently become the struct's default value (a transparent black
  `Color`, for example).
- The type of an object creation expression is taken from the creation itself, because the type
  reference node can be unresolved in the compilation that the field initialiser is evaluated with.
- Every compiled program is serialised and deserialised once before it is stored, so a value the
  serializer cannot round-trip becomes a compile error on the asset instead of a runtime failure.

### Added

- User defined enums: fields, parameters, returns, locals, `switch`, comparisons, casts, `[Flags]`
  and bitwise operators. They are lowered to their underlying integer, so they round-trip through
  the inspector too. Extern enums (`KeyCode`, `Space`, ...) keep their real type because the SDK
  wrappers cast to them; Udon exposes no operators for those, so compare them as `(int)`.

## 1.0.0

First release.

### Compiler

- Roslyn front end over the project's own C# sources (semantic model, real overload resolution).
- Emits Udon assembly (`.data_start` / `.code_start`) assembled by VRChat's `UAssembly` assembler.
- Every emitted extern signature is validated against Udon's node definition table at compile time.
- Heap size computed from the symbol and extern counts instead of Udon's 512 slot default.

### Language features

- User defined `struct`s with real value semantics: copy on assign / pass / return / field read,
  in place writes through lvalues, struct constructors, struct methods that mutate `this`,
  nested structs, arrays of structs and `Equals` (member-wise).
- `List<T>`: `Count`, `Capacity`, indexer, `Add`, `AddRange`, `Insert`, `RemoveAt`, `Remove`,
  `Clear`, `Contains`, `IndexOf`, `ToArray` and `foreach`.
- `ref` / `out` / `in` parameters, `out var`, named arguments, optional arguments, `params`.
- Local functions with captures.
- Auto properties, and properties with explicit `get` / `set` bodies or expression bodies.
- `?.` null-conditional member access and calls, `??=`, `is null` / `is not null`.
- `switch` with `when` guards, `for` / `while` / `do` / `foreach`, `break` / `continue`.
- `typeof(T)` and `GetComponent<T>()` / `GetComponentInChildren<T>()` / `GetComponentInParent<T>()`.
- Cross-behaviour `SendCustomEvent` and `Get`/`SetProgramVariable` with the real receiver.
- String interpolation and concatenation, numeric conversions, unary operators.

### Tooling

- `BetterUdonProgramAsset` owns compilation and serialisation, and draws the generated assembly.
- `Tools > BetterUdon > Compile All Programs` and `Run Diagnostics` (full compiler report).
- Compiles before play mode and before world builds; strips proxy components from built scenes.
