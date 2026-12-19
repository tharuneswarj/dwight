using System;
using System.Collections.Generic;
using System.IO;

namespace Dwight
{
  /// <summary>
  /// Rhino 7 spike: the few BCL members Dwight uses that .NET Framework 4.8 lacks, behind one name each so the
  /// call sites compile on both legs. On net7 every member forwards to the framework's own.
  /// </summary>
  internal static class Hex
  {
    /// <summary>Uppercase hex, as <c>Convert.ToHexString</c>.</summary>
    public static string ToHexString(byte[] bytes)
    {
#if NETFRAMEWORK
      if (bytes == null) throw new ArgumentNullException(nameof(bytes));
      const string digits = "0123456789ABCDEF";
      var c = new char[bytes.Length * 2];
      for (int i = 0; i < bytes.Length; i++) { c[2 * i] = digits[bytes[i] >> 4]; c[2 * i + 1] = digits[bytes[i] & 0xF]; }
      return new string(c);
#else
      return Convert.ToHexString(bytes);
#endif
    }

    /// <summary>Uppercase hex of a slice, as <c>Convert.ToHexString(bytes, offset, length)</c>.</summary>
    public static string ToHexString(byte[] bytes, int offset, int length)
    {
#if NETFRAMEWORK
      var slice = new byte[length];
      Array.Copy(bytes, offset, slice, 0, length);
      return ToHexString(slice);
#else
      return Convert.ToHexString(bytes, offset, length);
#endif
    }
  }

  internal static class FileCompat
  {
    /// <summary><c>File.Move(source, dest, overwrite: true)</c>. On net48 the delete and the move are two steps.</summary>
    public static void MoveOverwrite(string source, string dest)
    {
#if NETFRAMEWORK
      if (File.Exists(dest)) File.Delete(dest);
      File.Move(source, dest);
#else
      File.Move(source, dest, overwrite: true);
#endif
    }
  }

  internal static class RandomCompat
  {
    /// <summary><c>RandomNumberGenerator.GetBytes(count)</c>.</summary>
    public static byte[] GetBytes(int count)
    {
#if NETFRAMEWORK
      var b = new byte[count];
      using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(b);
      return b;
#else
      return System.Security.Cryptography.RandomNumberGenerator.GetBytes(count);
#endif
    }
  }

#if NETFRAMEWORK
  /// <summary>net48 only: the dictionary and LINQ members .NET Core added. Same semantics as the framework's.</summary>
  internal static class NetFxCollectionExtensions
  {
    public static TValue GetValueOrDefault<TKey, TValue>(this IReadOnlyDictionary<TKey, TValue> d, TKey key, TValue defaultValue = default)
      => d.TryGetValue(key, out var v) ? v : defaultValue;
    public static TValue GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> d, TKey key, TValue defaultValue = default)
      => d.TryGetValue(key, out var v) ? v : defaultValue;
    public static bool TryAdd<TKey, TValue>(this Dictionary<TKey, TValue> d, TKey key, TValue value)
    {
      if (d.ContainsKey(key)) return false;
      d.Add(key, value);
      return true;
    }
    public static TSource FirstOrDefault<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate, TSource defaultValue)
    {
      foreach (var x in source) if (predicate(x)) return x;
      return defaultValue;
    }
  }
#endif
}

#if NETFRAMEWORK
namespace System.Security.Cryptography
{
  /// <summary>net48 only: <c>CryptographicOperations.FixedTimeEquals</c>, constant time in the length of the inputs.</summary>
  internal static class CryptographicOperations
  {
    public static bool FixedTimeEquals(byte[] left, byte[] right)
    {
      if (left.Length != right.Length) return false;
      int diff = 0;
      for (int i = 0; i < left.Length; i++) diff |= left[i] ^ right[i];
      return diff == 0;
    }
  }
}
#endif
