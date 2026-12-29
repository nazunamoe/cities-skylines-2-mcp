using System;
using System.Globalization;

namespace CS2MCP
{
    /// <summary>
    /// Converts plain JSON values (long, double, bool, string, object[], null)
    /// to the type of an asset field. Game-independent so that it can be tested.
    /// </summary>
    public static class AssetFieldValue
    {
        public static bool IsSupported(Type type)
        {
            return type == typeof(int) || type == typeof(uint) || type == typeof(byte) || type == typeof(float)
                || type == typeof(bool) || type == typeof(string) || type.IsEnum
                || (type.IsArray && type.GetElementType().IsEnum);
        }

        public static bool TryConvert(Type type, object raw, out object value, out string error)
        {
            value = null;
            error = null;
            if (type == typeof(string))
            {
                value = raw as string;
                return raw == null || raw is string || Fail("a string or null", out error);
            }
            if (type == typeof(bool))
            {
                value = raw;
                return raw is bool || Fail("true or false", out error);
            }
            if (type == typeof(float))
            {
                if (!(raw is long) && !(raw is double))
                {
                    return Fail("a number", out error);
                }
                float number = Convert.ToSingle(raw, CultureInfo.InvariantCulture);
                value = number;
                return !float.IsNaN(number) && !float.IsInfinity(number) || Fail("a finite number", out error);
            }
            if (type == typeof(int) || type == typeof(uint) || type == typeof(byte))
            {
                // JSON clients may send whole numbers as 40.0.
                if (raw is double fraction && Math.Floor(fraction) == fraction && Math.Abs(fraction) < 1e15)
                {
                    raw = (long)fraction;
                }
                long min = type == typeof(int) ? int.MinValue : 0;
                long max = type == typeof(int) ? int.MaxValue : type == typeof(uint) ? uint.MaxValue : byte.MaxValue;
                if (!(raw is long whole) || whole < min || whole > max)
                {
                    return Fail($"a whole number from {min} to {max}", out error);
                }
                value = Convert.ChangeType(whole, type, CultureInfo.InvariantCulture);
                return true;
            }
            if (type.IsEnum)
            {
                // Names only: Enum.Parse would also accept any number.
                string name = (raw as string)?.Trim();
                foreach (string candidate in Enum.GetNames(type))
                {
                    if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = Enum.Parse(type, candidate);
                        return true;
                    }
                }
                return Fail("one of " + string.Join(", ", Enum.GetNames(type)), out error);
            }
            if (type.IsArray && type.GetElementType().IsEnum)
            {
                object[] items = raw as object[];
                if (raw != null && items == null)
                {
                    return Fail("a list of names", out error);
                }
                Array array = Array.CreateInstance(type.GetElementType(), items?.Length ?? 0);
                for (int i = 0; i < array.Length; i++)
                {
                    if (!TryConvert(type.GetElementType(), items[i], out object item, out error))
                    {
                        return false;
                    }
                    array.SetValue(item, i);
                }
                value = array;
                return true;
            }
            return Fail("edited in the editor's inspector; this type is not supported", out error);
        }

        private static bool Fail(string expected, out string error)
        {
            error = "must be " + expected;
            return false;
        }
    }
}
