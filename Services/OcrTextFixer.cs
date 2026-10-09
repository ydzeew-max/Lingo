using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lingo.Services
{
    public static class OcrTextFixer
    {
        private static readonly HashSet<string> DictionaryWords = new(StringComparer.OrdinalIgnoreCase);
        private static bool _isDictionaryLoaded = false;
        private static readonly object LockObj = new();

        static OcrTextFixer()
        {
            EnsureDictionaryLoaded();
        }

        public static void EnsureDictionaryLoaded()
        {
            if (_isDictionaryLoaded) return;

            lock (LockObj)
            {
                if (_isDictionaryLoaded) return;

                try
                {
                    // 1. Load from embedded project resources
                    var asm = typeof(OcrTextFixer).Assembly;
                    foreach (var resourceName in asm.GetManifestResourceNames())
                    {
                        if (resourceName.Contains(".Dictionaries.", StringComparison.OrdinalIgnoreCase) &&
                            resourceName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                using var stream = asm.GetManifestResourceStream(resourceName);
                                if (stream != null)
                                {
                                    var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
                                    if (dict != null)
                                    {
                                        foreach (var key in dict.Keys)
                                        {
                                            if (!string.IsNullOrWhiteSpace(key) && !key.Contains(' '))
                                            {
                                                DictionaryWords.Add(key.Trim());
                                            }
                                        }
                                    }
                                }
                            }
                            catch { }
                        }
                    }

                    // 2. Load from project file system directories
                    var dirs = GetDictionaryDirectories();
                    foreach (var dir in dirs)
                    {
                        if (!Directory.Exists(dir)) continue;

                        var files = Directory.GetFiles(dir, "*.json");
                        foreach (var file in files)
                        {
                            try
                            {
                                using var stream = File.OpenRead(file);
                                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
                                if (dict != null)
                                {
                                    foreach (var key in dict.Keys)
                                    {
                                        if (!string.IsNullOrWhiteSpace(key) && !key.Contains(' '))
                                        {
                                            DictionaryWords.Add(key.Trim());
                                        }
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }

                _isDictionaryLoaded = true;
            }
        }

        private static List<string> GetDictionaryDirectories()
        {
            var list = new List<string>();

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string appDictDir = Path.Combine(baseDir, "Dictionaries");
            if (Directory.Exists(appDictDir)) list.Add(appDictDir);
            if (Directory.Exists(baseDir) && !list.Contains(baseDir)) list.Add(baseDir);

            string curDir = Directory.GetCurrentDirectory();
            string curDictDir = Path.Combine(curDir, "Dictionaries");
            if (Directory.Exists(curDictDir)) list.Add(curDictDir);

            return list;
        }

        public static string FixOcrText(string? input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return string.Empty;

            // 1. Whitespace cleaning: trim and collapse multiple spaces/tabs into a single space
            string cleaned = Regex.Replace(input.Trim(), @"[ \t]+", " ");

            // 2. Cyrillic check: if string contains Cyrillic letters, do NOT modify
            if (ContainsCyrillic(cleaned))
                return cleaned;

            // 3. Latin check: if string contains no Latin letters, do NOT modify
            if (!ContainsLatin(cleaned))
                return cleaned;

            // 4. Tokenize by words/alphanumeric, whitespace, and punctuation
            var tokens = Regex.Matches(cleaned, @"[A-Za-z0-9_\.]+|[^A-Za-z0-9_\.\s]+|\s+");
            var sb = new StringBuilder();

            foreach (Match tokenMatch in tokens)
            {
                string token = tokenMatch.Value;

                // Pass through whitespace or pure punctuation
                if (string.IsNullOrWhiteSpace(token) || !Regex.IsMatch(token, @"[A-Za-z0-9]"))
                {
                    sb.Append(token);
                    continue;
                }

                // Skip version tokens like "v1.2", "v2.0.1", "1.2.3"
                if (IsVersionToken(token))
                {
                    sb.Append(token);
                    continue;
                }

                // Skip pure numbers like "2024", "3", "100"
                if (IsPureDigits(token))
                {
                    sb.Append(token);
                    continue;
                }

                // Universal morphological / Leet word fixer
                string fixedToken = FixWordToken(token);
                sb.Append(fixedToken);
            }

            return sb.ToString();
        }

        private static bool ContainsCyrillic(string s)
        {
            foreach (char c in s)
            {
                if ((c >= 'а' && c <= 'я') || (c >= 'А' && c <= 'Я') || c == 'ё' || c == 'Ё')
                    return true;
            }
            return false;
        }

        private static bool ContainsLatin(string s)
        {
            foreach (char c in s)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                    return true;
            }
            return false;
        }

        private static bool IsVersionToken(string token)
        {
            return Regex.IsMatch(token, @"^[vV]?\d+(\.\d+)+$");
        }

        private static bool IsPureDigits(string token)
        {
            foreach (char c in token)
            {
                if (!char.IsDigit(c))
                    return false;
            }
            return token.Length > 0;
        }

        private static string FixWordToken(string token)
        {
            // If token has no digits, nothing to fix
            if (!token.Any(char.IsDigit))
                return token;

            // Must contain at least one letter to be a word
            if (!token.Any(char.IsLetter))
                return token;

            bool isAllUpper = token.Length > 1 && token.All(c => !char.IsLetter(c) || char.IsUpper(c));
            bool isFirstUpper = char.IsUpper(token[0]) || token[0] == '0' || token[0] == '5' || token[0] == '1' || token[0] == '8';

            char[] chars = token.ToCharArray();

            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (!char.IsDigit(c)) continue;

                if (c == '0')
                {
                    chars[i] = (i == 0 && (isAllUpper || isFirstUpper)) ? 'O' : (isAllUpper ? 'O' : 'o');
                }
                else if (c == '1')
                {
                    bool isAfterV = (i > 0 && (chars[i - 1] == 'v' || chars[i - 1] == 'V'));
                    bool isBeforeEw = (i < chars.Length - 2 && char.ToLowerInvariant(chars[i + 1]) == 'e' && char.ToLowerInvariant(chars[i + 2]) == 'w');
                    bool isBetweenDandE = (i > 0 && char.ToLowerInvariant(chars[i - 1]) == 'd' && i < chars.Length - 1 && char.ToLowerInvariant(chars[i + 1]) == 'e');
                    bool isBeforeL = (i < chars.Length - 1 && (chars[i + 1] == 'l' || chars[i + 1] == 'L'));

                    if (isAfterV || isBeforeEw || isBetweenDandE || isBeforeL)
                    {
                        chars[i] = isAllUpper ? 'I' : 'i';
                    }
                    else if (i == 0)
                    {
                        chars[i] = isAllUpper ? 'L' : (isFirstUpper ? 'L' : 'l');
                    }
                    else
                    {
                        chars[i] = isAllUpper ? 'L' : 'l';
                    }
                }
                else if (c == '5')
                {
                    chars[i] = (i == 0 && (isAllUpper || isFirstUpper)) ? 'S' : (isAllUpper ? 'S' : 's');
                }
                else if (c == '8')
                {
                    chars[i] = (i == 0 && (isAllUpper || isFirstUpper)) ? 'B' : (isAllUpper ? 'B' : 'b');
                }
                else if (c == '3')
                {
                    chars[i] = (i == 0 && (isAllUpper || isFirstUpper)) ? 'E' : (isAllUpper ? 'E' : 'e');
                }
                else if (c == '4')
                {
                    chars[i] = (i == 0 && (isAllUpper || isFirstUpper)) ? 'A' : (isAllUpper ? 'A' : 'a');
                }
            }

            return new string(chars);
        }
    }
}
