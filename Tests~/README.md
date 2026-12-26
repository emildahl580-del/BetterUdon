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
- `Start` runs first if there is one.
- Public and `[SerializeField]` fields of a behaviour type, `GameObject` or `Transform` are filled in with new
  objects, each with three children. Use `[Use(typeof(Circle))]` to pick the type for a field of a base type, and
  `[Use(typeof(A), typeof(B))]` to fill an array.
- `[ExpectCompileError("text")]` on a class says that BetterUdon has to reject it with that message.
- `[KnownBug("#3", "text in the failure")]` on a method or class records a bug that is not fixed yet. **The suite
  goes red when such a test starts to pass**, or fails for another reason, so delete the marker in the change that
  fixes the bug.

Anything that is not "run this and compare", such as sync between two players, goes in `HostTests/` as a
`[HostTest]` method.
