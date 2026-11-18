using System;
using System.Collections.Generic;
using System.Globalization;

namespace RootView.Physics
{
    /// <summary>What is wrong with an expression, and where in its text.</summary>
    public sealed class ExpressionException : Exception
    {
        public int Position { get; }

        public ExpressionException(string message, int position) : base(message) => Position = position;
    }

    /// <summary>
    /// A selection or a derived number written out, over the <see cref="Quantity"/> names of one
    /// kind of item: <c>pT &gt; 0.2 &amp;&amp; abs(eta) &lt; 1</c>.
    ///
    /// The grammar is the part of C++ that such expressions use — numbers, names, + − * /, the
    /// comparisons, &amp;&amp; || !, parentheses and the usual functions — so that the same text can
    /// be handed to RDataFrame unchanged wherever the file's columns have those names. It is read
    /// once into a flat list of operations on a stack and evaluated from that, with no allocation
    /// per item.
    ///
    /// A comparison gives 1 or 0. An item passes a selection if the value is not 0; a value that is
    /// not a number does not pass.
    /// </summary>
    public sealed class Expression
    {
        private enum Code : byte
        {
            Number, Quantity,
            Add, Subtract, Multiply, Divide, Negate, Not,
            Less, LessEqual, Greater, GreaterEqual, Equal, NotEqual, And, Or,
            Abs, Sqrt, Exp, Log, Log10, Sin, Cos, Tan, Asin, Acos, Atan, Sinh, Cosh, Tanh, Floor, Ceil,
            Atan2, Min, Max, Pow, Hypot,
        }

        private struct Op
        {
            public Code Code;
            public double Number;
            public int Quantity;
        }

        private static readonly Dictionary<string, (Code code, int arguments)> Functions = new Dictionary<string, (Code, int)>(StringComparer.Ordinal)
        {
            ["abs"] = (Code.Abs, 1), ["fabs"] = (Code.Abs, 1), ["sqrt"] = (Code.Sqrt, 1), ["exp"] = (Code.Exp, 1),
            ["log"] = (Code.Log, 1), ["log10"] = (Code.Log10, 1), ["sin"] = (Code.Sin, 1), ["cos"] = (Code.Cos, 1), ["tan"] = (Code.Tan, 1),
            ["asin"] = (Code.Asin, 1), ["acos"] = (Code.Acos, 1), ["atan"] = (Code.Atan, 1),
            ["sinh"] = (Code.Sinh, 1), ["cosh"] = (Code.Cosh, 1), ["tanh"] = (Code.Tanh, 1),
            ["floor"] = (Code.Floor, 1), ["ceil"] = (Code.Ceil, 1),
            ["atan2"] = (Code.Atan2, 2), ["min"] = (Code.Min, 2), ["max"] = (Code.Max, 2), ["pow"] = (Code.Pow, 2), ["hypot"] = (Code.Hypot, 2),
        };

        /// <summary>The names an expression may call as functions.</summary>
        public static IEnumerable<string> FunctionNames => Functions.Keys;

        private readonly Op[] ops;
        private readonly Quantity[] quantities;
        private readonly int depth;

        /// <summary>The text it was read from.</summary>
        public string Text { get; }
        /// <summary>The kind of item its names are quantities of.</summary>
        public ItemKind Kind { get; }
        /// <summary>The quantities it uses, each once.</summary>
        public IReadOnlyList<Quantity> Quantities => quantities;

        private Expression(string text, ItemKind kind, Op[] ops, Quantity[] quantities, int depth)
        {
            Text = text;
            Kind = kind;
            this.ops = ops;
            this.quantities = quantities;
            this.depth = depth;
        }

        /// <summary>Reads an expression over the quantities of one kind of item. Throws <see cref="ExpressionException"/>.</summary>
        public static Expression Compile(string text, ItemKind kind)
        {
            var parser = new Parser(text ?? string.Empty, kind);
            parser.Run();
            return new Expression(text, kind, parser.Ops.ToArray(), parser.Used.ToArray(), parser.Depth);
        }

        /// <summary>The same, saying what is wrong instead of throwing.</summary>
        public static bool TryCompile(string text, ItemKind kind, out Expression expression, out string error)
        {
            try
            {
                expression = Compile(text, kind);
                error = null;
                return true;
            }
            catch (ExpressionException problem)
            {
                expression = null;
                error = $"{problem.Message} (at character {problem.Position + 1})";
                return false;
            }
        }

