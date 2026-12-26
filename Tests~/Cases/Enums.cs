using System;
using System.Linq;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public enum EnumRank { Low = 1, High = 10, Middle = 5, Top = 10, None = -1 }

[Flags]
public enum EnumParts : byte { None, Head = 1, Body = 2, Legs = 4, Upper = Head | Body }

public class EnumMethods : BetterUdonBehaviour
{
    public void TestValues()
    {
        foreach (EnumRank rank in Enum.GetValues(typeof(EnumRank)))
            Debug.Log((int)rank);
        EnumParts[] parts = (EnumParts[])Enum.GetValues(typeof(EnumParts));
        Debug.Log(parts.Length + " " + parts[2] + " " + Enum.GetValues(typeof(EnumParts)).Length);
        Debug.Log(string.Join(",", Enum.GetValues(typeof(EnumParts)).Cast<EnumParts>().Where(p => p != EnumParts.None)));
        Array values = Enum.GetValues(typeof(EnumRank));
        Debug.Log((EnumRank)values.GetValue(1) + " " + values.Length);
        foreach (EnumParts part in Enum.GetValues(typeof(EnumParts)))
            Debug.Log(part);
    }

    public void TestNames()
    {
        Debug.Log(string.Join(",", Enum.GetNames(typeof(EnumParts))));
        foreach (string name in Enum.GetNames(typeof(EnumRank)).Where(n => n != "Top" && n != "High"))
            Debug.Log(name);
        Debug.Log(Enum.GetName(typeof(EnumRank), EnumRank.Middle) + Enum.GetName(typeof(EnumRank), 1) + (Enum.GetName(typeof(EnumRank), 77) == null));
    }

    public void TestIsDefined()
    {
        EnumRank unknown = (EnumRank)3;
        Debug.Log(Enum.IsDefined(typeof(EnumRank), 5) + " " + Enum.IsDefined(typeof(EnumRank), unknown) + " " +
                  Enum.IsDefined(typeof(EnumRank), "Low") + " " + Enum.IsDefined(typeof(EnumRank), "low"));
    }

    public void TestParse()
    {
        Debug.Log((EnumRank)Enum.Parse(typeof(EnumRank), "High") == EnumRank.Top);
        Debug.Log((EnumParts)Enum.Parse(typeof(EnumParts), "LEGS", true));
        Debug.Log(Enum.TryParse("Middle", out EnumRank rank) + " " + rank);
        Debug.Log(Enum.TryParse("middle", out rank) + " " + (int)rank + " " + Enum.TryParse("middle", true, out rank) + rank);
        Debug.Log(Enum.TryParse(" 5 ", out rank) + " " + rank + " " + Enum.TryParse("nothing", out EnumParts part) + part);
        Debug.Log(Enum.Parse<EnumRank>("Low"));
    }

    public void TestParseUnknown() => Debug.Log(Enum.Parse(typeof(EnumRank), "Best"));

    public void TestInstanceMethods()
    {
        EnumParts parts = EnumParts.Upper | EnumParts.Legs;
        Debug.Log(parts.HasFlag(EnumParts.Head) + " " + EnumParts.Body.HasFlag(parts) + " " + parts.HasFlag(EnumParts.None));
        Debug.Log(EnumRank.Low.CompareTo(EnumRank.High) + " " + EnumRank.Low.Equals(EnumRank.Low) + " " + EnumRank.Low.Equals(1));
        Debug.Log((EnumRank)Enum.ToObject(typeof(EnumRank), 5));
        parts &= ~EnumParts.Body;
        Debug.Log(parts + " " + ((parts & EnumParts.Legs) != 0));
    }

    public void TestUnityEnum()
    {
        Debug.Log(Enum.GetNames(typeof(StringComparison)).Length + " " + Enum.IsDefined(typeof(DayOfWeek), 6));
        foreach (DayOfWeek day in Enum.GetValues(typeof(DayOfWeek)))
            Debug.Log((int)day);
    }

    private static string Describe<T>() where T : Enum => string.Join("|", Enum.GetNames(typeof(T)));

    public void TestGeneric() => Debug.Log(Describe<EnumParts>() + Describe<EnumRank>().Length);
}

public class EnumsOfNet : BetterUdonBehaviour
{
    public DayOfWeek first = DayOfWeek.Tuesday;
    private DayOfWeek _unset;
    private readonly Dictionary<DayOfWeek, int> _counts = new Dictionary<DayOfWeek, int>();

    private static string Kind(DayOfWeek day)
    {
        switch (day)
        {
            case DayOfWeek.Saturday:
            case DayOfWeek.Sunday: return "weekend";
            case DayOfWeek.Friday: return "almost";
            default: return "work";
        }
    }

