using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using LibreMetaverse;

namespace Halcyon.WireGoldens.Tests
{
    public enum FillMode
    {
        /// <summary>Every member the selector names is set to a value that is not its default, a collection to several items.</summary>
        Full,
        /// <summary>Every reference member is set, to an empty string, an empty array or collection, or an object whose own members are empty again; numbers stay at their default.</summary>
        Empty,
        /// <summary>The object as its constructor made it, with whatever its members start as (null for a reference member).</summary>
        Null,
    }

    /// <summary>
    /// Makes an object of any type with deterministic content, so that the bytes of a serializer can be recorded for every contract without a hand-written value for each: a counter gives each member its
    /// number, so the same type gets the same value in every run, and a change of the member list is a change of the recorded bytes.
    /// </summary>
    public sealed class Filler
    {
        private readonly FillMode m_mode;
        private readonly Func<Type, IEnumerable<MemberInfo>> m_members;
        private int m_counter;

        public Filler(FillMode mode, Func<Type, IEnumerable<MemberInfo>> members)
        {
            m_mode = mode;
            m_members = members;
        }

        public static IEnumerable<MemberInfo> PublicMembers(Type type)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                yield return field;
            }
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0)
                {
                    yield return property;
                }
            }
        }

        public object Make(Type type)
        {
            return Make(type, 0, new List<Type>());
        }

        private int Next()
        {
            return ++m_counter;
        }

        private object Make(Type type, int depth, List<Type> path)
        {
            Type nullable = Nullable.GetUnderlyingType(type);
            if (nullable != null)
            {
                return m_mode == FillMode.Null ? null : Make(nullable, depth, path);
            }

            bool full = m_mode == FillMode.Full;
            int n = Next();

            if (type == typeof(bool)) return full;
            if (type == typeof(byte)) return full ? (byte)(n % 250 + 1) : (byte)0;
            if (type == typeof(sbyte)) return full ? (sbyte)(-(n % 100) - 1) : (sbyte)0;
            if (type == typeof(short)) return full ? (short)(-n * 3 - 1) : (short)0;
            if (type == typeof(ushort)) return full ? (ushort)(n * 7 + 1) : (ushort)0;
            if (type == typeof(int)) return full ? -n * 1013 - 1 : 0;
            if (type == typeof(uint)) return full ? (uint)(n * 100003 + 1) : 0u;
            if (type == typeof(long)) return full ? -(long)n * 10000000019L - 1 : 0L;
            if (type == typeof(ulong)) return full ? (ulong)n * 10000000019UL + 1 : 0UL;
            if (type == typeof(float)) return full ? n * 1.25f + 0.5f : 0f;
            if (type == typeof(double)) return full ? n * 2.5 + 0.125 : 0.0;
            if (type == typeof(decimal)) return full ? n * 3.5m + 0.25m : 0m;
            if (type == typeof(char)) return full ? (char)('a' + n % 26) : '\0';
            if (type == typeof(string)) return m_mode == FillMode.Null ? null : full ? "value " + n + " é中\U0001F600" : string.Empty;
            if (type == typeof(Guid)) return full ? Ids.Guid(n) : Guid.Empty;
            if (type == typeof(UUID)) return full ? Ids.Id(n) : UUID.Zero;
            if (type == typeof(Vector3)) return full ? new Vector3(n + 0.5f, -n * 2f, n * 0.25f) : Vector3.Zero;
            if (type == typeof(Vector3d)) return full ? new Vector3d(n + 0.5, -n * 2.0, n * 0.25) : Vector3d.Zero;
            if (type == typeof(Vector4)) return full ? new Vector4(n + 0.5f, -n * 2f, n * 0.25f, 1f) : Vector4.Zero;
            if (type == typeof(Quaternion)) return full ? new Quaternion(0.5f, 0.5f, 0.5f, 0.5f) : Quaternion.Identity;
            if (type == typeof(Color4)) return full ? new Color4(0.25f, 0.5f, 0.75f, 1f) : Color4.Black;
            if (type == typeof(DateTime)) return full ? new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddSeconds(n * 3601) : default(DateTime);
            if (type == typeof(TimeSpan)) return full ? TimeSpan.FromSeconds(n * 7) : TimeSpan.Zero;
            if (type == typeof(byte[]))
            {
                if (m_mode == FillMode.Null) return null;
                byte[] bytes = new byte[full ? 5 + n % 4 : 0];
                for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(n + i * 31);
                return bytes;
            }
            if (type.IsEnum)
            {
                Array values = Enum.GetValues(type);
                if (!full || values.Length == 0) return Activator.CreateInstance(type);
                object value = values.GetValue(n % values.Length);
                return value;
            }

            if (m_mode == FillMode.Null && !type.IsValueType)
            {
                return null;
            }

            if (type.IsArray)
            {
                Type element = type.GetElementType();
                List<object> items = new List<object>();
                for (int i = 0; i < (full ? 2 : 0); i++)
                {
                    object item = Make(element, depth + 1, path);
                    if (item != null || !element.IsValueType && Nullable.GetUnderlyingType(element) == null && element != typeof(string)) { if (item != null) items.Add(item); }
                }
                Array array = Array.CreateInstance(element, items.Count);
                for (int i = 0; i < items.Count; i++) array.SetValue(items[i], i);
                return array;
            }

            if (type.IsGenericType)
            {
                Type definition = type.GetGenericTypeDefinition();
                Type[] arguments = type.GetGenericArguments();
                if (definition == typeof(List<>) || definition == typeof(HashSet<>) || definition == typeof(IList<>) || definition == typeof(ICollection<>) || definition == typeof(IEnumerable<>)
                    || definition == typeof(IReadOnlyList<>) || definition == typeof(IReadOnlyCollection<>))
                {
                    Type listType = definition == typeof(HashSet<>) ? type : typeof(List<>).MakeGenericType(arguments[0]);
                    object collection = Activator.CreateInstance(listType);
                    MethodInfo add = listType.GetMethod("Add");
                    for (int i = 0; i < (full ? 2 : 0); i++)
                    {
                        object item = Make(arguments[0], depth + 1, path);
                        if (item != null)
                        {
                            add.Invoke(collection, new[] { item });
                        }
                    }
                    return collection;
                }
                if (definition == typeof(Dictionary<,>) || definition == typeof(IDictionary<,>))
                {
                    Type dictionaryType = typeof(Dictionary<,>).MakeGenericType(arguments);
                    object dictionary = Activator.CreateInstance(dictionaryType);
                    MethodInfo add = dictionaryType.GetMethod("Add");
                    for (int i = 0; i < (full ? 2 : 0); i++)
                    {
                        object key = Make(arguments[0], depth + 1, path);
                        object item = Make(arguments[1], depth + 1, path);
                        if (key != null && item != null && !(bool)dictionaryType.GetMethod("ContainsKey").Invoke(dictionary, new[] { key }))
                        {
                            add.Invoke(dictionary, new[] { key, item });
                        }
                    }
                    return dictionary;
                }
            }

            if (type.IsAbstract || type.IsInterface || path.Count(t => t == type) >= 2 || depth > 12)
            {
                return type.IsValueType ? Activator.CreateInstance(type) : null;
            }

            object instance;
            try
            {
                instance = type.IsValueType || type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) != null
                    ? Activator.CreateInstance(type, true)
                    : RuntimeHelpers.GetUninitializedObject(type);
            }
            catch (TargetInvocationException)
            {
                instance = RuntimeHelpers.GetUninitializedObject(type);
            }

            path.Add(type);
            foreach (MemberInfo member in m_members(type))
            {
                Type memberType = member is FieldInfo f ? f.FieldType : ((PropertyInfo)member).PropertyType;
                object value = Make(memberType, depth + 1, path);
                try
                {
                    if (member is FieldInfo field)
                    {
                        field.SetValue(instance, value);
                    }
                    else
                    {
                        ((PropertyInfo)member).SetValue(instance, value);
                    }
                }
                catch (Exception e) when (e is TargetInvocationException || e is ArgumentException)
                {
                    // a setter that refuses the value: the member keeps what the constructor made
                }
            }
            path.RemoveAt(path.Count - 1);
            return instance;
        }
    }
}
