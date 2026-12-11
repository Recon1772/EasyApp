using System.Globalization;
using System.Text.RegularExpressions;

namespace EasyStart.Search;

/// <summary>
/// A small maths parser: + - * / ^ (or **), × ÷, brackets, postfix % (per cent), "of" (as in "15% of 80"),
/// "mod", hex/binary (0x1F, 0b101), the constants pi and e, and common functions (sqrt, sin, log...).
/// Angles are in radians. Uses "." as the decimal point.
/// </summary>
public static class Calculator
{
    private static readonly Dictionary<string, Func<double[], double>> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sqrt"] = a => Math.Sqrt(a[0]), ["cbrt"] = a => Math.Cbrt(a[0]), ["abs"] = a => Math.Abs(a[0]),
        ["sin"] = a => Math.Sin(a[0]), ["cos"] = a => Math.Cos(a[0]), ["tan"] = a => Math.Tan(a[0]),
        ["asin"] = a => Math.Asin(a[0]), ["acos"] = a => Math.Acos(a[0]), ["atan"] = a => Math.Atan(a[0]),
        ["ln"] = a => Math.Log(a[0]), ["log"] = a => Math.Log10(a[0]), ["log2"] = a => Math.Log2(a[0]), ["exp"] = a => Math.Exp(a[0]),
        ["round"] = a => Math.Round(a[0], a.Length > 1 ? (int)a[1] : 0, MidpointRounding.AwayFromZero),
        ["floor"] = a => Math.Floor(a[0]), ["ceil"] = a => Math.Ceiling(a[0]),
        ["min"] = a => a.Min(), ["max"] = a => a.Max(), ["pow"] = a => Math.Pow(a[0], a[1]),
    };

    /// <summary>True if the text looks like a sum rather than a word search (has an operator, bracket or function).</summary>
    public static bool LooksLikeMaths(string s) =>
        s.Any(char.IsDigit) && (s.IndexOfAny(new[] { '+', '*', '/', '^', '(', '%', '×', '÷' }) >= 0
            || Regex.IsMatch(s, @"\d\s*-\s*[\d(.]") || Regex.IsMatch(s, @"\b(mod|of)\b", RegexOptions.IgnoreCase));

    public static bool TryEvaluate(string text, out double value)
    {
        value = 0;
        try
        {
            var p = new Parser(text);
            value = p.ParseExpression();
            if (!p.AtEnd) return false;
            return double.IsFinite(value);
        }
        catch (FormatException) { return false; }
        catch (IndexOutOfRangeException) { return false; } // e.g. pow(2) with one argument
    }

    /// <summary>Plain number text without exponent noise: 0.1+0.2 shows 0.3.</summary>
    public static string Format(double v)
    {
        if (v == 0) return "0";
        double abs = Math.Abs(v);
        if (abs >= 1e15 || abs < 1e-9) return v.ToString("G12", CultureInfo.InvariantCulture);
        return Math.Round(v, Math.Clamp(11 - (int)Math.Floor(Math.Log10(abs)), 0, 15)).ToString("0.###########", CultureInfo.InvariantCulture);
    }

    private sealed class Parser
    {
        private readonly string _s;
        private int _i;

        public Parser(string s) { _s = s; }

        public bool AtEnd { get { SkipSpace(); return _i >= _s.Length; } }

        private void SkipSpace() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }

        private bool Eat(string token)
        {
            SkipSpace();
            if (string.Compare(_s, _i, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
            // A word token must not run on into a longer word ("modulo", "offset").
            if (char.IsLetter(token[0]) && _i + token.Length < _s.Length && char.IsLetter(_s[_i + token.Length])) return false;
            _i += token.Length;
            return true;
        }

        public double ParseExpression()
        {
            double v = ParseTerm();
            while (true)
            {
                if (Eat("+")) v += ParseTerm();
                else if (Eat("-")) v -= ParseTerm();
                else return v;
            }
        }

        private double ParseTerm()
        {
            double v = ParseUnary();
            while (true)
            {
                if (Eat("*") || Eat("×") || Eat("of")) v *= ParseUnary();
                else if (Eat("/") || Eat("÷")) v /= ParseUnary();
                else if (Eat("mod")) { double d = ParseUnary(); v = v - d * Math.Floor(v / d); }
                else return v;
            }
        }

        private double ParseUnary()
        {
            if (Eat("-")) return -ParseUnary();
            if (Eat("+")) return ParseUnary();
            return ParsePower();
        }

        private double ParsePower()
        {
            double b = ParsePostfix();
            if (Eat("^") || Eat("**")) return Math.Pow(b, ParseUnary()); // right-associative: 2^3^2 = 2^9
            return b;
        }

        private double ParsePostfix()
        {
            double v = ParsePrimary();
            while (Eat("%")) v /= 100;
            return v;
        }

        private double ParsePrimary()
        {
            SkipSpace();
            if (_i >= _s.Length) throw new FormatException();
            if (Eat("("))
            {
                double v = ParseExpression();
                if (!Eat(")")) throw new FormatException();
                return v;
            }
            char c = _s[_i];
            if (char.IsDigit(c) || c == '.') return ParseNumber();
            if (char.IsLetter(c))
            {
                int start = _i;
                while (_i < _s.Length && char.IsLetterOrDigit(_s[_i])) _i++;
                string name = _s[start.._i];
                if (name.Equals("pi", StringComparison.OrdinalIgnoreCase) || name == "π") return Math.PI;
                if (name.Equals("e", StringComparison.OrdinalIgnoreCase)) return Math.E;
                if (!Functions.TryGetValue(name, out var fn) || !Eat("(")) throw new FormatException();
                var args = new List<double> { ParseExpression() };
                while (Eat(",")) args.Add(ParseExpression());
                if (!Eat(")")) throw new FormatException();
                return fn(args.ToArray());
            }
            if (c == 'π') { _i++; return Math.PI; }
            throw new FormatException();
        }

        private double ParseNumber()
        {
            if (_i + 1 < _s.Length && _s[_i] == '0' && (_s[_i + 1] is 'x' or 'X' or 'b' or 'B'))
            {
                bool hex = _s[_i + 1] is 'x' or 'X';
                int start = _i += 2;
                while (_i < _s.Length && (hex ? Uri.IsHexDigit(_s[_i]) : _s[_i] is '0' or '1')) _i++;
                if (_i == start) throw new FormatException();
                return Convert.ToInt64(_s[start.._i], hex ? 16 : 2);
            }
            var m = Regex.Match(_s[_i..], @"^(\d[\d_]*)?(\.\d+)?([eE][+-]?\d+)?");
            if (m.Length == 0 || m.Value == ".") throw new FormatException();
            _i += m.Length;
            return double.Parse(m.Value.Replace("_", ""), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}

/// <summary>Unit conversion: "10 km to mi", "72 f in c", "1.5 GB as MiB". The amount may be a sum.</summary>
public static class Units
{
    private sealed record Unit(string Category, double Factor, string Symbol);

    private static readonly Dictionary<string, Unit> Table = Build();

    private static Dictionary<string, Unit> Build()
    {
        var t = new Dictionary<string, Unit>(StringComparer.OrdinalIgnoreCase);
        void Add(string cat, double factor, string symbol, params string[] names)
        {
            var u = new Unit(cat, factor, symbol);
            t[symbol] = u;
            foreach (var n in names) t[n] = u;
        }

        // Length (metres)
        Add("length", 1, "m", "meter", "meters", "metre", "metres");
        Add("length", 1000, "km", "kilometer", "kilometers", "kilometre", "kilometres");
        Add("length", 0.01, "cm", "centimeter", "centimeters", "centimetre", "centimetres");
        Add("length", 0.001, "mm", "millimeter", "millimeters", "millimetre", "millimetres");
        Add("length", 1e-6, "µm", "um", "micron", "microns");
        Add("length", 1e-9, "nm", "nanometer", "nanometre");
        Add("length", 1609.344, "mi", "mile", "miles");
        Add("length", 0.9144, "yd", "yard", "yards");
        Add("length", 0.3048, "ft", "foot", "feet");
        Add("length", 0.0254, "in", "inch", "inches");
        Add("length", 1852, "nmi", "nauticalmile");
        // Mass (kilograms)
        Add("mass", 1, "kg", "kilogram", "kilograms", "kilo", "kilos");
        Add("mass", 0.001, "g", "gram", "grams");
        Add("mass", 1e-6, "mg", "milligram", "milligrams");
        Add("mass", 1000, "t", "tonne", "tonnes");
        Add("mass", 0.45359237, "lb", "lbs", "pound", "pounds");
        Add("mass", 0.028349523125, "oz", "ounce", "ounces");
        Add("mass", 6.35029318, "st", "stone", "stones");
        // Data (bytes): kB/MB/GB are powers of 1000, KiB/MiB/GiB powers of 1024
        Add("data", 0.125, "bit", "bits");
        Add("data", 1, "B", "byte", "bytes");
        Add("data", 1e3, "kB", "kilobyte", "kilobytes");
        Add("data", 1e6, "MB", "megabyte", "megabytes");
        Add("data", 1e9, "GB", "gigabyte", "gigabytes");
        Add("data", 1e12, "TB", "terabyte", "terabytes");
        Add("data", 1e15, "PB", "petabyte", "petabytes");
        Add("data", 1024, "KiB", "kibibyte");
        Add("data", 1024.0 * 1024, "MiB", "mebibyte");
        Add("data", 1024.0 * 1024 * 1024, "GiB", "gibibyte");
        Add("data", 1024.0 * 1024 * 1024 * 1024, "TiB", "tebibyte");
        Add("data", 125, "kbit");
        Add("data", 125e3, "Mbit");
        Add("data", 125e6, "Gbit");
        // Volume (litres)
        Add("volume", 1, "l", "litre", "litres", "liter", "liters");
        Add("volume", 0.001, "ml", "millilitre", "millilitres", "milliliter", "milliliters");
        Add("volume", 0.01, "cl");
        Add("volume", 1000, "m³", "m3");
        Add("volume", 3.785411784, "gal", "gallon", "gallons");
        Add("volume", 4.54609, "impgal");
        Add("volume", 0.946352946, "qt", "quart", "quarts");
        Add("volume", 0.473176473, "pt", "pint", "pints");
        Add("volume", 0.2365882365, "cup", "cups");
        Add("volume", 0.0295735295625, "floz");
        Add("volume", 0.01478676478125, "tbsp");
        Add("volume", 0.00492892159375, "tsp");
        // Speed (metres per second)
        Add("speed", 1, "m/s", "mps");
        Add("speed", 1 / 3.6, "km/h", "kmh", "kph");
        Add("speed", 0.44704, "mph");
        Add("speed", 0.514444444, "kn", "knot", "knots");
        Add("speed", 0.3048, "ft/s", "fps");
        // Time (seconds)
        Add("time", 0.001, "ms", "millisecond", "milliseconds");
        Add("time", 1, "s", "sec", "secs", "second", "seconds");
        Add("time", 60, "min", "mins", "minute", "minutes");
        Add("time", 3600, "h", "hr", "hrs", "hour", "hours");
        Add("time", 86400, "d", "day", "days");
        Add("time", 604800, "wk", "week", "weeks");
        Add("time", 31557600, "yr", "year", "years");
        // Area (square metres)
        Add("area", 1, "m²", "m2", "sqm");
        Add("area", 1e6, "km²", "km2");
        Add("area", 1e-4, "cm²", "cm2");
        Add("area", 1e4, "ha", "hectare", "hectares");
        Add("area", 4046.8564224, "acre", "acres");
        Add("area", 0.09290304, "ft²", "ft2", "sqft");
        Add("area", 2589988.110336, "mi²", "mi2");
        // Temperature: handled in Convert; the factor is unused.
        Add("temp", 1, "°C", "c", "celsius", "degc");
        Add("temp", 1, "°F", "f", "fahrenheit", "degf");
        Add("temp", 1, "K", "kelvin");
        return t;
    }

    // Case is ignored, so "mb" means megabytes; bits are only "kbit", "Mbit" and "Gbit".
    private static Unit? Find(string name) => Table.TryGetValue(name, out var u) ? u : null;

    private static readonly Regex Pattern = new(@"^(?<amount>.+?)\s*(?<from>[a-zA-Z°µ²³/]+[23²³]?)\s+(?:to|in|as|=)\s+(?<to>[a-zA-Z°µ²³/]+[23²³]?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Converts e.g. "10 km to mi". Returns false if the text isn't a conversion of compatible units.</summary>
    public static bool TryConvert(string text, out double value, out string unit)
    {
        value = 0;
        unit = "";
        var m = Pattern.Match(text.Trim());
        if (!m.Success) return false;
        var from = Find(m.Groups["from"].Value);
        var to = Find(m.Groups["to"].Value);
        if (from == null || to == null || from.Category != to.Category) return false;
        if (!Calculator.TryEvaluate(m.Groups["amount"].Value, out double amount)) return false;

        value = from.Category == "temp" ? FromKelvin(ToKelvin(amount, from.Symbol), to.Symbol) : amount * from.Factor / to.Factor;
        unit = to.Symbol;
        return double.IsFinite(value);
    }

    private static double ToKelvin(double v, string symbol) => symbol switch
    {
        "°C" => v + 273.15,
        "°F" => (v - 32) * 5 / 9 + 273.15,
        _ => v,
    };

    private static double FromKelvin(double k, string symbol) => symbol switch
    {
        "°C" => k - 273.15,
        "°F" => (k - 273.15) * 9 / 5 + 32,
        _ => k,
    };
}

/// <summary>Maths and unit conversion, answered inline; Enter copies the answer.</summary>
public sealed class CalculatorPlugin : ISearchPlugin
{
    public string Id => "calculator";
    public string Name => "Calculator and units";
    public string Description => "Sums like 2^10*3 and conversions like 10 km to mi. Enter copies the answer.";
    public string? DefaultPrefix => "=";
    public bool RunsWithoutPrefix => true;
    public bool IsSlow => false;

    public IEnumerable<SearchHit> Query(string text, bool prefixed, CancellationToken ct)
    {
        string answer;
        if (Units.TryConvert(text, out double v, out string unit)) answer = $"{Calculator.Format(v)} {unit}";
        else if ((prefixed || Calculator.LooksLikeMaths(text)) && Calculator.TryEvaluate(text, out v)) answer = Calculator.Format(v);
        else
        {
            if (prefixed) yield return new SearchHit(PluginResult.MakeNotice(text.Length == 0
                ? "Type a sum, e.g. 2^10*3, or a conversion, e.g. 10 km to mi"
                : "That isn't a sum or conversion I can work out"), 1);
            yield break;
        }

        string copy = answer.Split(' ')[0];
        yield return new SearchHit(new PluginResult
        {
            Name = "= " + answer,
            Keywords = text,
            KindText = "ENTER COPIES",
            GlyphCode = "", // calculator
            ResultGroup = SearchGroup.Calculator,
            Execute = () => Services.ClipboardService.Copy(copy),
        }, 900, Top: true);
    }
}