    public void TestComparing()
    {
        DayOfWeek day = new DateTime(2024, 3, 1).DayOfWeek;
        Debug.Log((day == DayOfWeek.Friday) + " " + (day != first) + " " + (day > first) + " " + (_unset == DayOfWeek.Sunday));
        Debug.Log(Kind(day) + Kind(_unset) + Kind(first) + (day is DayOfWeek.Friday or DayOfWeek.Monday));
        Debug.Log(day.Equals(first) + " " + day.CompareTo(first) + " " + day);
    }

    public void TestNumbers()
    {
        int number = (int)first + 1;
        DayOfWeek next = (DayOfWeek)number;
        Debug.Log(number + " " + next + " " + (next == DayOfWeek.Wednesday) + " " + new[] { "a", "b", "c" }[(int)first] + (byte)first);
        next++;
        Debug.Log(next + " " + (next - first) + " " + (first + 2));
        for (DayOfWeek day = DayOfWeek.Sunday; day <= DayOfWeek.Saturday; day += 3)
            Debug.Log(day);
        Debug.Log((EnumRank)first + " " + (int)(object)number);
    }

    public void TestCollections()
    {
        var days = new List<DayOfWeek> { DayOfWeek.Monday, first, DayOfWeek.Monday };
        foreach (DayOfWeek day in days)
            _counts[day] = _counts.GetValueOrDefault(day) + 1;
        Debug.Log(_counts[DayOfWeek.Monday] + " " + days.Contains(DayOfWeek.Tuesday) + " " + days.IndexOf(DayOfWeek.Sunday));
        days.Sort();
        Debug.Log(string.Join(",", days) + " " + days.Max() + " " + string.Join(",", days.Distinct().OrderByDescending(d => d)));
    }

    public void TestFlags()
    {
        var options = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline;
        if (first == DayOfWeek.Tuesday)
            options |= System.Text.RegularExpressions.RegexOptions.Singleline;
        options &= ~System.Text.RegularExpressions.RegexOptions.Multiline;
        Debug.Log((int)options + " " + options.HasFlag(System.Text.RegularExpressions.RegexOptions.IgnoreCase) + " " +
                  System.Text.RegularExpressions.Regex.IsMatch("A\nb", "^a.b$", options));
    }
}

public struct DayPlan { public DayOfWeek[] days; public DayOfWeek main; }

public class ArraysOfNetEnums : BetterUdonBehaviour
{
    public DayOfWeek[] week = { DayOfWeek.Friday, DayOfWeek.Monday };
    public DayOfWeek[] blank = new DayOfWeek[2];
    [Use(typeof(ArraysOfNetEnums))] public ArraysOfNetEnums other;

    private static int Count(params DayOfWeek[] days) => days.Length;

    public void TestDefaults()
    {
        DayOfWeek[] days = new DayOfWeek[3];
        days[1] = DayOfWeek.Friday;
        Debug.Log(days[0] + " " + (days[2] == DayOfWeek.Sunday) + " " + (int)days[1] + " " + blank[1]);
        Array.Resize(ref days, 5);
        Debug.Log(days[4] + " " + days[1] + " " + days.Length);
        Array.Clear(days, 0, 2);
        Debug.Log(string.Join(",", days));
        DayOfWeek[,] grid = new DayOfWeek[2, 2];
        grid[0, 1] = DayOfWeek.Thursday;
        Debug.Log(grid[1, 1] + " " + grid[0, 1]);
    }

    public void TestFields()
    {
        Array.Sort(week);
        Debug.Log(week[0] + " " + Array.IndexOf(week, DayOfWeek.Friday) + " " + week.Contains(DayOfWeek.Sunday));
        other.week[0] = DayOfWeek.Saturday;
        Debug.Log(other.week[0] + " " + other.week.Length + " " + Count(week) + Count(DayOfWeek.Monday, week[1], DayOfWeek.Friday));
        DayPlan plan = new DayPlan { days = new[] { DayOfWeek.Tuesday, week[1] } };
        Debug.Log(plan.days[1] + " " + plan.main + " " + plan.days.Reverse().First());
        TimeSpan[] spans = new TimeSpan[2];
        spans[1] = TimeSpan.FromSeconds(3);
        Debug.Log(spans[0] + " " + spans[1]);
    }

    public void TestClearStructs()
    {
        DayPlan[] plans = new DayPlan[2];
        plans[0].main = DayOfWeek.Friday;
        Array.Clear(plans, 0, plans.Length);
        Debug.Log(plans[0].main);
    }
}
