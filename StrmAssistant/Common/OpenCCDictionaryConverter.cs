using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace StrmAssistant.Common
{
    // Uses the unmodified OpenCC 1.1.9 TSCharacters/TSPhrases dictionaries (Apache-2.0).
    // Longest-match conversion; this is not the complete upstream OpenCC segmentation engine.
    internal static class OpenCCDictionaryConverter
    {
        private sealed class Node
        {
            public Dictionary<char, Node> Children;
            public string Replacement;
        }

        private static readonly Lazy<Node> Dictionary = new Lazy<Node>(Load);
        private static Node Load()
        {
            var root = new Node();
            foreach (var file in new[] { "TSCharacters.txt", "TSPhrases.txt" })
            using (var stream = typeof(OpenCCDictionaryConverter).Assembly.GetManifestResourceStream("StrmAssistant.OpenCC." + file)
                ?? throw new InvalidDataException("Missing embedded OpenCC dictionary: " + file))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    var tab = line.IndexOf('\t');
                    if (tab <= 0 || tab >= line.Length - 1) continue;
                    var end = line.IndexOf(' ', tab + 1);
                    var replacement = end < 0 ? line.Substring(tab + 1) : line.Substring(tab + 1, end - tab - 1);
                    var node = root;
                    for (int i = 0; i < tab; i++)
                    {
                        if (node.Children == null) node.Children = new Dictionary<char, Node>();
                        if (!node.Children.TryGetValue(line[i], out var child)) node.Children.Add(line[i], child = new Node());
                        node = child;
                    }
                    node.Replacement = replacement;
                }
            }
            return root;
        }

        internal static string Convert(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            var root = Dictionary.Value;
            var result = new StringBuilder(input.Length);
            for (int i = 0; i < input.Length;)
            {
                var node = root;
                string replacement = null;
                int end = i;
                for (int j = i; j < input.Length && node.Children != null && node.Children.TryGetValue(input[j], out node); j++)
                {
                    if (node.Replacement != null) { replacement = node.Replacement; end = j + 1; }
                }
                if (replacement == null) { result.Append(input[i]); i++; }
                else { result.Append(replacement); i = end; }
            }
            return result.ToString();
        }
    }
}
