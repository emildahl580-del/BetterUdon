# BetterUdon regression tests

Runs the real code generator without Unity and checks that compiled programs do what the same C# does.

```
dotnet run --project Tests~
```

This needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), and nuget.org the first time.
The exit code is 0 when everything behaves as recorded, 1 when a test fails and 2 when the tests cannot run.

```
dotnet run --project Tests~ -- Structs           only tests with "Structs" in their name
dotnet run --project Tests~ -- --list            names, and which are known bugs
dotnet run --project Tests~ -- --asm LogicalOr   also print the generated assembly
```

The compiler uses a few .NET functions only when the SDK has them. `--no-native` tests the code for SDKs that do not.

## Benchmarks

```
dotnet run --project Tests~ -- --benchmark                      all benchmarks
dotnet run --project Tests~ -- --benchmark --profile Battle     also how often each instruction ran
```

This counts the instructions and extern calls that the programs in `Benchmarks/` execute, and checks their results
against C#. The counts are the same on every machine, so run it before and after a change to the compiler. They are not
times: in the real VM an extern costs more than a push or a copy, and one extern can do the work of a long loop.
Every `public void Bench...()` in `Benchmarks/` is one benchmark.

## Adding a test

Put a behaviour in a new or existing file under `Cases/`. Every `public void Test...()` is one test:

```csharp
public class Rounding : BetterUdonBehaviour
{
    public void TestCastTruncates()
    {
        float value = 2.7f;
        Debug.Log((int)value);
    }
}
```

The test runs as ordinary C# and as a Udon program, on fresh objects each time, and everything logged has to be
the same. There is no expected value to write down. The Udon side runs with each optimizer setting: none, each of
the four alone, and all four.

- Class names must be unique across `Cases/`. Files are compiled as separate projects, so a case can only use types
  from its own file.
- Use variables, not literals. C# folds `(int)2.7f` before BetterUdon sees it.
- One unsupported construct stops its whole class from compiling, so give known bugs a class of their own.
- `OnEnable` and then `Start` run first if they exist.
- Public and `[SerializeField]` fields of a behaviour type, `GameObject` or `Transform` are filled in with new
  objects, each with three children. Use `[Use(typeof(Circle))]` to pick the type for a field of a base type, and
  `[Use(typeof(A), typeof(B))]` to fill an array.
- `[ExpectCompileError("text")]` on a class says that BetterUdon has to reject it with that message.
- `[KnownBug("#3", "text in the failure")]` on a method or class records a bug that is not fixed yet. **The suite
  goes red when such a test starts to pass**, or fails for another reason, so delete the marker in the change that
  fixes the bug.

Anything that is not "run this and compare", such as sync between two players, goes in `HostTests/` as a
`[HostTest]` method.

## How it works

`Tests~` compiles the code generator, the optimizer and the front end straight from `Editor/`, and the runtime
package from `Runtime/`. Unity ignores folders that end in `~`, so none of this reaches a project that installs the
package. The rest is stand-ins:

| Part | Replaces |
| --- | --- |
| `StandIns/` | The Unity and VRChat types that scripts use |
| `StandInsSdk/` | Types of VRCSDK3.dll and VRCSDKBase.dll, in an assembly with the name of the real one |
| `Harness/ExternRegistry.cs` | The SDK's list of functions that Udon can call |
| `Harness/UdonProgram.cs` | VRChat's assembler |
| `Harness/UdonVm.cs` | The Udon VM |
| `Harness/World.cs` | A scene with the references filled in |
| `Harness/Network.cs` | Several players in one instance |

If a test needs a Unity or VRChat member that is missing, add it to `StandIns/`. A new type also goes in the list at
the top of `ExternRegistry.cs`.

## What a green run does not prove

A run of this suite uses no real SDK or client. Its cases were run once by hand in the Udon VM of SDK 3.10.6. A green run says that the compiler's output means
the same as the C#, as long as Udon works the way the stand-ins do.

- **Which functions Udon exposes.** Names are built by reflection over a short list of types, not read from the SDK.
  A program can pass here and be rejected in Unity for an extern that VRChat does not expose, or the reverse. Arithmetic
  operators on small numbers and arrays of enums are left out, as in SDK 3.10.6.
- **How the VM behaves.** It follows `Documentation~/index.md`. Struct methods that change their receiver have no
  effect, as measured in SDK 3.10.6. It is stricter where being strict finds bugs: it stops
  when an initial value has the wrong type, where the package in Unity catches the error and logs a warning, and it
  reports values left on the stack.
- **Unity itself.** Only a few members exist, and their results come from the stand-ins. There are no physics,
  rendering or prefabs. Frames only exist for coroutines and async methods and always take 1/64 s. `Destroy`, the delayed events of a
  case and `RequestSerialization` are only logged. `Instantiate` is missing.
- **The network.** `Harness/Network.cs` runs a behaviour for several players: ownership, serialization, events, late joiners
  and player events, with the rules of `UdonBehaviour.cs` and ClientSim in SDK 3.10.6 and of VRChat's documentation. What
  only the client knows is assumed, such as the order in which things arrive. `RandomGames` plays random games with players
  who join, leave and take the object from each other while messages are delayed. For a longer search, set `GAMES` and
  `SEED`: `GAMES=1000 SEED=5000 dotnet run --project Tests~ -- RandomGames`. There is no interpolation, size limit or
  rate limit. `Join(name, start: false)` stops before the player's first frame, when only network events run.
- **The editor side.** Program assets, the inspector, saving programs with Udon's serializer, and play mode, where the
  C# component and the Udon program can both run (#5), are not covered. Neither is `GetComponent` on a prefab (#2).
- **Versions.** Tests run on .NET 8 with Roslyn 3.11, Unity on its own runtime with the Roslyn that is installed there.
  Text formatting of numbers and overload choice can differ. Benchmarks count instructions, not time.

So a change that touches externs, sync or initial values still needs a try in Unity with ClientSim.
