using System.Globalization;

namespace Rabisco.Services;

/// <summary>
/// Avalia expressões da calculadora: + - * / ^ ( ) %, com precedência e parênteses.
/// <c>%</c> depois de um número divide por 100; em soma/subtração vale como percentual da base
/// (<c>200 + 10%</c> = 220). Aceita vírgula ou ponto como separador decimal e também × ÷ −.
/// </summary>
public static class ExpressionEvaluator
{
    /// <param name="Value">Resultado, quando a expressão é válida.</param>
    /// <param name="Error">Motivo da falha, em português, quando não é.</param>
    public readonly record struct Result(double? Value, string? Error)
    {
        public bool IsOk => Value.HasValue;
    }

    public static Result Evaluate(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new Result(null, "Expressão vazia");
        }

        try
        {
            var parser = new Parser(text);
            var value = parser.ParseAll();
            return double.IsFinite(value) ? new Result(value, null) : new Result(null, "Resultado inválido");
        }
        catch (CalculationException ex)
        {
            return new Result(null, ex.Message);
        }
    }

    /// <summary>Formata para exibição: até 10 casas decimais, sem zeros sobrando; notação científica nos extremos.</summary>
    public static string Format(double value)
    {
        var rounded = Math.Round(value, 10);
        if (rounded == 0)
        {
            return "0";
        }

        var abs = Math.Abs(rounded);
        return abs >= 1e15 || abs < 1e-9
            ? rounded.ToString("G10", CultureInfo.CurrentCulture)
            : rounded.ToString("0.##########", CultureInfo.CurrentCulture);
    }

    private sealed class CalculationException(string message) : Exception(message);

    private sealed class Parser(string text)
    {
        private int _pos;

        // Verdadeiro quando o último operando lido foi um número com % (ex.: "10%"), para o caso 200 + 10%.
        private bool _percentOperand;

        public double ParseAll()
        {
            var value = ParseExpression();
            SkipSpaces();
            if (_pos < text.Length)
            {
                throw new CalculationException(text[_pos] == ')'
                    ? "Parêntese ')' sem abertura"
                    : $"Caractere inválido '{text[_pos]}'");
            }

            return value;
        }

        private double ParseExpression()
        {
            var left = ParseTerm();
            while (true)
            {
                var op = PeekOperator('+', '-', '−');
                if (op is null)
                {
                    return left;
                }

                _pos++;
                var right = ParseTerm();
                if (_percentOperand)
                {
                    right = left * right;
                }

                left = op == '+' ? left + right : left - right;
                _percentOperand = false;
            }
        }

        private double ParseTerm()
        {
            var left = ParseUnary();
            while (true)
            {
                var op = PeekOperator('*', '/', '×', '÷');
                if (op is null)
                {
                    return left;
                }

                _pos++;
                var right = ParseUnary();
                if (op is '/' or '÷')
                {
                    if (right == 0)
                    {
                        throw new CalculationException("Divisão por zero");
                    }

                    left /= right;
                }
                else
                {
                    left *= right;
                }

                _percentOperand = false;
            }
        }

        // -2^2 = -4: o sinal vale sobre a potência inteira.
        private double ParseUnary()
        {
            var op = PeekOperator('+', '-', '−');
            if (op is null)
            {
                return ParsePower();
            }

            _pos++;
            var value = ParseUnary();
            return op == '+' ? value : -value;
        }

        // Associativa à direita: 2^3^2 = 2^9.
        private double ParsePower()
        {
            var baseValue = ParsePostfix();
            if (PeekOperator('^') is null)
            {
                return baseValue;
            }

            _pos++;
            var exponent = ParseUnary();
            _percentOperand = false;
            return Math.Pow(baseValue, exponent);
        }

        private double ParsePostfix()
        {
            var value = ParsePrimary();
            var percent = false;
            while (PeekOperator('%') is not null)
            {
                _pos++;
                value /= 100;
                percent = true;
            }

            _percentOperand = percent;
            return value;
        }

        private double ParsePrimary()
        {
            SkipSpaces();
            if (_pos >= text.Length)
            {
                throw new CalculationException("Expressão incompleta");
            }

            if (text[_pos] == '(')
            {
                _pos++;
                var inner = ParseExpression();
                SkipSpaces();
                if (_pos >= text.Length || text[_pos] != ')')
                {
                    throw new CalculationException("Parêntese não fechado");
                }

                _pos++;
                _percentOperand = false;
                return inner;
            }

            return ParseNumber();
        }

        private double ParseNumber()
        {
            var start = _pos;
            var separators = 0;
            while (_pos < text.Length && (char.IsAsciiDigit(text[_pos]) || text[_pos] is '.' or ','))
            {
                if (text[_pos] is '.' or ',')
                {
                    separators++;
                }

                _pos++;
            }

            if (_pos == start)
            {
                throw new CalculationException($"Caractere inválido '{text[_pos]}'");
            }

            var literal = text[start.._pos].Replace(',', '.');
            if (separators > 1 || !double.TryParse(literal, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            {
                throw new CalculationException($"Número inválido '{text[start.._pos]}'");
            }

            return value;
        }

        private char? PeekOperator(params char[] candidates)
        {
            SkipSpaces();
            return _pos < text.Length && Array.IndexOf(candidates, text[_pos]) >= 0 ? text[_pos] : null;
        }

        private void SkipSpaces()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos]))
            {
                _pos++;
            }
        }
    }
}
