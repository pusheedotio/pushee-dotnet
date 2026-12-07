using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Xunit.Sdk;

namespace Pushee.Tests.Support
{
    /// <summary>Structural JSON comparison: key order does not matter, numbers compare as doubles.</summary>
    public static class JsonAssert
    {
        public static void Equal(object? expected, object? actual)
        {
            if (!DeepEquals(expected, actual))
            {
                throw new XunitException("JSON differs.\nExpected: " + Show(expected) + "\nActual:   " + Show(actual));
            }
        }

        /// <summary>Every key of <paramref name="expected"/> is in <paramref name="actual"/> with an equal value (like Jest's toMatchObject, one level).</summary>
        public static void Subset(object? expected, object? actual)
        {
            var e = AsMap(expected) ?? throw new XunitException("Expected value is not an object.");
            var a = AsMap(actual) ?? throw new XunitException("Actual value is not an object: " + Show(actual));
            foreach (KeyValuePair<string, object?> pair in e)
            {
                if (!a.TryGetValue(pair.Key, out object? value) || !DeepEquals(pair.Value, value))
                {
                    throw new XunitException("Key '" + pair.Key + "' differs.\nExpected subset: " + Show(expected) + "\nActual:          " + Show(actual));
                }
            }
        }

        public static void HasNoKey(object? actual, string key)
        {
            var a = AsMap(actual) ?? throw new XunitException("Actual value is not an object.");
            Assert.False(a.ContainsKey(key), "Unexpected key '" + key + "' in " + Show(actual));
        }

        public static bool DeepEquals(object? a, object? b)
        {
            if (a == null || b == null)
            {
                return a == null && b == null;
            }

            if (PusheeJson.IsNumber(a) && PusheeJson.IsNumber(b))
            {
                return PusheeJson.ToDouble(a).Equals(PusheeJson.ToDouble(b));
            }

            if (a is string || b is string || a is bool || b is bool)
            {
                return a.Equals(b);
            }

            Dictionary<string, object?>? ma = AsMap(a);
            Dictionary<string, object?>? mb = AsMap(b);
            if (ma != null || mb != null)
            {
                if (ma == null || mb == null || ma.Count != mb.Count)
                {
                    return false;
                }

                return ma.All(pair => mb.TryGetValue(pair.Key, out object? other) && DeepEquals(pair.Value, other));
            }

            if (a is IEnumerable ea && b is IEnumerable eb)
            {
                List<object?> la = ea.Cast<object?>().ToList();
                List<object?> lb = eb.Cast<object?>().ToList();
                return la.Count == lb.Count && la.Zip(lb, (x, y) => DeepEquals(x, y)).All(x => x);
            }

            return a.Equals(b);
        }

        public static string Show(object? value)
        {
            try
            {
                return PusheeJson.Serialize(value);
            }
            catch (ArgumentException)
            {
                return value?.ToString() ?? "null";
            }
        }

        private static Dictionary<string, object?>? AsMap(object? value)
        {
            if (!(value is IDictionary dictionary))
            {
                return null;
            }

            var map = new Dictionary<string, object?>();
            foreach (DictionaryEntry entry in dictionary)
            {
                map[(string)entry.Key] = entry.Value;
            }

            return map;
        }
    }
}
