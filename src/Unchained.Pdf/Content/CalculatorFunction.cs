using System.Globalization;
using System.Text;

namespace Unchained.Pdf.Content;

/// <summary>A PostScript calculator function (ISO 32000-1 §7.10.5).</summary>
internal static class CalculatorFunction
{
    private const int StackSize = 256;
    private const int MaxDepth = 32;

    /// <summary>Reads the program; null when it is not valid.</summary>
    internal static Func<double[], double[]>? Parse(ReadOnlySpan<byte> source, int outputs)
    {
        var text = string.Join('\n', Encoding.Latin1.GetString(source).Split('\n', '\r').Select(static l => l.Split('%')[0]));
        var tokens = text.Replace("{", " { ", StringComparison.Ordinal).Replace("}", " } ", StringComparison.Ordinal).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var position = 1;
        if (tokens.Length < 2 || tokens[0] != "{" || ReadBlock(tokens, ref position, 0) is not { } program)
            return null;

        return input =>
        {
            var stack = new Stack();
            foreach (var value in input)
                stack.Push(value);
            try
            {
                Run(program, stack);
            }
            catch (InvalidOperationException)
            {
                // A program that fails leaves what it computed so far; missing outputs are 0.
            }

            var result = new double[outputs];
            for (var i = outputs - 1; i >= 0 && stack.Count > 0; i--)
                result[i] = stack.Pop();
            return result;
        };
    }

    // An item is a number, the name of an operator, or a nested block.
    private static List<object>? ReadBlock(IReadOnlyList<string> tokens, ref int position, int depth)
    {
        var block = new List<object>();
        while (position < tokens.Count && depth < MaxDepth)
        {
            var token = tokens[position++];
            switch (token)
            {
                case "}":
                    return block;
                case "{" when ReadBlock(tokens, ref position, depth + 1) is { } inner:
                    block.Add(inner);
                break;
                case "{":
                    return null;
                default:
                    block.Add(double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : token);
                break;
            }
        }

        return null;
    }

    private static void Run(IReadOnlyList<object> program, Stack stack)
    {
        for (var i = 0; i < program.Count; i++)
        {
            switch (program[i])
            {
                case double number:
                    stack.Push(number);
                break;
                case string name:
                    Execute(name, stack);
                break;
                case List<object> block when i + 1 < program.Count && program[i + 1] is "if":
                    if (stack.Pop() != 0)
                        Run(block, stack);
                    i++;
                break;
                case List<object> block when i + 2 < program.Count && program[i + 1] is List<object> other && program[i + 2] is "ifelse":
                    Run(stack.Pop() != 0 ? block : other, stack);
                    i += 2;
                break;
                default:
                    throw new InvalidOperationException();
            }
        }
    }

    private static void Execute(string name, Stack stack)
    {
        switch (name)
        {
            case "true" or "false":
                stack.Push(name == "true" ? 1 : 0, true);
            break;
            case "pop":
                _ = stack.Pop();
            break;
            case "dup":
                stack.Copy(1);
            break;
            case "copy":
                stack.Copy((int)stack.Pop());
            break;
            case "index":
                stack.Index((int)stack.Pop());
            break;
            case "exch":
                stack.Roll(2, 1);
            break;
            case "roll":
            {
                var shift = (int)stack.Pop();
                stack.Roll((int)stack.Pop(), shift);
                break;
            }
            case "abs" or "neg" or "ceiling" or "floor" or "round" or "truncate" or "sqrt" or "sin" or "cos" or "ln" or "log" or "cvi" or "cvr" or "not":
            {
                var isBoolean = stack.TopIsBoolean;
                var x = stack.Pop();
                stack.Push(
                    name switch
                    {
                        "abs" => Math.Abs(x),
                        "neg" => -x,
                        "ceiling" => Math.Ceiling(x),
                        "floor" => Math.Floor(x),
                        "round" => Math.Floor(x + 0.5),
                        "truncate" or "cvi" => Math.Truncate(x),
                        "sqrt" => Math.Sqrt(x),
                        "sin" => Math.Sin(double.DegreesToRadians(x)),
                        "cos" => Math.Cos(double.DegreesToRadians(x)),
                        "ln" => Math.Log(x),
                        "log" => Math.Log10(x),
                        "not" => isBoolean ? 1 - x : ~(int)x,
                        _ => x
                    },
                    isBoolean
                );
                break;
            }
            default:
            {
                var isBoolean = stack.TopIsBoolean;
                var b = stack.Pop();
                var a = stack.Pop();
                var (value, givesBoolean) = name switch
                {
                    "add" => (a + b, false),
                    "sub" => (a - b, false),
                    "mul" => (a * b, false),
                    "div" => (a / b, false),
                    "idiv" => (Math.Truncate(Math.Truncate(a) / Math.Truncate(b)), false),
                    "mod" => (Math.Truncate(a) % Math.Truncate(b), false),
                    "exp" => (Math.Pow(a, b), false),
                    "atan" => ((double.RadiansToDegrees(Math.Atan2(a, b)) + 360) % 360, false),
                    "eq" => (a == b ? 1 : 0, true),
                    "ne" => (a != b ? 1 : 0, true),
                    "gt" => (a > b ? 1 : 0, true),
                    "ge" => (a >= b ? 1 : 0, true),
                    "lt" => (a < b ? 1 : 0, true),
                    "le" => (a <= b ? 1 : 0, true),
                    "and" => ((int)a & (int)b, isBoolean),
                    "or" => ((int)a | (int)b, isBoolean),
                    "xor" => ((int)a ^ (int)b, isBoolean),
                    "bitshift" => (b >= 0 ? (int)a << (int)b : (int)a >> (int)-b, false),
                    _ => throw new InvalidOperationException()
                };
                stack.Push(value, givesBoolean);
                break;
            }
        }
    }

    private sealed class Stack
    {
        private readonly (double Value, bool IsBoolean)[] _items = new (double, bool)[StackSize];

        internal int Count { get; private set; }
        internal bool TopIsBoolean => Count > 0 && _items[Count - 1].IsBoolean;

        internal void Push(double value, bool isBoolean = false)
        {
            Check(Count < StackSize);
            _items[Count++] = (value, isBoolean);
        }

        internal double Pop()
        {
            Check(Count > 0);
            return _items[--Count].Value;
        }

        internal void Copy(int count)
        {
            Check(count >= 0 && count <= Count && Count + count <= StackSize);
            Array.Copy(_items, Count - count, _items, Count, count);
            Count += count;
        }

        internal void Index(int index)
        {
            Check(index >= 0 && index < Count);
            var (value, isBoolean) = _items[Count - 1 - index];
            Push(value, isBoolean);
        }

        internal void Roll(int count, int shift)
        {
            Check(count >= 0 && count <= Count);
            if (count == 0)
                return;

            var top = _items.AsSpan(Count - count, count);
            shift = ((shift % count) + count) % count;
            (double, bool)[] rolled = [.. top[(count - shift)..], .. top[..(count - shift)]];
            rolled.CopyTo(top);
        }

        private static void Check(bool isValid)
        {
            if (!isValid)
                throw new InvalidOperationException();
        }
    }
}
