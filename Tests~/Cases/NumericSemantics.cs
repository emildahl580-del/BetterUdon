using System;
using BetterUdon;
using UnityEngine;

public enum LongEnum : long { A = 1, B = 5000000000 }
public enum ByteEnum : byte { A = 1, B = 2 }
public enum Fruit { Apple, Pear }

public class NarrowingCasts : BetterUdonBehaviour
{
    public void TestIntSources()
    {
        int big = 300, negative = -1, wide = 60000;
        Debug.Log((byte)big); Debug.Log((byte)negative); Debug.Log((sbyte)big); Debug.Log((sbyte)(big - 100));
        Debug.Log((short)wide); Debug.Log((ushort)negative); Debug.Log((uint)negative); Debug.Log((ulong)negative);
        Debug.Log((byte)(big - 100));
    }

    public void TestWideSources()
    {
        long five = 5000000000L, minus = -1, min = long.MinValue;
        uint high = 4000000000u;
        ulong max = ulong.MaxValue, small = 7;
        Debug.Log((int)five); Debug.Log((uint)five); Debug.Log((byte)five); Debug.Log((ulong)minus); Debug.Log((ulong)min);
        Debug.Log((int)high); Debug.Log((short)high); Debug.Log((long)high);
        Debug.Log((long)max); Debug.Log((int)max); Debug.Log((uint)max); Debug.Log((long)small); Debug.Log((byte)small);
    }

    public void TestFractionSources()
    {
        float f = 2.9f;
        double d = -3.9;
        Debug.Log((byte)f); Debug.Log((uint)f); Debug.Log((ulong)f); Debug.Log((ushort)f);
        Debug.Log((long)d); Debug.Log((short)d); Debug.Log((sbyte)d); Debug.Log((int)(f * 2)); Debug.Log((int)-f);
    }

    public void TestChars()
    {
        char c = 'a';
        int code = c + 1;
        float f = c;
        double d = c;
        Debug.Log(f); Debug.Log(d); Debug.Log(code); Debug.Log((char)code); Debug.Log((char)98.7f);
        float ratio = 98.7f;
        Debug.Log((char)ratio); Debug.Log((byte)c);
    }
}

public class EnumCasts : BetterUdonBehaviour
{
    public void TestUnderlyingTypes()
    {
        LongEnum big = LongEnum.B;
        int number = 258;
        ByteEnum small = (ByteEnum)number;
        float fraction = 1.9f;
        Fruit fruit = (Fruit)fraction;
        byte one = 1;
        Debug.Log((long)big); Debug.Log((int)big); Debug.Log((int)small); Debug.Log((int)fruit);
        Debug.Log(fruit == Fruit.Pear); Debug.Log((Fruit)one == fruit);
        small++; Debug.Log((int)small);
        fruit--; Debug.Log((int)fruit);
        ByteEnum unset = default;
        Debug.Log((int)unset);
    }
}

public class CompoundTypes : BetterUdonBehaviour
{
    public void TestWiderOperand()
    {
        int hp = 10; float half = 0.5f, more = 2.7f; double third = 0.3;
        hp = Scale(hp, half); Debug.Log(hp);
        int a = 10; a = 3; a += (int)more; Debug.Log(a);
        float f = 1; f += hp; f /= 4; Debug.Log(f);
        long l = 5; l += hp; l <<= 3; l >>= 1; Debug.Log(l);
        Debug.Log(l << 2);
        uint u = 3; u <<= 31; u >>= 30; Debug.Log(u);
    }

    private int Scale(int value, float factor) { value = (int)(value * factor); return value; }

    public void TestNarrowTargets()
    {
        byte b = 250; b += 10; Debug.Log(b);
        b = 10; b *= 30; Debug.Log(b);
        b = 3; b <<= 7; Debug.Log(b);
        b = 200; b /= 3; b |= 1; b ^= 255; Debug.Log(b);
        short s = 5; s -= 7; s *= 3; Debug.Log(s);
        char c = 'a'; c += (char)2; Debug.Log(c);
        ushort big = 1; int huge = 70000; big += (ushort)huge; Debug.Log(big);
    }

    public void TestWrapAround()
    {
        byte b = 255; b++; Debug.Log(b); b--; Debug.Log(b);
        sbyte s = 127; s++; Debug.Log(s);
        ushort u = 65535; u++; Debug.Log(u);
        short sh = -32768; sh--; Debug.Log(sh);
    }

    public void TestNegation()
    {
        byte b = 5; short s = 3; uint u = 4; char c = 'a';
        Debug.Log(-b); Debug.Log(-s); Debug.Log(-u); Debug.Log(-c);
    }
}

public class NumericFields : BetterUdonBehaviour
{
    public float speed = 5;
    public long distance = 3;
    public uint count = 2;
    public byte small = 4;
    public double ratio = 1;
    public ByteEnum kind = ByteEnum.B;
    public float[] steps = new float[] { 1, 2 };

    public void TestDeclaredTypeIsKept()
    {
        speed += 0.5f; distance += 1; count += 1; small += 1; ratio /= 2; steps[0] += 0.5f; kind++;
        Debug.Log(speed); Debug.Log(distance); Debug.Log(count); Debug.Log(small); Debug.Log(ratio);
        Debug.Log(steps[0]); Debug.Log((int)kind);
    }
}

public class InterpolationFormats : BetterUdonBehaviour
{
    public void TestFormatAndAlignment()
    {
        float f = 1.2345f; int i = 7; string nothing = null;
        Debug.Log($"{f:F2}|{i:D3}|{i,5}|{i,-4}|{f,8:F1}|{i}");
        Debug.Log($"{{{i}}} {{x}}");
        string empty = $"{nothing}";
        Debug.Log(empty == null);
    }
}
