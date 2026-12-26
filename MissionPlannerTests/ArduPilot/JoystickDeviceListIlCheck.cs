using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// Follows a method's IL along every path it can take when a static field (the stand-in lister) is, or is not,
    /// null: what it calls on the way, through the temporaries and the shared "ret" of an unoptimized build as well as
    /// an optimized one. The method is only read, never run.
    /// </summary>
    internal static class JoystickDeviceListIlCheck
    {
        // what the walk knows of a value
        private enum Value
        {
            Unknown,
            Zero, // null, false or 0
            NonZero, // true or 1
            StandIn, // the delegate read from the field, not null
            Result // what that delegate returned, which may be null
        }

        private sealed class Instruction
        {
            public OpCode Code;
            public int Next;
            public int Argument;
            public int[] Targets;
        }

        private sealed class State
        {
            public int At;
            public List<Value> Stack;
            public Value[] Locals;
            public bool Invoked;

            public State Copy(int at)
            {
                return new State
                {
                    At = at, Stack = new List<Value>(Stack), Locals = (Value[]) Locals.Clone(), Invoked = Invoked
                };
            }

            public string Key()
            {
                return At + "|" + string.Join("", Stack.Select(a => (int) a)) + "|" +
                       string.Join("", Locals.Select(a => (int) a)) + "|" + Invoked;
            }
        }

        private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static).Select(a => (OpCode) a.GetValue(null))
            .ToDictionary(a => a.Value);

        /// <summary>
        /// What is wrong with the method while the field is not null: a path that calls a real lister, one that calls
        /// anything other than the field's delegate, one that ends without calling the delegate, or one that returns
        /// something other than what the delegate returned; or that the method writes the field. Empty if right.
        /// </summary>
        public static List<string> WithTheStandIn(MethodInfo method, FieldInfo standIn, Func<MethodBase, bool> real)
        {
            var wrong = new List<string>();
            // after a write the field no longer holds the stand-in
            if (Read(method.GetMethodBody().GetILAsByteArray()).Values.Any(a =>
                    a.Code == OpCodes.Stsfld && method.Module.ResolveField(a.Argument) == standIn))
                wrong.Add("writes " + standIn.Name);
            Walk(method, standIn, Value.StandIn, (called, standInCalled, state) =>
            {
                if (real(called))
                    wrong.Add("calls the real lister " + called.DeclaringType.Name + "." + called.Name);
                else if (standInCalled)
                    state.Invoked = true;
                else
                    wrong.Add("calls " + called.DeclaringType.Name + "." + called.Name);
            }, (state, thrown) =>
            {
                if (!state.Invoked)
                    wrong.Add("returns without calling " + standIn.Name);
                else if (!thrown && method.ReturnType != typeof(void) &&
                         state.Stack[state.Stack.Count - 1] != Value.Result)
                    wrong.Add("returns something other than what " + standIn.Name + " returned");
            });
            return wrong.Distinct().ToList();
        }

        /// <summary>The real listers the method can call while the field is null.</summary>
        public static List<string> RealListersWithout(MethodInfo method, FieldInfo standIn, Func<MethodBase, bool> real)
        {
            var called = new List<string>();
            Walk(method, standIn, Value.Zero, (target, standInCalled, state) =>
            {
                if (real(target))
                    called.Add(target.DeclaringType.Name + "." + target.Name);
            }, (state, thrown) => { });
            return called.Distinct().ToList();
        }

        private static Dictionary<int, Instruction> Read(byte[] il)
        {
            var list = new Dictionary<int, Instruction>();
            int i = 0;
            while (i < il.Length)
            {
                int at = i;
                short value = il[i++];
                if (value == 0xFE)
                    value = (short) (0xFE00 | il[i++]);
                var instruction = new Instruction {Code = Codes[value]};
                switch (instruction.Code.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                        instruction.Targets = new[] {i + 1 + (sbyte) il[i]};
                        i += 1;
                        break;
                    case OperandType.InlineBrTarget:
                        instruction.Targets = new[] {i + 4 + BitConverter.ToInt32(il, i)};
                        i += 4;
                        break;
                    case OperandType.ShortInlineVar:
                        instruction.Argument = il[i];
                        i += 1;
                        break;
                    case OperandType.ShortInlineI:
                        i += 1;
                        break;
                    case OperandType.InlineVar:
                        instruction.Argument = BitConverter.ToUInt16(il, i);
                        i += 2;
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        i += 8;
                        break;
                    case OperandType.InlineSwitch:
                        int count = BitConverter.ToInt32(il, i);
                        int end = i + 4 + 4 * count;
                        instruction.Targets = Enumerable.Range(0, count)
                            .Select(n => end + BitConverter.ToInt32(il, i + 4 + 4 * n)).ToArray();
                        i = end;
                        break;
                    default:
                        instruction.Argument = BitConverter.ToInt32(il, i);
                        i += 4;
                        break;
                }

                instruction.Next = i;
                list.Add(at, instruction);
            }

            return list;
        }

        private static void Walk(MethodInfo method, FieldInfo standIn, Value field,
            Action<MethodBase, bool, State> call, Action<State, bool> returns)
        {
            var body = method.GetMethodBody();
            if (body.ExceptionHandlingClauses.Count > 0)
                throw new NotSupportedException(method.Name + " has exception handlers, which this check does not follow");

            var code = Read(body.GetILAsByteArray());
            var seen = new HashSet<string>();
            var open = new Stack<State>();
            // locals start at zero
            open.Push(new State
            {
                At = 0, Stack = new List<Value>(),
                Locals = Enumerable.Repeat(Value.Zero, body.LocalVariables.Count).ToArray()
            });
            while (open.Count > 0)
            {
                var state = open.Pop();
                if (seen.Add(state.Key()))
                    Step(method, code[state.At], state, standIn, field, open, call, returns);
            }
        }

        private static Value Pop(State state)
        {
            var value = state.Stack[state.Stack.Count - 1];
            state.Stack.RemoveAt(state.Stack.Count - 1);
            return value;
        }

        private static int Local(Instruction instruction, OpCode zero, OpCode one, OpCode two, OpCode three)
        {
            var code = instruction.Code;
            if (code == zero) return 0;
            if (code == one) return 1;
            if (code == two) return 2;
            if (code == three) return 3;
            return instruction.Argument;
        }

        private static void Step(MethodInfo method, Instruction instruction, State state, FieldInfo standIn, Value field,
            Stack<State> open, Action<MethodBase, bool, State> call, Action<State, bool> returns)
        {
            var code = instruction.Code;
            var name = code.Name;

            if (code == OpCodes.Ret || code == OpCodes.Throw)
            {
                returns(state, code == OpCodes.Throw);
                return;
            }

            if (code == OpCodes.Jmp || code == OpCodes.Calli)
                throw new NotSupportedException("this check does not follow " + name);

            if (code == OpCodes.Br || code == OpCodes.Br_S)
            {
                open.Push(state.Copy(instruction.Targets[0]));
                return;
            }

            if (code.FlowControl == FlowControl.Cond_Branch)
            {
                Value taken = Value.Unknown;
                if (code == OpCodes.Switch)
                    Pop(state);
                else if (name.StartsWith("brtrue") || name.StartsWith("brfalse"))
                {
                    var value = Truth(Pop(state));
                    if (value != Value.Unknown)
                        taken = (value == Value.NonZero) == name.StartsWith("brtrue") ? Value.NonZero : Value.Zero;
                }
                else
                {
                    var right = Pop(state);
                    var left = Pop(state);
                    var same = Same(left, right);
                    if (same != Value.Unknown && name.StartsWith("beq"))
                        taken = same;
                    else if (same != Value.Unknown && name.StartsWith("bne"))
                        taken = same == Value.NonZero ? Value.Zero : Value.NonZero;
                }

                if (taken != Value.Zero)
                    foreach (var target in instruction.Targets)
                        open.Push(state.Copy(target));
                if (taken != Value.NonZero)
                    open.Push(state.Copy(instruction.Next));
                return;
            }

            if (name.StartsWith("ldloca") || name.StartsWith("ldsflda"))
                throw new NotSupportedException("this check does not follow " + name);

            if (name.StartsWith("ldloc"))
                state.Stack.Add(state.Locals[Local(instruction, OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2,
                    OpCodes.Ldloc_3)]);
            else if (name.StartsWith("stloc"))
                state.Locals[Local(instruction, OpCodes.Stloc_0, OpCodes.Stloc_1, OpCodes.Stloc_2, OpCodes.Stloc_3)] =
                    Pop(state);
            else if (code == OpCodes.Ldsfld)
                state.Stack.Add(method.Module.ResolveField(instruction.Argument) == standIn ? field : Value.Unknown);
            else if (code == OpCodes.Ldnull || code == OpCodes.Ldc_I4_0)
                state.Stack.Add(Value.Zero);
            else if (code == OpCodes.Ldc_I4_1)
                state.Stack.Add(Value.NonZero);
            else if (code == OpCodes.Dup)
                state.Stack.Add(state.Stack[state.Stack.Count - 1]);
            else if (code == OpCodes.Ceq || code == OpCodes.Cgt_Un)
            {
                var right = Pop(state);
                var left = Pop(state);
                var same = Same(left, right);
                if (code == OpCodes.Ceq)
                    state.Stack.Add(same);
                // "x != null" is cgt.un with null
                else if (right == Value.Zero)
                    state.Stack.Add(Truth(left));
                else
                    state.Stack.Add(Value.Unknown);
            }
            else if (code == OpCodes.Call || code == OpCodes.Callvirt || code == OpCodes.Newobj)
            {
                var target = method.Module.ResolveMethod(instruction.Argument);
                int count = target.GetParameters().Length +
                            (code != OpCodes.Newobj && !target.IsStatic ? 1 : 0);
                // the receiver is under the arguments
                var standInCalled = code == OpCodes.Callvirt && target.Name == "Invoke" &&
                                    target.DeclaringType == standIn.FieldType &&
                                    state.Stack[state.Stack.Count - count] == Value.StandIn;
                for (int i = 0; i < count; i++)
                    Pop(state);
                call(target, standInCalled, state);
                if (code == OpCodes.Newobj || target is MethodInfo info && info.ReturnType != typeof(void))
                    state.Stack.Add(standInCalled ? Value.Result : Value.Unknown);
            }
            else
            {
                for (int i = Count(code.StackBehaviourPop); i > 0; i--)
                    Pop(state);
                for (int i = Count(code.StackBehaviourPush); i > 0; i--)
                    state.Stack.Add(Value.Unknown);
            }

            open.Push(state.Copy(instruction.Next));
        }

        // Zero, NonZero or Unknown, as a condition sees the value
        private static Value Truth(Value value)
        {
            if (value == Value.StandIn)
                return Value.NonZero;
            return value == Value.Result ? Value.Unknown : value;
        }

        // NonZero: equal; Zero: not equal. Two values not zero need not be equal
        private static Value Same(Value left, Value right)
        {
            left = Truth(left);
            right = Truth(right);
            if (left == Value.Zero && right == Value.Zero)
                return Value.NonZero;
            if (left == Value.Zero && right == Value.NonZero || left == Value.NonZero && right == Value.Zero)
                return Value.Zero;
            return Value.Unknown;
        }

        // "Popref_popi" takes two, "Push0" and "Pop0" none
        private static int Count(StackBehaviour behaviour)
        {
            var name = behaviour.ToString();
            if (behaviour == StackBehaviour.Pop0 || behaviour == StackBehaviour.Push0)
                return 0;
            if (behaviour == StackBehaviour.Varpop || behaviour == StackBehaviour.Varpush)
                throw new NotSupportedException("a variable stack behaviour outside a call");
            return name.Split('_').Length;
        }
    }
}
