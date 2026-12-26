using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;
using Random = System.Random;

public class NetTexts : BetterUdonBehaviour
{
    private readonly StringBuilder _log = new StringBuilder("start");

    private StringBuilder Write(StringBuilder text, string value) => text.Append('<').Append(value).Append('>');

    public void TestStringBuilder()
    {
        var text = new StringBuilder();
        text.Append("a").Append(1).Append(' ').Append(2.5f).Append(true).AppendLine("x").Append('-', 3);
        text.AppendFormat("{0}:{1}", "k", 5).Insert(0, "[").Append(']');
        Debug.Log(text.ToString().Replace("\r", ""));
        Debug.Log(text.Length + " " + text[1]);
        text[1] = 'b';
        text.Length = 3;
        text.Replace("1", "one").Remove(0, 1);
        Debug.Log(text.ToString());
        Debug.Log(Write(text.Clear(), "tag"));
        for (int i = 0; i < 3; i++)
            _log.Append(',').Append(i);
        Debug.Log(_log);
        Debug.Log($"{_log}|" + _log);
    }

    public void TestBuildersWithOwnTypes()
    {
        var text = new StringBuilder();
        text.Append(NetColor.Green).Append(new NetPoint(1, 2)).Append((1, "a"));
        text.AppendFormat("{0} {1}", NetColor.Red, new NetPoint(3, 4));
        text.AppendJoin(";", new List<int> { 1, 2 }).AppendJoin(',', "x", "y");
        text.Insert(0, new NetPoint(5, 6));
        Debug.Log(text.ToString());
    }

    public void TestSplit()
    {
        Debug.Log("a b c".Split(' ').Length + " " + "a,,b".Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Length);
        Debug.Log("a--b".Split("--")[1] + " " + "a, b;c".Split(',', ';').Length);
        Debug.Log("Hello".Equals("hello", StringComparison.OrdinalIgnoreCase) + " " + "Hello".IndexOf("L", StringComparison.OrdinalIgnoreCase));
        Debug.Log(string.Compare("a", "b", StringComparison.Ordinal) + " " + "abc".StartsWith("A", StringComparison.OrdinalIgnoreCase));
    }

    public void TestCharacters()
    {
        char[] letters = { 'a', 'b', 'c' };
        Debug.Log(new string(letters) + new string('x', 3) + new string(letters, 1, 2));
        Debug.Log(new string("hello".Reverse().ToArray()) + new string("a1b2".Where(char.IsDigit).ToArray()));
        Debug.Log(string.Concat("hello".Select(c => char.ToUpper(c))));
        Debug.Log((int)'a' + " " + (char)('a' + 1) + " " + char.IsLetterOrDigit('_') + " " + (char.GetNumericValue('7') + 1));
        foreach (char c in "héé")
            Debug.Log(c);
    }

    public void TestFormats()
    {
        CultureInfo culture = CultureInfo.InvariantCulture;
        Debug.Log(1234.5.ToString("N1", culture) + " " + 0.256f.ToString("P0", culture) + " " + 255.ToString("X4") + " " + 7.ToString("D3"));
        Debug.Log(string.Format(culture, "{0:0.00} {1,5}|{1,-5}|", 3.14159, 42));
        Debug.Log($"{3.14159:F2} {42,5}|{42,-5}|{255:X}");
        Debug.Log(float.Parse("1.5", culture) + float.Parse("2.5", NumberStyles.Float, culture));
        Debug.Log(int.TryParse("12x", out int number) + " " + number + " " + double.TryParse("1e3", NumberStyles.Any, culture, out double big) + big);
    }

    public void TestRegex()
    {
        Match match = Regex.Match("player12 player7", @"player(\d+)");
        Debug.Log(match.Success + match.Groups[1].Value + " " + match.NextMatch().Groups[1].Value);
        Debug.Log(Regex.IsMatch("abc", "^a.c$") + Regex.Replace("a1b22", @"\d+", "#"));
        MatchCollection all = new Regex("[aeiou]", RegexOptions.IgnoreCase).Matches("An orange");
        for (int i = 0; i < all.Count; i++)
            Debug.Log(all[i].Value + all[i].Index);
        foreach (Match one in all)
            Debug.Log(one.Value);
        foreach (Group group in match.Groups)
            Debug.Log(group.Value);
    }
}

