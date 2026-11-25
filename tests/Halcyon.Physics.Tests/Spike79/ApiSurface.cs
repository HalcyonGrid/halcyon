using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike79
{
    /// <summary>
    /// Brief 79 part 1: what JoltPhysicsSharp 2.23 exposes of the calls the spikes need (character mass and strength, buoyancy,
    /// motion properties, contact settings). Prints the members; asserts nothing.
    /// </summary>
    [TestFixture, Explicit, Category("Spike79")]
    public class ApiSurface
    {
        [TestCase("Body")]
        [TestCase("BodyInterface")]
        [TestCase("MotionProperties")]
        [TestCase("CharacterVirtual")]
        [TestCase("CharacterVirtualSettings")]
        [TestCase("CharacterBaseSettings")]
        [TestCase("ContactSettings")]
        [TestCase("ContactManifold")]
        [TestCase("PhysicsSettings")]
        [TestCase("BodyLockInterface")]
        [TestCase("PhysicsSystem")]
        public void Members(string typeName)
        {
            Assembly jolt = typeof(JoltPhysicsSharp.Body).Assembly;
            Type type = jolt.GetTypes().FirstOrDefault(t => t.Name == typeName);
            if (type == null)
            {
                TestContext.Out.WriteLine("no type " + typeName);
                return;
            }

            const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            for (Type t = type; t != null && t != typeof(object); t = t.BaseType)
            {
                TestContext.Out.WriteLine("== " + t.FullName);
                foreach (MemberInfo m in t.GetMembers(Flags).OrderBy(m => m.Name))
                {
                    switch (m)
                    {
                        case MethodInfo mi when !mi.IsSpecialName:
                            TestContext.Out.WriteLine("  " + mi.ReturnType.Name + " " + mi.Name + "(" + string.Join(", ", mi.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")");
                            break;
                        case PropertyInfo pi:
                            TestContext.Out.WriteLine("  prop " + pi.PropertyType.Name + " " + pi.Name + (pi.CanWrite ? " {get;set;}" : " {get;}"));
                            break;
                        case FieldInfo fi:
                            TestContext.Out.WriteLine("  field " + fi.FieldType.Name + " " + fi.Name);
                            break;
                        case EventInfo ei:
                            TestContext.Out.WriteLine("  event " + ei.EventHandlerType.Name + " " + ei.Name);
                            break;
                    }
                }
            }
        }
    }
}
