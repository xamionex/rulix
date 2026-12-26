using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Rulix
{
    /// <summary>
    /// Finds keys that are written into the code of a mod, for mods that have no settings for them.
    /// It only finds keys that are named right where they are used, like IsKeyDown(Keys.M), and lists like new[] { Keys.D1, Keys.D2, Keys.D3 }.
    /// </summary>
    internal static class KeyScan
    {
        public static string[] KeysIn(string dll)
        {
            using (var assembly = AssemblyDefinition.ReadAssembly(dll))
                return assembly.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
                    .SelectMany(m => m.Body.Instructions).SelectMany(Find)
                    .Select(k => ((Keys)k).ToString()).Where(Inputs.IsKey).Distinct().ToArray();
        }

        private static IEnumerable<int> Find(Instruction step)
        {
            if (step.Operand is MethodReference method)
            {
                var last = method.Parameters.LastOrDefault();
                int? key = last != null && IsKeys(last.ParameterType) ? Constant(step.Previous) : null;
                return key > 0 ? new[] { key.Value } : new int[0];
            }
            // The compiler keeps the values of a longer list as one block of bytes.
            if (step.OpCode.Code != Code.Newarr || !IsKeys((TypeReference)step.Operand) || !(step.Next?.Next?.Operand is FieldReference field)) return new int[0];
            var bytes = field.Resolve()?.InitialValue ?? new byte[0];
            return Enumerable.Range(0, bytes.Length / 4).Select(i => BitConverter.ToInt32(bytes, i * 4)).Where(k => k > 0);
        }

        private static bool IsKeys(TypeReference type) { return type.Name == nameof(Keys); }

        private static int? Constant(Instruction step)
        {
            if (step == null) return null;
            if (step.OpCode.Code == Code.Ldc_I4) return (int)step.Operand;
            if (step.OpCode.Code == Code.Ldc_I4_S) return (sbyte)step.Operand;
            // Small numbers have their own instructions without a value.
            return step.OpCode.Code >= Code.Ldc_I4_0 && step.OpCode.Code <= Code.Ldc_I4_8 ? step.OpCode.Code - Code.Ldc_I4_0 : (int?)null;
        }
    }
}
