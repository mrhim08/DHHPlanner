using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>The methods and fields a method touches, in the order its IL does, for tests of call order.</summary>
    internal static class IlReader
    {
        private static readonly Dictionary<short, OpCode> OpCodeTable = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static).Select(a => (OpCode) a.GetValue(null))
            .ToDictionary(a => a.Value);

        public static MethodBase Find(Type type, string name)
        {
            return type
                .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic |
                            BindingFlags.DeclaredOnly)
                .FirstOrDefault(a => a.Name == name);
        }

        public static List<MemberInfo> Touched(MethodBase method)
        {
            var il = method.GetMethodBody().GetILAsByteArray();
            var list = new List<MemberInfo>();
            int i = 0;
            while (i < il.Length)
            {
                short value = il[i++];
                if (value == 0xFE)
                    value = (short) (0xFE00 | il[i++]);
                var code = OpCodeTable[value];
                switch (code.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:
                        i += 1;
                        break;
                    case OperandType.InlineVar:
                        i += 2;
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        i += 8;
                        break;
                    case OperandType.InlineSwitch:
                        i += 4 + 4 * BitConverter.ToInt32(il, i);
                        break;
                    default:
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        try
                        {
                            if (code.OperandType == OperandType.InlineMethod)
                                list.Add(method.Module.ResolveMethod(token));
                            else if (code.OperandType == OperandType.InlineField)
                                list.Add(method.Module.ResolveField(token));
                        }
                        catch (ArgumentException)
                        {
                        }

                        break;
                }
            }

            return list;
        }

        /// <summary>Where the first touch of a member that matches is, or -1.</summary>
        public static int First(List<MemberInfo> touched, Func<MemberInfo, bool> match)
        {
            return touched.FindIndex(a => match(a));
        }

        public static bool Is(MemberInfo member, string typeFullName, string name)
        {
            return member.DeclaringType?.FullName == typeFullName && member.Name == name;
        }
    }
}
