using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ColourPlugin;

// The colour tool as an outside EasyStart plugin (the example in PLUGINS.md).
// Reads one request from standard input and writes one reply to standard output.
Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
var request = JsonNode.Parse(Console.In.ReadToEnd().TrimStart('﻿'));
var results = new JsonArray();

if (request?["type"]?.GetValue<string>() == "search")
{
    string text = (request["query"]?.GetValue<string>() ?? "").Trim();
    if (text.Length >= 4 && ColourParser.TryParse(text, out var c))
    {
        // The swatch is the colour itself as #RRGGBB or #RRGGBBAA.
        string swatch = ColourParser.Hex(c);
        var formats = new[] { ("HEX", ColourParser.Hex(c)), ("RGB", ColourParser.Rgb(c)), ("HSL", ColourParser.Hsl(c)) };
        for (int i = 0; i < formats.Length; i++)
        {
            var (label, value) = formats[i];
            results.Add(new JsonObject
            {
                ["title"] = value,
                ["subtitle"] = label + " · ENTER COPIES",
                ["swatch"] = swatch,
                ["score"] = 950 - i,
                ["copy"] = value,
            });
        }
    }
}

Console.Out.Write(new JsonObject { ["results"] = results }.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