        /// <summary>Its value for one item of an event.</summary>
        public double Evaluate(Event source, int index)
        {
            Span<double> stack = stackalloc double[depth];
            int top = 0;
            for (int i = 0; i < ops.Length; i++)
            {
                Op op = ops[i];
                switch (op.Code)
                {
                    case Code.Number: stack[top++] = op.Number; continue;
                    case Code.Quantity: stack[top++] = quantities[op.Quantity].Evaluate(source, index); continue;
                }
                if (op.Code >= Code.Atan2 || (op.Code >= Code.Add && op.Code <= Code.Divide) || (op.Code >= Code.Less && op.Code <= Code.Or))
                {
                    double b = stack[--top], a = stack[top - 1];
                    stack[top - 1] = Binary(op.Code, a, b);
                }
                else stack[top - 1] = Unary(op.Code, stack[top - 1]);
            }
            return stack[0];
        }

        /// <summary>True if the item is selected: the value is a number other than zero.</summary>
        public bool Passes(Event source, int index)
        {
            double value = Evaluate(source, index);
            return value != 0 && !double.IsNaN(value);
        }

        private static double Unary(Code code, double a)
        {
            switch (code)
            {
                case Code.Negate: return -a;
                case Code.Not: return a == 0 ? 1 : 0;
                case Code.Abs: return Math.Abs(a);
                case Code.Sqrt: return Math.Sqrt(a);
                case Code.Exp: return Math.Exp(a);
                case Code.Log: return Math.Log(a);
                case Code.Log10: return Math.Log10(a);
                case Code.Sin: return Math.Sin(a);
                case Code.Cos: return Math.Cos(a);
                case Code.Tan: return Math.Tan(a);
                case Code.Asin: return Math.Asin(a);
                case Code.Acos: return Math.Acos(a);
                case Code.Atan: return Math.Atan(a);
                case Code.Sinh: return Math.Sinh(a);
                case Code.Cosh: return Math.Cosh(a);
                case Code.Tanh: return Math.Tanh(a);
                case Code.Floor: return Math.Floor(a);
                case Code.Ceil: return Math.Ceiling(a);
                default: throw new InvalidOperationException(code.ToString());
            }
        }

        private static double Binary(Code code, double a, double b)
        {
            switch (code)
            {
                case Code.Add: return a + b;
                case Code.Subtract: return a - b;
                case Code.Multiply: return a * b;
                case Code.Divide: return a / b;
                case Code.Less: return a < b ? 1 : 0;
                case Code.LessEqual: return a <= b ? 1 : 0;
                case Code.Greater: return a > b ? 1 : 0;
                case Code.GreaterEqual: return a >= b ? 1 : 0;
                case Code.Equal: return a == b ? 1 : 0;
                case Code.NotEqual: return a != b ? 1 : 0;
                case Code.And: return a != 0 && b != 0 ? 1 : 0;
                case Code.Or: return a != 0 || b != 0 ? 1 : 0;
                case Code.Atan2: return Math.Atan2(a, b);
                case Code.Min: return Math.Min(a, b);
                case Code.Max: return Math.Max(a, b);
                case Code.Pow: return Math.Pow(a, b);
                case Code.Hypot: return Math.Sqrt(a * a + b * b);
                default: throw new InvalidOperationException(code.ToString());
            }
        }

        // Recursive descent, lowest precedence first: || , && , == != , < <= > >= , + - , * / , unary.
        private sealed class Parser
        {
            public readonly List<Op> Ops = new List<Op>();
            public readonly List<Quantity> Used = new List<Quantity>();
            public int Depth;

            private readonly string text;
            private readonly ItemKind kind;
            private int at, height;

            public Parser(string text, ItemKind kind)
            {
                this.text = text;
                this.kind = kind;
            }

            public void Run()
            {
                Skip();
                if (at >= text.Length) throw new ExpressionException("The expression is empty", 0);
                Or();
                Skip();
                if (at < text.Length) throw new ExpressionException($"Unexpected '{text[at]}'", at);
            }

            private void Emit(Code code, int consumed, double number = 0, int quantity = 0)
            {
                Ops.Add(new Op { Code = code, Number = number, Quantity = quantity });
                height += 1 - consumed;
                if (height > Depth) Depth = height;
            }

            private void Skip()
            {
                while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
            }

            private bool Take(string symbol)
            {
                Skip();
                if (string.CompareOrdinal(text, at, symbol, 0, symbol.Length) != 0) return false;
                at += symbol.Length;
                return true;
            }

