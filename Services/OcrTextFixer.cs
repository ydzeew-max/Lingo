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
        private static bool _isDictionaryLoaded = false;
        public static bool IsDictionaryLoaded => _isDictionaryLoaded;

        // Model numbers, versions, abbreviations and numeric designations must survive OCR cleanup.
        // Examples: mp3, 3D, 5G, x86, h264, A4, B2B, 4K, 2FA.
        private static readonly Regex IdentifierSuffix = new(
            @"^[A-Za-z]{1,8}\d{1,6}$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex IdentifierPrefix = new(
            @"^\d{1,6}[A-Za-z]{1,8}$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex IdentifierInfix = new(
            @"^[A-Za-z]{1,8}\d{1,2}[A-Za-z]{1,8}$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex WhitespaceRegex = new(@"[ \t]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex TokenizerRegex = new(@"[A-Za-z0-9_\.]+|[^A-Za-z0-9_\.\s]+|\s+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex AlphanumericRegex = new(@"[A-Za-z0-9]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex VersionRegex = new(@"^[vV]?\d+(\.\d+)+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        static OcrTextFixer()
        {
            // Pure lazy loading: dictionary words are verified on-demand via OfflineDictionaryService.
        }

        public static void EnsureDictionaryLoaded()
        {
            // Backward-compatible hook: dictionary words are loaded on-demand per language pair.
            _isDictionaryLoaded = true;
        }

        public static string FixOcrText(string? input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return string.Empty;

            // 1. Whitespace cleaning: trim and collapse multiple spaces/tabs into a single space
            string cleaned = WhitespaceRegex.Replace(input.Trim(), " ");

            // 2. Cyrillic check: if string contains Cyrillic letters, do NOT modify
            if (ContainsCyrillic(cleaned))
                return cleaned;

            // 3. Latin check: if string contains no Latin letters, do NOT modify
            if (!ContainsLatin(cleaned))
                return cleaned;

            // 4. Tokenize by words/alphanumeric, whitespace, and punctuation
            var tokens = TokenizerRegex.Matches(cleaned);
            var sb = new StringBuilder(cleaned.Length);

            foreach (Match tokenMatch in tokens)
            {
                string token = tokenMatch.Value;

                // Pass through whitespace or pure punctuation
                if (string.IsNullOrWhiteSpace(token) || !AlphanumericRegex.IsMatch(token))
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
            return VersionRegex.IsMatch(token);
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

            string fixedToken = new string(chars);
            if (string.Equals(fixedToken, token, StringComparison.Ordinal))
                return token;

            // Short alphanumeric tokens are almost always model numbers or abbreviations
            // (mp3, 3D, 5G, x86, A4, B2B, 4K, 2FA). Do not rewrite them heuristically.
            if (token.Length <= 3 && token.Any(char.IsDigit))
                return token;

            // If the corrected form is a real dictionary word, this is a genuine OCR
            // error (he11o -> hello, w0rld -> world, 5peak -> Speak).
            if (OfflineDictionaryService.IsKnownWord(fixedToken))
                return fixedToken;

            // Longer alphanumeric identifiers (h264, covid19) are preserved.
            if (LooksLikeAlphanumericIdentifier(token))
                return token;

            return fixedToken;
        }

        private static bool LooksLikeAlphanumericIdentifier(string token)
        {
            return IdentifierSuffix.IsMatch(token) ||
                   IdentifierPrefix.IsMatch(token) ||
                   IdentifierInfix.IsMatch(token);
        }
    }
}
