using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// The instructions of a method one by one, in the order its IL has them, for tests of what is passed, stored or
    /// limited: <see cref="IlReader"/> lists only the members touched.
    /// </summary>
    internal static class IlOps
    {
        /// <summary>
        /// One instruction. Member: the method or field it names (null if none); Text: the string it loads; Number: the
        /// whole-number constant it loads (ldc.i4*, ldc.i8).
        /// </summary>
        public sealed class Op
        {
            public OpCode Code;
            public MemberInfo Member;
            public string Text;
            public long? Number;
        }

        private static readonly Dictionary<short, OpCode> OpCodeTable = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static).Select(a => (OpCode) a.GetValue(null))
            .ToDictionary(a => a.Value);

        public static List<Op> Of(MethodBase method)
        {
            var il = method.GetMethodBody().GetILAsByteArray();
            var list = new List<Op>();
            int i = 0;
            while (i < il.Length)
            {
                short value = il[i++];
                if (value == 0xFE)
                    value = (short) (0xFE00 | il[i++]);
                var code = OpCodeTable[value];
                var op = new Op {Code = code};
                list.Add(op);
                switch (code.OperandType)
                {
                    case OperandType.InlineNone:
                        op.Number = SmallConstant(code);
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineVar:
                        i += 1;
                        break;
                    case OperandType.ShortInlineI:
                        if (code == OpCodes.Ldc_I4_S)
                            op.Number = (sbyte) il[i];
                        i += 1;
                        break;
                    case OperandType.InlineVar:
                        i += 2;
                        break;
                    case OperandType.InlineI:
                        if (code == OpCodes.Ldc_I4)
                            op.Number = BitConverter.ToInt32(il, i);
                        i += 4;
                        break;
                    case OperandType.InlineI8:
                        if (code == OpCodes.Ldc_I8)
                            op.Number = BitConverter.ToInt64(il, i);
                        i += 8;
                        break;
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
                                op.Member = method.Module.ResolveMethod(token);
                            else if (code.OperandType == OperandType.InlineField)
                                op.Member = method.Module.ResolveField(token);
                            else if (code.OperandType == OperandType.InlineString)
                                op.Text = method.Module.ResolveString(token);
                        }
                        catch (ArgumentException)
                        {
                        }

                        break;
                }
            }

            return list;
        }

        /// <summary>Where the first instruction that matches is, or -1.</summary>
        public static int First(List<Op> ops, Func<Op, bool> match)
        {
            return ops.FindIndex(a => match(a));
        }

        /// <summary>Whether the instruction names the method or field (type's full name, member name).</summary>
        public static bool Names(Op op, string typeFullName, string name)
        {
            return op.Member != null && IlReader.Is(op.Member, typeFullName, name);
        }

        private static long? SmallConstant(OpCode code)
        {
            if (code == OpCodes.Ldc_I4_M1) return -1;
            if (code == OpCodes.Ldc_I4_0) return 0;
            if (code == OpCodes.Ldc_I4_1) return 1;
            if (code == OpCodes.Ldc_I4_2) return 2;
            if (code == OpCodes.Ldc_I4_3) return 3;
            if (code == OpCodes.Ldc_I4_4) return 4;
            if (code == OpCodes.Ldc_I4_5) return 5;
            if (code == OpCodes.Ldc_I4_6) return 6;
            if (code == OpCodes.Ldc_I4_7) return 7;
            if (code == OpCodes.Ldc_I4_8) return 8;
            return null;
        }
    }
}