            // A one-character operator that is not the start of a two-character one.
            private bool TakeAlone(char symbol, char notFollowedBy)
            {
                Skip();
                if (at >= text.Length || text[at] != symbol) return false;
                if (at + 1 < text.Length && text[at + 1] == notFollowedBy) return false;
                at++;
                return true;
            }

            private void Or()
            {
                And();
                while (Take("||"))
                {
                    And();
                    Emit(Code.Or, 2);
                }
            }

            private void And()
            {
                Equality();
                while (Take("&&"))
                {
                    Equality();
                    Emit(Code.And, 2);
                }
            }

            private void Equality()
            {
                Comparison();
                while (true)
                {
                    if (Take("==")) { Comparison(); Emit(Code.Equal, 2); }
                    else if (Take("!=")) { Comparison(); Emit(Code.NotEqual, 2); }
                    else return;
                }
            }

            private void Comparison()
            {
                Sum();
                while (true)
                {
                    if (Take("<=")) { Sum(); Emit(Code.LessEqual, 2); }
                    else if (Take(">=")) { Sum(); Emit(Code.GreaterEqual, 2); }
                    else if (Take("<")) { Sum(); Emit(Code.Less, 2); }
                    else if (Take(">")) { Sum(); Emit(Code.Greater, 2); }
                    else return;
                }
            }

            private void Sum()
            {
                Product();
                while (true)
                {
                    if (Take("+")) { Product(); Emit(Code.Add, 2); }
                    else if (Take("-")) { Product(); Emit(Code.Subtract, 2); }
                    else return;
                }
            }

            private void Product()
            {
                Unary();
                while (true)
                {
                    if (Take("*")) { Unary(); Emit(Code.Multiply, 2); }
                    else if (Take("/")) { Unary(); Emit(Code.Divide, 2); }
                    else return;
                }
            }

            private void Unary()
            {
                if (Take("-")) { Unary(); Emit(Code.Negate, 1); }
                else if (Take("+")) Unary();
                else if (TakeAlone('!', '=')) { Unary(); Emit(Code.Not, 1); }
                else Primary();
            }

            private void Primary()
            {
                Skip();
                if (at >= text.Length) throw new ExpressionException("Something is missing at the end", at);
                int start = at;
                char c = text[at];
                if (c == '(')
                {
                    at++;
                    Or();
                    if (!Take(")")) throw new ExpressionException("A ')' is missing", at);
                    return;
                }
                if (char.IsDigit(c) || c == '.')
                {
                    while (at < text.Length && (char.IsDigit(text[at]) || text[at] == '.')) at++;
                    if (at < text.Length && (text[at] == 'e' || text[at] == 'E'))
                    {
                        int mark = at++;
                        if (at < text.Length && (text[at] == '+' || text[at] == '-')) at++;
                        if (at < text.Length && char.IsDigit(text[at]))
                            while (at < text.Length && char.IsDigit(text[at])) at++;
                        else at = mark;
                    }
                    if (!double.TryParse(text.Substring(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
                        throw new ExpressionException($"'{text.Substring(start, at - start)}' is not a number", start);
                    Emit(Code.Number, 0, number);
                    return;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] == '_')) at++;
                    string name = text.Substring(start, at - start);
                    Skip();
                    if (at < text.Length && text[at] == '(')
                    {
                        if (!Functions.TryGetValue(name, out (Code code, int arguments) function))
                            throw new ExpressionException($"There is no function '{name}'", start);
                        at++;
                        for (int i = 0; i < function.arguments; i++)
                        {
                            if (i > 0 && !Take(",")) throw new ExpressionException($"'{name}' takes {function.arguments} values", at);
                            Or();
                        }
                        if (!Take(")")) throw new ExpressionException($"A ')' is missing after '{name}('", at);
                        Emit(function.code, function.arguments);
                        return;
                    }
                    switch (name)
                    {
                        case "pi": Emit(Code.Number, 0, Math.PI); return;
                        case "true": Emit(Code.Number, 0, 1); return;
                        case "false": Emit(Code.Number, 0, 0); return;
                    }
                    if (!Physics.Quantities.TryGet(kind, name, out Quantity quantity))
                        throw new ExpressionException($"A {kind} has no quantity '{name}'", start);
                    int slot = Used.IndexOf(quantity);
                    if (slot < 0)
                    {
                        slot = Used.Count;
                        Used.Add(quantity);
                    }
                    Emit(Code.Quantity, 0, 0, slot);
                    return;
                }
                throw new ExpressionException($"Unexpected '{c}'", at);
            }
        }
    }
}
