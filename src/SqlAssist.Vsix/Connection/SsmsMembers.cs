using System;
using System.Collections.Generic;
using System.Reflection;

namespace SqlAssist.Connection
{
    /// <summary>Reads members of SSMS's own objects by name. A member that is gone in another SSMS build reads as null; what was
    /// missing is logged once, by name only.</summary>
    internal static class SsmsMembers
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly HashSet<string> Reported = new HashSet<string>();

        public static object Property(object target, string name) => Read(target, name, "property", type =>
        {
            var property = type.GetProperty(name, Any);
            return property == null ? null : (Func<object>)(() => property.GetValue(target, null));
        });

        public static object Field(object target, string name) => Read(target, name, "field", type =>
        {
            var field = type.GetField(name, Any);
            return field == null ? null : (Func<object>)(() => field.GetValue(target));
        });

        public static object Call(object target, string name, params object[] arguments) => Read(target, name, "method", type =>
        {
            var method = type.GetMethod(name, Any, null, Array.ConvertAll(arguments, a => a.GetType()), null);
            return method == null ? null : (Func<object>)(() => method.Invoke(target, arguments));
        });

        /// <summary>Subscribes <paramref name="handler"/> (object, EventArgs) to an event whatever its delegate type is. The result
        /// takes it off again; null when there is no such event.</summary>
        public static Action Subscribe(object target, string name, EventHandler handler)
        {
            object unsubscribe = Read(target, name, "event", type =>
            {
                var source = type.GetEvent(name, Any);
                var add = source?.GetAddMethod(true);
                var remove = source?.GetRemoveMethod(true);
                if (add == null || remove == null) return null;
                return () =>
                {
                    // Works for any delegate whose second argument derives from EventArgs.
                    var typed = Delegate.CreateDelegate(source.EventHandlerType, handler.Target, handler.Method);
                    add.Invoke(target, new object[] { typed });
                    return (Action)(() => remove.Invoke(target, new object[] { typed }));
                };
            });
            return (Action)unsubscribe;
        }

        /// <summary>Whether the object's class or one of its base classes has this name.</summary>
        public static bool Is(object target, string typeName)
        {
            for (var type = target?.GetType(); type != null; type = type.BaseType)
                if (type.FullName == typeName) return true;
            return false;
        }

        // Private members of a base class are only found on that class, so every level is asked in turn.
        private static object Read(object target, string name, string kind, Func<Type, Func<object>> find)
        {
            if (target == null) return null;
            try
            {
                for (var type = target.GetType(); type != null; type = type.BaseType)
                {
                    var read = find(type);
                    if (read != null) return read();
                }
                Report(target, name, kind + " not found");
            }
            catch (Exception ex)
            {
                Report(target, name, kind + " failed: " + (ex.InnerException ?? ex).GetType().Name);
            }
            return null;
        }

        private static void Report(object target, string name, string problem)
        {
            string text = "SSMS " + target.GetType().Name + "." + name + ": " + problem;
            lock (Reported)
                if (!Reported.Add(text)) return;
            Log.Info(text);
        }
    }
}