public enum NetColor { Red, Green }

public readonly struct NetPoint
{
    public readonly int X, Y;
    public NetPoint(int x, int y) { X = x; Y = y; }
    public override string ToString() => $"({X};{Y})";
}

public class NetNumbers : BetterUdonBehaviour
{
    public void TestDecimal()
    {
        decimal price = 1.10m;
        decimal total = price * 3 + 0.05m;
        total -= 1;
        total++;
        Debug.Log(total.ToString(CultureInfo.InvariantCulture) + " " + (total > price) + " " + (int)total + " " + (double)(total % 1));
        Debug.Log(new[] { 1.5m, 2m }.Sum() + " " + new[] { 1m, 2m }.Average() + " " + Math.Round(2.345m, 2) + " " + -price);
        decimal fromInt = 5;
        fromInt /= 2;
        Debug.Log(fromInt + " " + (decimal)0.5f + " " + decimal.Parse("2") + (fromInt == 2.5m));
    }

    public void TestRandom()
    {
        var random = new Random(42);
        int[] values = Enumerable.Range(0, 5).Select(i => random.Next(1, 7)).ToArray();
        Debug.Log(values.All(value => value >= 1 && value < 7));
        double fraction = random.NextDouble();
        Debug.Log(fraction >= 0 && fraction < 1);
    }

    public void TestRemainders()
    {
        long big = 10_000_000_007L;
        uint positive = 4_000_000_000;
        ulong huge = ulong.MaxValue;
        Debug.Log(big % 10 + " " + -big % 1000 + " " + positive % 7 + " " + huge % 10 + " " + 7.5 % 2 + " " + -7 % 3);
        big %= 6;
        byte small = 250;
        small %= 7;
        Debug.Log(big + " " + small + " " + (small << 3) + " " + (ushort)(small | 0xF0));
    }

    public void TestMath()
    {
        Debug.Log(Math.Max(1, 2L) + " " + Math.Round(2.5) + " " + Math.Sign(-3) + " " + Math.Floor(-1.5) + " " + Math.DivRem(7, 2, out int rest) + rest);
        Debug.Log(Math.Clamp(5, 0, 3) + " " + Math.Clamp(-0.5f, 0f, 1f) + " " + Math.Clamp(2.5, 1, 9));
        Debug.Log(Math.Round(2.5, MidpointRounding.AwayFromZero) + " " + Math.Truncate(-2.7) + " " + (int)Math.Sqrt(16) + " " + Math.PI.ToString("F3"));
        Debug.Log(Convert.ToInt32("12") + Convert.ToInt32(true) + " " + Convert.ToString(5, 2) + " " + Convert.ToBoolean(1));
        Debug.Log(int.MaxValue + " " + double.IsNaN(0.0 / 0.0) + float.IsInfinity(1f / 0f) + " " + float.Epsilon.CompareTo(0f) + byte.MaxValue);
        Debug.Log(BitConverter.ToInt32(BitConverter.GetBytes(77), 0));
    }
}

public class NetTimes : BetterUdonBehaviour
{
    public void TestTimes()
    {
        var start = new DateTime(2024, 2, 28, 10, 30, 0);
        DateTime end = start.AddDays(2) + TimeSpan.FromMinutes(45);
        TimeSpan passed = end - start;
        Debug.Log(end.Day + " " + end.Month + " " + end.DayOfWeek + " " + passed.TotalHours + " " + passed);
        Debug.Log((end > start) + " " + end.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " " + start.CompareTo(end));
        Debug.Log(new TimeSpan(1, 2, 3).ToString(@"hh\:mm\:ss") + " " + (passed == TimeSpan.Zero) + " " + (-passed).Days);
        Debug.Log((DateTime.Now.Year > 2000) + " " + (DateTime.UtcNow - DateTime.UtcNow).Days + " " + default(DateTime).Year);
        var times = new List<DateTime> { end, start };
        times.Sort();
        Debug.Log(times[0].Day + " " + times.Max().Day + " " + times.OrderByDescending(time => time).First().Day);
        Debug.Log(Guid.Empty.ToString() + " " + (Guid.NewGuid() == Guid.Empty));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        watch.Stop();
        Debug.Log(watch.IsRunning + " " + (watch.ElapsedMilliseconds >= 0));
    }
}
