using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pushee.Tests.Support
{
    public sealed class Exchange
    {
        public string Method { get; set; } = string.Empty;

        public string Path { get; set; } = string.Empty;

        public List<string> Modifiers { get; set; } = new List<string>();

        public object? Request { get; set; }

        public int Status { get; set; }

        public object? Response { get; set; }
    }

    /// <summary>
    /// contract-examples.json: a copy of the example blocks of docs/sdk-contract.md (the same file the
    /// Expo SDK's tests read). ContractSyncTests fails when it is stale inside the monorepo.
    /// </summary>
    public static class Contract
    {
        public const string FixtureFile = "contract-examples.json";

        private static readonly Lazy<Dictionary<string, object?>> Root = new Lazy<Dictionary<string, object?>>(
            () => (Dictionary<string, object?>)PusheeJson.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, FixtureFile)))!);

        public static Dictionary<string, object?> Fixture => Root.Value;

        public static IReadOnlyList<Exchange> Exchanges => ToExchanges(Fixture);

        public static IDictionary<string, object?> Examples => (IDictionary<string, object?>)Fixture["examples"]!;

        public static IDictionary<string, object?> Example(string name) => (IDictionary<string, object?>)Examples[name]!;

        public static Exchange Find(string method, string pathPrefix, int status, Func<Exchange, bool>? predicate = null)
        {
            Exchange? hit = Exchanges.FirstOrDefault(e => e.Method == method && e.Path.StartsWith(pathPrefix, StringComparison.Ordinal) && e.Status == status && (predicate == null || predicate(e)));
            if (hit == null)
            {
                throw new InvalidOperationException("No contract example for " + method + " " + pathPrefix + " " + status);
            }

            return hit;
        }

        /// <summary>Replaces `{{placeholders}}` the way the server's contract test does.</summary>
        public static object? Fill(object? value, IDictionary<string, string> vars)
        {
            string json = PusheeJson.Serialize(value);
            string filled = Regex.Replace(json, "\\{\\{(\\w+)\\}\\}", m => vars.TryGetValue(m.Groups[1].Value, out string? v) ? v : m.Value);
            return PusheeJson.Parse(filled);
        }

        public static string FillPath(string path, IDictionary<string, string> vars)
        {
            return Regex.Replace(path, "\\{\\{(\\w+)\\}\\}", m => vars.TryGetValue(m.Groups[1].Value, out string? v) ? v : m.Value);
        }

        public static object? Field(object? map, string key)
        {
            return map is IDictionary<string, object?> d && d.TryGetValue(key, out object? v) ? v : null;
        }

        /// <summary>The monorepo's contract, when the SDK is checked out inside it (not in a mirrored public repo).</summary>
        public static string? FindContractMarkdown()
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "docs", "sdk-contract.md");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>Same block syntax that the server's ContractExamplesTest and the Expo SDK's parser read.</summary>
        public static Dictionary<string, object?> ParseMarkdown(string markdown)
        {
            var exchanges = new List<object?>();
            var examples = new Dictionary<string, object?>();
            Dictionary<string, object?>? pending = null;
            foreach (Match m in Regex.Matches(markdown, "```(json|text) (request|response|example) ?([^\\n]*)\\n([\\s\\S]*?)```"))
            {
                string lang = m.Groups[1].Value;
                string kind = m.Groups[2].Value;
                string header = m.Groups[3].Value;
                string content = m.Groups[4].Value;
                object? body = lang == "json" && content.Trim().Length > 0 ? PusheeJson.Parse(content) : null;
                string[] words = header.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (kind == "example")
                {
                    examples[words.Length > 0 ? words[0] : string.Empty] = body;
                }
                else if (kind == "request")
                {
                    pending = new Dictionary<string, object?>
                    {
                        ["method"] = words[0],
                        ["path"] = words[1],
                        ["modifiers"] = words.Skip(2).Select(w => (object?)w).ToList(),
                        ["request"] = body,
                    };
                }
                else if (pending != null)
                {
                    pending["status"] = long.Parse(words[0]);
                    pending["response"] = body;
                    exchanges.Add(pending);
                    pending = null;
                }
            }

            return new Dictionary<string, object?> { ["exchanges"] = exchanges, ["examples"] = examples };
        }

        private static List<Exchange> ToExchanges(Dictionary<string, object?> root)
        {
            var list = new List<Exchange>();
            foreach (object? item in (List<object?>)root["exchanges"]!)
            {
                var e = (IDictionary<string, object?>)item!;
                list.Add(new Exchange
                {
                    Method = (string)e["method"]!,
                    Path = (string)e["path"]!,
                    Modifiers = ((List<object?>)e["modifiers"]!).Select(x => (string)x!).ToList(),
                    Request = e["request"],
                    Status = (int)(long)e["status"]!,
                    Response = e["response"],
                });
            }

            return list;
        }
    }
}
