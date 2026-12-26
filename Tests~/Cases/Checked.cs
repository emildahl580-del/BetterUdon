using System;
using UnityEngine;
using BetterUdon;

public class CheckedMath : BetterUdonBehaviour
{
    private enum Small : byte { A, B, Last = 255 }
    private int _finals;

    // Each overflow ends its event, so every one has a test of its own.
    private int Int(int value) => value;
    private long Long(long value) => value;
    private uint UInt(uint value) => value;
    private ulong ULong(ulong value) => value;
    private byte Byte(byte value) => value;
    private double Double(double value) => value;
    private int Wraps(int value) => value + 1;

    public void TestFits()
    {
        checked
        {
            Debug.Log(Int(int.MaxValue) + 0 + " " + (Int(int.MinValue) + 1) + " " + (Int(-46340) * 46340) + " " + -Int(int.MaxValue));
            Debug.Log(Long(long.MaxValue) - 1 + " " + (Long(long.MinValue) + long.MaxValue) + " " + Long(-1) * long.MaxValue + " " + Long(0) * 5 + " " + Long(long.MinValue) * 1);
            Debug.Log(Long(long.MinValue / 2) * 2 + " " + Long(3037000499) * 3037000499 + " " + (Long(-5) - long.MaxValue + 6));
            Debug.Log(UInt(4000000000) + 294967295 + " " + UInt(65535) * 65537 + " " + (UInt(5) - 5) + " " + -UInt(5));
            Debug.Log(ULong(ulong.MaxValue) - ulong.MaxValue + " " + ULong(4294967295) * 4294967297 + " " + ULong(0) * 9 + " " + (ULong(1) + (ulong.MaxValue - 1)));
            Debug.Log((byte)Double(255.9) + " " + (sbyte)Double(-128.9) + " " + (uint)Double(-0.9) + " " + (long)Double(-9.2233720368547758E18) + " " + (char)Int(65) + " " + (int)Double(2147483647.9));
            Debug.Log((byte)Int(255) + " " + (ulong)Long(7) + " " + (long)ULong(7) + " " + (Small)Int(255) + " " + (ushort)'x');
            byte b = 254; b++; b -= 5; b *= 1; sbyte s = -127; s--; char c = 'a'; c++; c += (char)1; Small e = Small.Last; e--; Debug.Log(b + " " + s + " " + c + " " + (int)e);
            float f = float.MaxValue; f *= 2; Debug.Log(f + " " + (1.5m + 2) + " " + (7 / 2) + " " + (7 % 4) + " " + (Int(1) << 31));
        }
    }

    public void TestNullable()
    {
        int? none = null, some = 5; long? big = 300; byte? small = 250;
        checked { none++; some += 2; small += 5; Debug.Log((none == null) + " " + some + " " + small + " " + -some + " " + (int?)big + " " + ((byte?)none == null)); }
        checked { small++; }
        Debug.Log("never");
    }

    public void TestScope()
    {
        int max = int.MaxValue;
        checked { Debug.Log(Wraps(max)); Debug.Log(unchecked(max + 1)); unchecked { max += 2; Debug.Log(max); max -= 2; } Func<int, int> next = x => x + 1; Debug.Log(next(1)); next(max); }
        Debug.Log("never");
    }

    public void TestFinally()
    {
        try { _finals = checked(Int(int.MaxValue) + 1); Debug.Log("never"); }
        finally { Debug.Log("finally " + _finals); }
    }

    public void TestIntAdd() { Debug.Log("a"); Debug.Log(checked(Int(int.MaxValue) + 1)); }
    public void TestIntSubtract() { Debug.Log("a"); Debug.Log(checked(Int(int.MinValue) - 1)); }
    public void TestIntMultiply() { Debug.Log("a"); Debug.Log(checked(Int(65536) * 32768)); }
    public void TestIntNegate() { Debug.Log("a"); Debug.Log(checked(-Int(int.MinValue))); }
    public void TestIntIncrement() { Debug.Log("a"); int i = Int(int.MaxValue); checked { i++; } Debug.Log(i); }
    public void TestIntCompound() { Debug.Log("a"); int[] all = { int.MaxValue }; checked { all[0] += 1; } Debug.Log(all[0]); }
    public void TestLongAdd() { Debug.Log("a"); Debug.Log(checked(Long(long.MaxValue) + 1)); }
    public void TestLongAddNegative() { Debug.Log("a"); Debug.Log(checked(Long(long.MinValue) + -1)); }
    public void TestLongSubtract() { Debug.Log("a"); Debug.Log(checked(Long(0) - long.MinValue)); }
    public void TestLongMultiply() { Debug.Log("a"); Debug.Log(checked(Long(3037000500) * 3037000500)); }
    public void TestLongMultiplyMinimum() { Debug.Log("a"); Debug.Log(checked(Long(-1) * long.MinValue)); }
    public void TestLongMultiplyMinusOne() { Debug.Log("a"); Debug.Log(checked(Long(long.MinValue) * -1)); }
    public void TestLongNegate() { Debug.Log("a"); Debug.Log(checked(-Long(long.MinValue))); }
    public void TestUIntAdd() { Debug.Log("a"); Debug.Log(checked(UInt(uint.MaxValue) + 1)); }
    public void TestUIntSubtract() { Debug.Log("a"); Debug.Log(checked(UInt(1) - 2)); }
    public void TestUIntMultiply() { Debug.Log("a"); Debug.Log(checked(UInt(uint.MaxValue) * uint.MaxValue)); }
    public void TestULongAdd() { Debug.Log("a"); Debug.Log(checked(ULong(ulong.MaxValue) + 1)); }
    public void TestULongSubtract() { Debug.Log("a"); Debug.Log(checked(ULong(1) - 2)); }
    public void TestULongMultiply() { Debug.Log("a"); Debug.Log(checked(ULong(4294967296) * 4294967296)); }
    public void TestByteIncrement() { Debug.Log("a"); byte b = Byte(255); checked { b++; } Debug.Log(b); }
    public void TestByteCompound() { Debug.Log("a"); byte b = Byte(5); checked { b -= 6; } Debug.Log(b); }
    public void TestByteShift() { Debug.Log("a"); byte b = Byte(128); checked { b <<= 1; } Debug.Log(b); }
    public void TestSByteDivide() { Debug.Log("a"); sbyte b = (sbyte)Int(-128); checked { b /= -1; } Debug.Log(b); }
    public void TestCastToByte() { Debug.Log("a"); Debug.Log(checked((byte)Int(256))); }
    public void TestCastToUInt() { Debug.Log("a"); Debug.Log(checked((uint)Int(-1))); }
    public void TestCastToULong() { Debug.Log("a"); Debug.Log(checked((ulong)Long(-1))); }
    public void TestCastToLong() { Debug.Log("a"); Debug.Log(checked((long)ULong(ulong.MaxValue))); }
    public void TestCastToChar() { Debug.Log("a"); Debug.Log(checked((char)Int(-1))); }
    public void TestCastToEnum() { Debug.Log("a"); Debug.Log(checked((Small)Int(256))); }
    public void TestCastNullable() { Debug.Log("a"); long? big = Long(5000000000); Debug.Log(checked((int?)big)); }
    public void TestCastDouble() { Debug.Log("a"); Debug.Log(checked((byte)Double(256))); }
    public void TestCastDoubleToInt() { Debug.Log("a"); Debug.Log(checked((int)Double(2147483648))); }
    public void TestCastDoubleToLong() { Debug.Log("a"); Debug.Log(checked((long)Double(9.2233720368547758E18))); }
    public void TestCastNegativeDouble() { Debug.Log("a"); Debug.Log(checked((ulong)Double(-1))); }
    public void TestCastNaN() { Debug.Log("a"); Debug.Log(checked((int)Double(double.NaN))); }
    public void TestCastFloat() { Debug.Log("a"); float f = 1e20f; Debug.Log(checked((long)f)); }
    public void TestForEach() { Debug.Log("a"); int[] all = { 5, 300 }; checked { foreach (byte b in all) Debug.Log(b); } }
    public void TestEnumAdd() { Debug.Log("a"); Small e = Small.Last; Debug.Log(checked(e + 1)); }
}
