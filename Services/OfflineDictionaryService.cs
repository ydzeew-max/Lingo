using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace Lingo.Services
{
    public class OfflineDictionaryService
    {
        private static readonly ConcurrentDictionary<string, CompactDictionary> CachedDictionaries = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Dictionary<string, string>> CachedExactDictionaries = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> LruKeys = new();
        private static readonly object LockObj = new();
        private static readonly CompactDictionary EmptyDictionary = new();

        private const int MaxCachedDictionaries = 6;
        private const int MaxCachedEntries = 460_000;
        private const int MaxPivotDepth = 4;

        private static readonly Regex TokenizerRegex = new(
            @"[\p{L}\p{M}\p{N}]+(?:['’\-][\p{L}\p{M}\p{N}]+)*|[^\p{L}\p{M}\p{N}]+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private enum DictionaryLoadResult
        {
            NotFound,
            Loaded,
            Error
        }

        // Keyboard layout mappings for QWERTY <-> ЙЦУКЕН (Russian/Ukrainian/English typos)
        private static readonly Dictionary<char, char> EnToRuLayout = new();
        private static readonly Dictionary<char, char> RuToEnLayout = new();

        // Common high-frequency English contractions fallback mapping
        private static readonly Dictionary<string, string> CommonContractions = new(StringComparer.OrdinalIgnoreCase)
        {
            { "don't", "не" },
            { "doesn't", "не" },
            { "didn't", "не" },
            { "won't", "не будет" },
            { "can't", "не может" },
            { "cannot", "не может" },
            { "couldn't", "не мог" },
            { "shouldn't", "не следует" },
            { "wouldn't", "не стал бы" },
            { "isn't", "не" },
            { "aren't", "не" },
            { "wasn't", "не был" },
            { "weren't", "не были" },
            { "haven't", "не" },
            { "hasn't", "не" },
            { "hadn't", "не" },
            { "i'm", "я" },
            { "you're", "ты" },
            { "he's", "он" },
            { "she's", "она" },
            { "it's", "это" },
            { "we're", "мы" },
            { "they're", "они" },
            { "i've", "у меня есть" },
            { "you've", "у тебя есть" },
            { "we've", "у нас есть" },
            { "they've", "у них есть" },
            { "i'll", "я буду" },
            { "you'll", "ты будешь" },
            { "he'll", "он будет" },
            { "she'll", "она будет" },
            { "we'll", "мы будем" },
            { "they'll", "они будут" },
            { "i'd", "я бы" },
            { "you'd", "ты бы" },
            { "he'd", "он бы" },
            { "she'd", "она бы" },
            { "we'd", "мы бы" },
            { "they'd", "они бы" },
            { "let's", "давай" }
        };

        private static readonly (string end, string rep)[] RuStemRules =
        {
            ("у", "а"), ("ю", "я"), ("ой", "а"), ("ей", "я"), ("е", "а"), ("е", "о"),
            ("ами", "а"), ("ями", "я"), ("ах", "а"), ("ях", "я"), ("ам", "а"), ("ям", "я"),
            ("ов", ""), ("ев", ""), ("ом", ""), ("ем", ""),
            ("а", "о"), ("я", "е"), ("ом", "о"), ("ем", "е"),
            ("ы", "а"), ("и", "а"), ("и", "ь"),
            ("ая", "ый"), ("яя", "ий"), ("ое", "ый"), ("ее", "ий"), ("ые", "ый"), ("ие", "ий"),
            ("ого", "ый"), ("его", "ий"), ("ому", "ый"), ("ему", "ий"), ("ую", "ый"),
            ("ал", "ать"), ("ала", "ать"), ("али", "ать"), ("ил", "ить"), ("ила", "ить"), ("или", "ить"),
            ("ел", "еть"), ("ела", "еть"), ("ели", "еть")
        };

        private static readonly string[] GermanStemEndings = {
            "ungen", "ung", "lich", "keit", "heit", "isch", "end", "en", "er", "es", "te"
        };

        private static readonly string[] RomanceStemEndings = {
            "mente", "ción", "zione", "ando", "endo", "ados", "adas", "ades", "ant", "ment", "ante"
        };

        static OfflineDictionaryService()
        {
            string enChars = "`qwertyuiop[]asdfghjkl;'zxcvbnm,./~QWERTYUIOP{}ASDFGHJKL:\"ZXCVBNM<>?";
            string ruChars = "ёйцукенгшщзхъфывапролджэячсмитьбю.ЁЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮ,";

            for (int i = 0; i < Math.Min(enChars.Length, ruChars.Length); i++)
            {
                EnToRuLayout[enChars[i]] = ruChars[i];
                RuToEnLayout[ruChars[i]] = enChars[i];
            }
        }

        public OfflineDictionaryService()
        {
            // Pure lazy loading: individual dictionaries are loaded on-demand
        }

        public static void ClearCache()
        {
            lock (LockObj)
            {
                CachedDictionaries.Clear();
                CachedExactDictionaries.Clear();
                LruKeys.Clear();
            }
        }

        private static void TouchLru(string key, CompactDictionary? dict)
        {
            if (dict == null || dict.Count == 0)
                return;

            lock (LockObj)
            {
                LruKeys.Remove(key);
                LruKeys.Add(key);

                int totalEntries = 0;
                for (int i = 0; i < LruKeys.Count; i++)
                {
                    if (CachedDictionaries.TryGetValue(LruKeys[i], out var d))
                        totalEntries += d.Count;
                }

                // Evict oldest dictionaries if exceeding count or entry budget (keep at least the newest 1)
                while (LruKeys.Count > 1 && (LruKeys.Count > MaxCachedDictionaries || totalEntries > MaxCachedEntries))
                {
                    string evict = LruKeys[0];
                    LruKeys.RemoveAt(0);
                    if (CachedDictionaries.TryRemove(evict, out var removed))
                        totalEntries -= removed.Count;
                    CachedExactDictionaries.TryRemove(evict, out _);
                }
            }
        }

        private static List<string> GetDictionaryDirectories()
        {
            var list = new List<string>(2);

            string appDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Dictionaries");
            if (Directory.Exists(appDir))
                list.Add(appDir);

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (Directory.Exists(baseDir) && !list.Contains(baseDir))
                list.Add(baseDir);

            return list;
        }

        private static DictionaryLoadResult LoadSingleEmbeddedDictionary(string pairKey)
        {
            try
            {
                var asm = typeof(OfflineDictionaryService).Assembly;
                string gzSuffix = $".Dictionaries.{pairKey}.json.gz";
                string jsonSuffix = $".Dictionaries.{pairKey}.json";
                string? matchedGz = null;
                string? matchedJson = null;

                foreach (var resourceName in asm.GetManifestResourceNames())
                {
                    if (resourceName.EndsWith(gzSuffix, StringComparison.OrdinalIgnoreCase) ||
                        resourceName.Equals($"Dictionaries.{pairKey}.json.gz", StringComparison.OrdinalIgnoreCase))
                    {
                        matchedGz = resourceName;
                        break;
                    }
                    if (matchedJson == null &&
                        (resourceName.EndsWith(jsonSuffix, StringComparison.OrdinalIgnoreCase) ||
                         resourceName.Equals($"Dictionaries.{pairKey}.json", StringComparison.OrdinalIgnoreCase)))
                    {
                        matchedJson = resourceName;
                    }
                }

                string? resourceToLoad = matchedGz ?? matchedJson;
                if (resourceToLoad == null)
                    return DictionaryLoadResult.NotFound;

                using var rawStream = asm.GetManifestResourceStream(resourceToLoad);
                if (rawStream == null)
                {
                    Log($"[OfflineDictionary] Embedded resource '{resourceToLoad}' for pair '{pairKey}' could not be opened.");
                    return DictionaryLoadResult.Error;
                }

                bool isGzip = matchedGz != null;
                int estimatedCapacity = isGzip
                    ? (int)Math.Min(500_000, Math.Max(64, rawStream.Length / 10))
                    : (int)Math.Min(500_000, Math.Max(64, rawStream.Length / 40));

                using Stream readStream = isGzip
                    ? new GZipStream(rawStream, CompressionMode.Decompress)
                    : rawStream;

                var (dict, exactOverrides) = StreamLoadCompactDictionary(readStream, pairKey, resourceToLoad, estimatedCapacity);
                StoreLoadedDictionary(pairKey, dict, exactOverrides);
                return DictionaryLoadResult.Loaded;
            }
            catch (Exception ex)
            {
                Log($"[OfflineDictionary] Failed to load embedded dictionary '{pairKey}': {ex.GetType().Name}: {ex.Message}");
                return DictionaryLoadResult.Error;
            }
        }

        private static DictionaryLoadResult LoadSingleDictionaryFile(string filePath, string pairKey)
        {
            try
            {
                using var stream = File.OpenRead(filePath);
                int estimatedCapacity = (int)Math.Min(500_000, Math.Max(64, stream.Length / 40));
                var (dict, exactOverrides) = StreamLoadCompactDictionary(stream, pairKey, filePath, estimatedCapacity);
                StoreLoadedDictionary(pairKey, dict, exactOverrides);
                return DictionaryLoadResult.Loaded;
            }
            catch (Exception ex)
            {
                Log($"[OfflineDictionary] Failed to load dictionary file '{filePath}' for pair '{pairKey}': {ex.GetType().Name}: {ex.Message}");
                return DictionaryLoadResult.Error;
            }
        }

        private static void StoreLoadedDictionary(string pairKey, CompactDictionary dict, Dictionary<string, string>? exactOverrides)
        {
            CachedDictionaries[pairKey] = dict;
            if (exactOverrides != null && exactOverrides.Count > 0)
                CachedExactDictionaries[pairKey] = exactOverrides;
            else
                CachedExactDictionaries.TryRemove(pairKey, out _);

            TouchLru(pairKey, dict);
        }

        private static (CompactDictionary dict, Dictionary<string, string>? exactOverrides)
            StreamLoadCompactDictionary(Stream stream, string pairKey, string source, int estimatedCapacity)
        {
            var dict = new CompactDictionary(estimatedCapacity);
            Dictionary<string, string>? exactOverrides = null;
            int collisionCount = 0;

            const int ReadBufferSize = 65536; // < 85 KB LOH threshold
            byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
            byte[] unescapeScratch = ArrayPool<byte>.Shared.Rent(4096);
            Span<byte> stressScratch = stackalloc byte[512];

            try
            {
                int bytesInBuffer = 0;
                bool isFinalBlock = false;
                var state = new JsonReaderState();

                string? pendingKeyStr = null;
                byte[]? pendingKeyBytes = ArrayPool<byte>.Shared.Rent(4096);
                int pendingKeyLen = 0;
                bool hasPendingKey = false;

                while (true)
                {
                    if (!isFinalBlock)
                    {
                        int read = stream.Read(buffer, bytesInBuffer, buffer.Length - bytesInBuffer);
                        if (read == 0)
                            isFinalBlock = true;
                        else
                            bytesInBuffer += read;
                    }

                    var reader = new Utf8JsonReader(buffer.AsSpan(0, bytesInBuffer), isFinalBlock, state);

                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.PropertyName)
                        {
                            ReadOnlySpan<byte> keySpan = GetTokenUtf8Bytes(ref reader, ref unescapeScratch, out _);
                            if (keySpan.Length > pendingKeyBytes.Length)
                            {
                                ArrayPool<byte>.Shared.Return(pendingKeyBytes);
                                pendingKeyBytes = ArrayPool<byte>.Shared.Rent(keySpan.Length);
                            }
                            keySpan.CopyTo(pendingKeyBytes);
                            pendingKeyLen = keySpan.Length;
                            hasPendingKey = true;
                            pendingKeyStr = null;
                        }
                        else if (reader.TokenType == JsonTokenType.String && hasPendingKey)
                        {
                            ReadOnlySpan<byte> keySpan = pendingKeyBytes.AsSpan(0, pendingKeyLen);
                            ReadOnlySpan<byte> valSpan = GetTokenUtf8Bytes(ref reader, ref unescapeScratch, out _);
                            hasPendingKey = false;

                            if (dict.AddOrDetectCollision(
                                keySpan,
                                valSpan,
                                out bool isCollision,
                                out string? existingKey,
                                out string? existingVal))
                            {
                                // Track exact-case variants if a case-insensitive collision with distinct translations occurred
                                if (isCollision && existingKey != null && existingVal != null)
                                {
                                    collisionCount++;
                                    exactOverrides ??= new Dictionary<string, string>(StringComparer.Ordinal);
                                    exactOverrides.TryAdd(existingKey, existingVal);

                                    pendingKeyStr ??= Encoding.UTF8.GetString(keySpan);
                                    string curValStr = Encoding.UTF8.GetString(valSpan);
                                    exactOverrides[pendingKeyStr] = curValStr;
                                }
                            }

                            // Pass-free inline indexing for keys containing combining acute/grave stress marks (0xCC 0x80 / 0xCC 0x81)
                            if (keySpan.IndexOf((byte)0xCC) >= 0)
                            {
                                byte[]? rentedStress = null;
                                Span<byte> strippedBuf = keySpan.Length <= stressScratch.Length
                                    ? stressScratch
                                    : (rentedStress = ArrayPool<byte>.Shared.Rent(keySpan.Length));
                                try
                                {
                                    int strippedLen = StripStressUtf8(keySpan, strippedBuf);
                                    if (strippedLen > 0 && strippedLen < keySpan.Length)
                                    {
                                        dict.TryAddIfAbsent(strippedBuf.Slice(0, strippedLen), valSpan);
                                    }
                                }
                                finally
                                {
                                    if (rentedStress != null)
                                        ArrayPool<byte>.Shared.Return(rentedStress);
                                }
                            }
                        }
                    }

                    state = reader.CurrentState;
                    int consumed = (int)reader.BytesConsumed;
                    int remaining = bytesInBuffer - consumed;

                    if (remaining > 0 && consumed > 0)
                    {
                        Buffer.BlockCopy(buffer, consumed, buffer, 0, remaining);
                    }
                    bytesInBuffer = remaining;

                    if (bytesInBuffer == buffer.Length && !isFinalBlock)
                    {
                        // Grow buffer only if a single JSON token exceeds 64 KB
                        byte[] larger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                        Buffer.BlockCopy(buffer, 0, larger, 0, bytesInBuffer);
                        ArrayPool<byte>.Shared.Return(buffer);
                        buffer = larger;
                    }

                    if (isFinalBlock && bytesInBuffer == 0)
                        break;
                    if (isFinalBlock && consumed == 0)
                        break;
                }

                if (pendingKeyBytes != null)
                    ArrayPool<byte>.Shared.Return(pendingKeyBytes);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                ArrayPool<byte>.Shared.Return(unescapeScratch);
            }

            dict.TrimExcess();

            if (collisionCount > 0)
            {
                Log($"[OfflineDictionary] '{pairKey}': {collisionCount} collision(s); " +
                    $"caseInsensitiveKeys={dict.Count}, exactCaseOverrides={exactOverrides?.Count ?? 0}.");
            }

            return (dict, exactOverrides);
        }

        private static ReadOnlySpan<byte> GetTokenUtf8Bytes(ref Utf8JsonReader reader, ref byte[] scratch, out bool usedScratch)
        {
            if (!reader.HasValueSequence && reader.ValueSpan.IndexOf((byte)'\\') < 0)
            {
                usedScratch = false;
                return reader.ValueSpan;
            }

            usedScratch = true;
            string unescaped = reader.GetString() ?? string.Empty;
            int maxBytes = Encoding.UTF8.GetMaxByteCount(unescaped.Length);
            if (maxBytes > scratch.Length)
            {
                ArrayPool<byte>.Shared.Return(scratch);
                scratch = ArrayPool<byte>.Shared.Rent(maxBytes);
            }
            int written = Encoding.UTF8.GetBytes(unescaped, scratch);
            return scratch.AsSpan(0, written);
        }

        private static int StripStressUtf8(ReadOnlySpan<byte> src, Span<byte> dst)
        {
            int w = 0;
            for (int i = 0; i < src.Length; i++)
            {
                byte b = src[i];
                if (b == 0xCC && i + 1 < src.Length && (src[i + 1] == 0x81 || src[i + 1] == 0x80))
                {
                    i++;
                    continue;
                }
                dst[w++] = b;
            }
            return w;
        }

        private static void Log(string message)
        {
            System.Diagnostics.Debug.WriteLine(message);
            System.Diagnostics.Trace.WriteLine(message);
        }

        public static string StripStress(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (text.IndexOf('\u0301') < 0 && text.IndexOf('\u0300') < 0) return text;
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c != '\u0301' && c != '\u0300')
                    sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool TryGetExactOverride(string pairKey, string key, out string value)
        {
            value = string.Empty;
            if (!CachedExactDictionaries.TryGetValue(pairKey, out var exact))
                return false;

            if (exact.TryGetValue(key, out var found))
            {
                value = found;
                return true;
            }

            string stripped = StripStress(key);
            if (!string.Equals(stripped, key, StringComparison.Ordinal) && exact.TryGetValue(stripped, out var foundStripped))
            {
                value = foundStripped;
                return true;
            }

            return false;
        }

        public string Translate(string text, string srcCode, string tgtCode)
        {
            return TranslateInternal(text, srcCode, tgtCode, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
        }

        private string TranslateInternal(string text, string srcCode, string tgtCode, HashSet<string> pivotChain, int depth)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            srcCode = NormalizeCode(srcCode);
            tgtCode = NormalizeCode(tgtCode);

            if (srcCode.Equals("auto", StringComparison.OrdinalIgnoreCase))
                return TranslateAuto(text, tgtCode, pivotChain, depth);

            if (tgtCode.Equals("auto", StringComparison.OrdinalIgnoreCase))
                tgtCode = "en";

            if (string.IsNullOrWhiteSpace(srcCode) || string.IsNullOrWhiteSpace(tgtCode))
                return text;

            if (srcCode.Equals(tgtCode, StringComparison.OrdinalIgnoreCase))
                return text;

            if (depth >= MaxPivotDepth)
            {
                Log($"[OfflineDictionary] Pivot depth limit ({MaxPivotDepth}) reached for '{srcCode}->{tgtCode}'.");
                return text;
            }

            string pairKey = $"{srcCode}_{tgtCode}".ToLowerInvariant();
            if (!pivotChain.Add(pairKey))
            {
                Log($"[OfflineDictionary] Pivot cycle detected at '{pairKey}'; returning original text.");
                return text;
            }

            try
            {
                var dict = GetOrLoadDictionary(srcCode, tgtCode);

                if (dict.Count > 0)
                {
                    string translated = TranslateWithDict(text, pairKey, dict, out bool matched);
                    if (matched)
                        return FormatFinalOutput(translated, tgtCode);
                }

                // Universal Pivot Translation (via English or Russian)
                if (!srcCode.Equals("en", StringComparison.OrdinalIgnoreCase) && !tgtCode.Equals("en", StringComparison.OrdinalIgnoreCase))
                {
                    string intermediateEn = TranslateInternal(text, srcCode, "en", pivotChain, depth + 1);
                    if (!string.IsNullOrWhiteSpace(intermediateEn) &&
                        !string.Equals(intermediateEn, text, StringComparison.Ordinal))
                    {
                        string finalResult = TranslateInternal(intermediateEn, "en", tgtCode, pivotChain, depth + 1);
                        if (!string.IsNullOrWhiteSpace(finalResult))
                            return FormatFinalOutput(finalResult, tgtCode);
                    }
                }

                if (!srcCode.Equals("ru", StringComparison.OrdinalIgnoreCase) && !tgtCode.Equals("ru", StringComparison.OrdinalIgnoreCase))
                {
                    string intermediateRu = TranslateInternal(text, srcCode, "ru", pivotChain, depth + 1);
                    if (!string.IsNullOrWhiteSpace(intermediateRu) &&
                        !string.Equals(intermediateRu, text, StringComparison.Ordinal))
                    {
                        string finalResult = TranslateInternal(intermediateRu, "ru", tgtCode, pivotChain, depth + 1);
                        if (!string.IsNullOrWhiteSpace(finalResult))
                            return FormatFinalOutput(finalResult, tgtCode);
                    }
                }

                return FormatFinalOutput(text, tgtCode);
            }
            finally
            {
                pivotChain.Remove(pairKey);
            }
        }

        private static string FormatFinalOutput(string result, string tgtCode)
        {
            if (string.IsNullOrEmpty(result)) return result;
            if (tgtCode.Equals("ru", StringComparison.OrdinalIgnoreCase) || tgtCode.Equals("uk", StringComparison.OrdinalIgnoreCase))
            {
                return StripStress(result);
            }
            return result;
        }

        private string TranslateAuto(string text, string tgtCode, HashSet<string> pivotChain, int depth)
        {
            var detection = LanguageDetector.Analyze(text);

            if (detection.IsReliable && LanguageDetector.IsSupportedCode(detection.Code))
            {
                return TranslateInternal(text, detection.Code, tgtCode, pivotChain, depth);
            }

            string target = NormalizeCode(tgtCode);
            if (target.Equals("auto", StringComparison.OrdinalIgnoreCase))
                target = "en";

            if (IsKnownWordInLanguage(text, target))
            {
                return text;
            }

            var candidates = new List<string>(4);
            if (detection.Candidates != null)
            {
                foreach (string candidate in detection.Candidates)
                {
                    if (candidates.Count >= 3)
                        break;
                    if (!LanguageDetector.IsSupportedCode(candidate))
                        continue;
                    if (candidates.Exists(c => c.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    candidates.Add(candidate);
                }
            }

            if (!candidates.Exists(c => c.Equals("en", StringComparison.OrdinalIgnoreCase)))
                candidates.Add("en");

            foreach (string candidate in candidates)
            {
                if (candidate.Equals(target, StringComparison.OrdinalIgnoreCase))
                    continue;

                string translated = TranslateInternal(text, candidate, target, pivotChain, depth);
                if (!string.IsNullOrWhiteSpace(translated) &&
                    !string.Equals(translated.Trim(), text.Trim(), StringComparison.Ordinal))
                {
                    return translated;
                }
            }

            return text;
        }

        private string TranslateWithDict(string text, string pairKey, CompactDictionary dict, out bool matched)
        {
            matched = false;
            string trimmed = text.Trim();
            string strippedInput = StripStress(trimmed);

            // 1. Direct full-text match O(1)
            if (TryGetExactOverride(pairKey, trimmed, out var exactFullMatch))
            {
                matched = true;
                return MatchCasing(text, exactFullMatch);
            }

            if (dict.TryGetValue(trimmed, out var fullMatch))
            {
                matched = true;
                return MatchCasing(text, fullMatch);
            }

            if (!string.Equals(strippedInput, trimmed, StringComparison.Ordinal) && dict.TryGetValue(strippedInput, out var strippedMatch))
            {
                matched = true;
                return MatchCasing(text, strippedMatch);
            }

            // 2. Keyboard layout converted full match (e.g. "ghbdtn" -> "привет")
            if (trimmed.Length >= 2 && ShouldTryLayoutConversion(trimmed, pairKey))
            {
                string layoutFixed = ConvertKeyboardLayout(trimmed);
                if (!layoutFixed.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    if (TryGetExactOverride(pairKey, layoutFixed, out var exactLayoutMatch))
                    {
                        matched = true;
                        return MatchCasing(text, exactLayoutMatch);
                    }

                    if (dict.TryGetValue(layoutFixed, out var layoutMatch))
                    {
                        matched = true;
                        return MatchCasing(text, layoutMatch);
                    }
                }
            }

            // 3. CJK greedy substring matcher for unspaced text (Chinese, Japanese, Korean)
            if (IsCjkText(trimmed) && (pairKey.StartsWith("ja_") || pairKey.StartsWith("zh_") || pairKey.StartsWith("ko_")))
            {
                string cjkResult = TranslateCjkGreedy(trimmed, dict, out bool cjkMatched);
                if (cjkMatched)
                {
                    matched = true;
                    return cjkResult;
                }
            }

            // 4. Smart Greedy N-Gram Multi-word Phrase Matcher
            return TranslateWithGreedyPhraseMatcher(text, pairKey, dict, out matched);
        }

        private static bool IsCjkText(string text)
        {
            foreach (char c in text)
            {
                if ((c >= 0x4E00 && c <= 0x9FFF) ||
                    (c >= 0x3040 && c <= 0x309F) ||
                    (c >= 0x30A0 && c <= 0x30FF) ||
                    (c >= 0x3400 && c <= 0x4DBF))
                {
                    return true;
                }
            }
            return false;
        }

        private string TranslateCjkGreedy(string text, CompactDictionary dict, out bool matched)
        {
            matched = false;
            var sb = new StringBuilder(text.Length * 2);
            int i = 0;

            while (i < text.Length)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c) || char.IsPunctuation(c))
                {
                    sb.Append(c);
                    i++;
                    continue;
                }

                bool found = false;
                int maxLen = Math.Min(8, text.Length - i);
                for (int len = maxLen; len >= 1; len--)
                {
                    if (dict.TryGetValue(text.AsSpan(i, len), out var tr))
                    {
                        if (sb.Length > 0 && !char.IsWhiteSpace(sb[sb.Length - 1]) && !char.IsPunctuation(sb[sb.Length - 1]))
                            sb.Append(' ');
                        sb.Append(tr);
                        matched = true;
                        i += len;
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    sb.Append(c);
                    i++;
                }
            }

            return sb.ToString();
        }

        private static bool ContainsSentenceBreak(string sep)
        {
            foreach (char c in sep)
            {
                if (c == '.' || c == '!' || c == '?' || c == ';' || c == '\n' || c == '\r')
                    return true;
            }
            return false;
        }

        private string TranslateWithGreedyPhraseMatcher(string text, string pairKey, CompactDictionary dict, out bool matched)
        {
            matched = false;

            var tokenMatches = TokenizerRegex.Matches(text);
            var tokens = new List<(string text, bool isWord)>(tokenMatches.Count);
            foreach (Match m in tokenMatches)
            {
                bool isWord = char.IsLetterOrDigit(m.Value[0]);
                tokens.Add((m.Value, isWord));
            }

            var result = new StringBuilder(text.Length + 16);
            var wordIndices = new List<int>(5);
            var phraseWords = new List<string>(5);
            int i = 0;

            while (i < tokens.Count)
            {
                if (!tokens[i].isWord)
                {
                    result.Append(tokens[i].text);
                    i++;
                    continue;
                }

                bool matchedPhrase = false;
                for (int phraseLen = 5; phraseLen >= 2; phraseLen--)
                {
                    wordIndices.Clear();
                    phraseWords.Clear();
                    bool brokeSentence = false;

                    for (int j = i; j < tokens.Count && wordIndices.Count < phraseLen; j++)
                    {
                        if (!tokens[j].isWord)
                        {
                            if (ContainsSentenceBreak(tokens[j].text))
                            {
                                brokeSentence = true;
                                break;
                            }
                            continue;
                        }

                        wordIndices.Add(j);
                        phraseWords.Add(StripStress(tokens[j].text.ToLowerInvariant()));
                    }

                    if (brokeSentence && wordIndices.Count < phraseLen)
                        continue;

                    if (wordIndices.Count == phraseLen)
                    {
                        string phrase = string.Join(" ", phraseWords);

                        if (dict.TryGetValue(phrase, out var phraseTranslation))
                        {
                            string origPhraseFirst = tokens[i].text;
                            result.Append(MatchCasing(origPhraseFirst, phraseTranslation));
                            i = wordIndices[wordIndices.Count - 1] + 1;
                            matchedPhrase = true;
                            matched = true;
                            break;
                        }

                        if (phrase.Length >= 3 && ShouldTryLayoutConversion(phrase, pairKey))
                        {
                            string layoutPhrase = ConvertKeyboardLayout(phrase);
                            if (!layoutPhrase.Equals(phrase, StringComparison.OrdinalIgnoreCase) && dict.TryGetValue(layoutPhrase, out var layoutPhraseTr))
                            {
                                string origPhraseFirst = tokens[i].text;
                                result.Append(MatchCasing(origPhraseFirst, layoutPhraseTr));
                                i = wordIndices[wordIndices.Count - 1] + 1;
                                matchedPhrase = true;
                                matched = true;
                                break;
                            }
                        }
                    }
                }

                if (matchedPhrase)
                    continue;

                string currentWord = tokens[i].text;
                string translatedWord = TranslateSingleWord(currentWord, pairKey, dict, out bool wordMatched);
                if (wordMatched)
                    matched = true;

                if (string.IsNullOrEmpty(translatedWord))
                {
                    i++;
                    if (i < tokens.Count && !tokens[i].isWord && tokens[i].text == " ")
                        i++;
                    continue;
                }

                result.Append(translatedWord);
                i++;
            }

            return result.ToString();
        }

        private static ReadOnlySpan<char> GetSourceLangSpan(string pairKey)
        {
            int idx = pairKey.IndexOf('_');
            return idx > 0 ? pairKey.AsSpan(0, idx) : pairKey.AsSpan();
        }

        private static ReadOnlySpan<char> GetTargetLangSpan(string pairKey)
        {
            int idx = pairKey.IndexOf('_');
            return idx >= 0 && idx + 1 < pairKey.Length ? pairKey.AsSpan(idx + 1) : ReadOnlySpan<char>.Empty;
        }

        private static bool ShouldTryLayoutConversion(string text, string pairKey)
        {
            var src = GetSourceLangSpan(pairKey);
            bool hasCyrillic = false;
            bool hasLatin = false;
            foreach (char c in text)
            {
                if ((c >= 'а' && c <= 'я') || (c >= 'А' && c <= 'Я') || c == 'ё' || c == 'Ё')
                    hasCyrillic = true;
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                    hasLatin = true;
            }

            if (src.Equals("ru", StringComparison.Ordinal) || src.Equals("uk", StringComparison.Ordinal))
                return hasLatin && !hasCyrillic;

            if (src.Equals("en", StringComparison.Ordinal) || src.Equals("de", StringComparison.Ordinal) ||
                src.Equals("fr", StringComparison.Ordinal) || src.Equals("es", StringComparison.Ordinal) ||
                src.Equals("it", StringComparison.Ordinal) || src.Equals("nl", StringComparison.Ordinal) ||
                src.Equals("pl", StringComparison.Ordinal) || src.Equals("pt", StringComparison.Ordinal) ||
                src.Equals("tr", StringComparison.Ordinal))
                return hasCyrillic && !hasLatin;

            return false;
        }

        private string TranslateSingleWord(string word, string pairKey, CompactDictionary dict, out bool matched)
        {
            matched = false;
            string cleanWord = StripStress(word);
            string lower = cleanWord.ToLowerInvariant();

            // 1. Exact match O(1)
            if (TryGetExactOverride(pairKey, word, out var exactWord))
            {
                matched = true;
                return MatchCasing(word, exactWord);
            }

            if (TryGetExactOverride(pairKey, cleanWord, out var exactCleanWord))
            {
                matched = true;
                return MatchCasing(word, exactCleanWord);
            }

            if (TryGetExactOverride(pairKey, lower, out var exactLower))
            {
                matched = true;
                return MatchCasing(word, exactLower);
            }

            if (dict.TryGetValue(lower, out var exact))
            {
                matched = true;
                return MatchCasing(word, exact);
            }

            // 2. Common English Contractions Fallback
            if (pairKey.EndsWith("_ru", StringComparison.Ordinal) && CommonContractions.TryGetValue(lower, out var contractionVal))
            {
                matched = true;
                return MatchCasing(word, contractionVal);
            }

            // 3. Hyphenated compound word fallback
            if (lower.Contains('-'))
            {
                string[] parts = lower.Split('-');
                var sbHyphen = new StringBuilder();
                bool anyPartMatched = false;
                for (int p = 0; p < parts.Length; p++)
                {
                    if (p > 0) sbHyphen.Append('-');
                    string pTr = TranslateSingleWord(parts[p], pairKey, dict, out bool pMatched);
                    if (pMatched) anyPartMatched = true;
                    sbHyphen.Append(pTr);
                }
                if (anyPartMatched)
                {
                    matched = true;
                    return MatchCasing(word, sbHyphen.ToString());
                }
            }

            // 4. Keyboard layout converted match
            if (lower.Length >= 2 && ShouldTryLayoutConversion(lower, pairKey))
            {
                string layoutFixed = ConvertKeyboardLayout(lower);
                if (!layoutFixed.Equals(lower, StringComparison.OrdinalIgnoreCase))
                {
                    if (TryGetExactOverride(pairKey, layoutFixed, out var exactLayoutVal))
                    {
                        matched = true;
                        return MatchCasing(word, exactLayoutVal);
                    }

                    if (dict.TryGetValue(layoutFixed, out var layoutVal))
                    {
                        matched = true;
                        return MatchCasing(word, layoutVal);
                    }

                    string? layoutStem = TryLemmatizedMatch(layoutFixed, pairKey, dict);
                    if (layoutStem != null)
                    {
                        matched = true;
                        return MatchCasing(word, layoutStem);
                    }
                }
            }

            // 5. Smart Lemmatization match
            string? lemmatizedMatch = TryLemmatizedMatch(lower, pairKey, dict);
            if (lemmatizedMatch != null)
            {
                matched = true;
                return MatchCasing(word, lemmatizedMatch);
            }

            // 6. Accent/Diacritics normalized match
            string normalizedDiacritics = RemoveDiacritics(lower);
            if (!normalizedDiacritics.Equals(lower, StringComparison.OrdinalIgnoreCase))
            {
                if (dict.TryGetValue(normalizedDiacritics, out var diaVal))
                {
                    matched = true;
                    return MatchCasing(word, diaVal);
                }
            }

            // 7. Cross-Pivot lookup for single word if not in direct dictionary
            var srcSpan = GetSourceLangSpan(pairKey);
            var tgtSpan = GetTargetLangSpan(pairKey);
            if (!srcSpan.IsEmpty && !tgtSpan.IsEmpty)
            {
                string src = srcSpan.ToString();
                string tgt = tgtSpan.ToString();
                if (!src.Equals("en", StringComparison.OrdinalIgnoreCase) && !tgt.Equals("en", StringComparison.OrdinalIgnoreCase))
                {
                    var srcEn = GetOrLoadDictionary(src, "en");
                    var enTgt = GetOrLoadDictionary("en", tgt);
                    if (srcEn.TryGetValue(lower, out var enMid) && enTgt.TryGetValue(StripStress(enMid.ToLowerInvariant()), out var finalTgt))
                    {
                        matched = true;
                        return MatchCasing(word, finalTgt);
                    }
                }
                if (!src.Equals("ru", StringComparison.OrdinalIgnoreCase) && !tgt.Equals("ru", StringComparison.OrdinalIgnoreCase))
                {
                    var srcRu = GetOrLoadDictionary(src, "ru");
                    var ruTgt = GetOrLoadDictionary("ru", tgt);
                    if (srcRu.TryGetValue(lower, out var ruMid) && ruTgt.TryGetValue(StripStress(ruMid.ToLowerInvariant()), out var finalTgt))
                    {
                        matched = true;
                        return MatchCasing(word, finalTgt);
                    }
                }
            }

            return word;
        }

        private static string ConvertKeyboardLayout(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sb = new StringBuilder(text.Length);
            bool convertedAny = false;

            foreach (char c in text)
            {
                if (EnToRuLayout.TryGetValue(c, out var ruChar))
                {
                    sb.Append(ruChar);
                    convertedAny = true;
                }
                else if (RuToEnLayout.TryGetValue(c, out var enChar))
                {
                    sb.Append(enChar);
                    convertedAny = true;
                }
                else
                {
                    sb.Append(c);
                }
            }

            return convertedAny ? sb.ToString() : text;
        }

        private static string RemoveDiacritics(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var normalizedString = text.Normalize(NormalizationForm.FormD);
            var stringBuilder = new StringBuilder(normalizedString.Length);

            foreach (var c in normalizedString)
            {
                var unicodeCategory = CharUnicodeInfo.GetUnicodeCategory(c);
                if (unicodeCategory != UnicodeCategory.NonSpacingMark)
                {
                    stringBuilder.Append(c);
                }
            }

            return stringBuilder.ToString().Normalize(NormalizationForm.FormC);
        }

        private string? TryLemmatizedMatch(string word, string pairKey, CompactDictionary dict)
        {
            var src = GetSourceLangSpan(pairKey);

            if (src.Equals("ru", StringComparison.Ordinal) || src.Equals("uk", StringComparison.Ordinal))
            {
                foreach (var (end, rep) in RuStemRules)
                {
                    if (word.EndsWith(end, StringComparison.OrdinalIgnoreCase) && word.Length > end.Length + 2)
                    {
                        string candidate = string.Concat(word.AsSpan(0, word.Length - end.Length), rep);
                        if (dict.TryGetValue(candidate, out var tr))
                            return tr;
                        if (!string.IsNullOrEmpty(rep))
                        {
                            if (dict.TryGetValue(word.AsSpan(0, word.Length - end.Length), out var stemTr))
                                return stemTr;
                        }
                    }
                }
                return null;
            }

            if (src.Equals("en", StringComparison.Ordinal))
            {
                if (word.EndsWith("ies", StringComparison.OrdinalIgnoreCase) && word.Length > 4)
                {
                    string cand = string.Concat(word.AsSpan(0, word.Length - 3), "y");
                    if (dict.TryGetValue(cand, out var tr)) return tr;
                }
                if (word.EndsWith("es", StringComparison.OrdinalIgnoreCase) && word.Length > 3)
                {
                    if (dict.TryGetValue(word.AsSpan(0, word.Length - 2), out var tr)) return tr;
                    if (dict.TryGetValue(word.AsSpan(0, word.Length - 1), out tr)) return tr;
                }
                if (word.EndsWith("s", StringComparison.OrdinalIgnoreCase) &&
                    !word.EndsWith("ss", StringComparison.OrdinalIgnoreCase) &&
                    !word.EndsWith("us", StringComparison.OrdinalIgnoreCase) &&
                    !word.EndsWith("is", StringComparison.OrdinalIgnoreCase) &&
                    !word.EndsWith("as", StringComparison.OrdinalIgnoreCase) &&
                    word.Length > 3)
                {
                    if (dict.TryGetValue(word.AsSpan(0, word.Length - 1), out var tr)) return tr;
                }
                if (word.EndsWith("ing", StringComparison.OrdinalIgnoreCase) && word.Length > 4)
                {
                    if (dict.TryGetValue(word.AsSpan(0, word.Length - 3), out var tr)) return tr;
                    string cand = string.Concat(word.AsSpan(0, word.Length - 3), "e");
                    if (dict.TryGetValue(cand, out tr)) return tr;
                }
                if (word.EndsWith("ed", StringComparison.OrdinalIgnoreCase) && word.Length > 3)
                {
                    if (dict.TryGetValue(word.AsSpan(0, word.Length - 2), out var tr)) return tr;
                    if (dict.TryGetValue(word.AsSpan(0, word.Length - 1), out tr)) return tr;
                }
                if (word.EndsWith("ly", StringComparison.OrdinalIgnoreCase) && word.Length > 3)
                {
                    if (dict.TryGetValue(word.AsSpan(0, word.Length - 2), out var tr)) return tr;
                }
                return null;
            }

            if (src.Equals("de", StringComparison.Ordinal))
            {
                foreach (var end in GermanStemEndings)
                {
                    if (word.EndsWith(end, StringComparison.OrdinalIgnoreCase) && word.Length - end.Length >= 3)
                    {
                        if (dict.TryGetValue(word.AsSpan(0, word.Length - end.Length), out var val))
                            return val;
                    }
                }
                return null;
            }

            if (src.Equals("es", StringComparison.Ordinal) || src.Equals("it", StringComparison.Ordinal) ||
                src.Equals("fr", StringComparison.Ordinal) || src.Equals("pt", StringComparison.Ordinal))
            {
                foreach (var end in RomanceStemEndings)
                {
                    if (word.EndsWith(end, StringComparison.OrdinalIgnoreCase) && word.Length - end.Length >= 3)
                    {
                        if (dict.TryGetValue(word.AsSpan(0, word.Length - end.Length), out var val))
                            return val;
                    }
                }
                return null;
            }

            return null;
        }

        public static int CalculateDamerauLevenshtein(ReadOnlySpan<char> s, ReadOnlySpan<char> t)
        {
            if (s.IsEmpty) return t.Length;
            if (t.IsEmpty) return s.Length;

            int n = s.Length;
            int m = t.Length;
            int stride = m + 1;
            int totalCells = (n + 1) * stride;

            Span<int> d = totalCells <= 1024 ? stackalloc int[totalCells] : new int[totalCells];

            for (int i = 0; i <= n; i++) d[i * stride] = i;
            for (int j = 0; j <= m; j++) d[j] = j;

            for (int i = 1; i <= n; i++)
            {
                for (int j = 1; j <= m; j++)
                {
                    int cost = (t[j - 1] == s[i - 1]) ? 0 : 1;

                    int val = Math.Min(
                        Math.Min(d[(i - 1) * stride + j] + 1, d[i * stride + (j - 1)] + 1),
                        d[(i - 1) * stride + (j - 1)] + cost
                    );

                    if (i > 1 && j > 1 && s[i - 1] == t[j - 2] && s[i - 2] == t[j - 1])
                    {
                        val = Math.Min(val, d[(i - 2) * stride + (j - 2)] + cost);
                    }

                    d[i * stride + j] = val;
                }
            }

            return d[n * stride + m];
        }

        public static int CalculateDamerauLevenshtein(string s, string t) =>
            CalculateDamerauLevenshtein(s.AsSpan(), t.AsSpan());

        private static string MatchCasing(string original, string translation)
        {
            if (string.IsNullOrEmpty(original) || string.IsNullOrEmpty(translation))
                return translation;

            bool hasLower = false;
            bool hasUpper = false;
            foreach (char c in original)
            {
                if (char.IsLower(c)) hasLower = true;
                else if (char.IsUpper(c)) hasUpper = true;
            }

            if (original.Length > 1 && hasUpper && !hasLower)
            {
                return translation.ToUpperInvariant();
            }

            if (char.IsUpper(original[0]))
            {
                if (translation.Length == 1)
                    return translation.ToUpperInvariant();
                return char.ToUpperInvariant(translation[0]) + translation.Substring(1);
            }

            return translation;
        }

        private static string NormalizeCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "en";
            string clean = code.ToLowerInvariant().Trim();
            if (clean.Contains('-')) clean = clean.Split('-')[0];
            if (clean.Contains('_')) clean = clean.Split('_')[0];
            return clean;
        }

        internal static CompactDictionary GetOrLoadDictionary(string src, string tgt)
        {
            string pairKey = $"{src}_{tgt}".ToLowerInvariant();
            if (CachedDictionaries.TryGetValue(pairKey, out var cached))
            {
                if (cached.Count > 0)
                    TouchLru(pairKey, cached);
                return cached;
            }

            lock (LockObj)
            {
                if (CachedDictionaries.TryGetValue(pairKey, out var again))
                {
                    if (again.Count > 0)
                        TouchLru(pairKey, again);
                    return again;
                }

                bool loadError = false;

                var embeddedResult = LoadSingleEmbeddedDictionary(pairKey);
                if (embeddedResult == DictionaryLoadResult.Loaded &&
                    CachedDictionaries.TryGetValue(pairKey, out var embeddedLoaded))
                    return embeddedLoaded;
                if (embeddedResult == DictionaryLoadResult.Error)
                    loadError = true;

                foreach (var dir in GetDictionaryDirectories())
                {
                    string targetFile = Path.Combine(dir, $"{pairKey}.json");
                    if (!File.Exists(targetFile))
                        continue;

                    var fileResult = LoadSingleDictionaryFile(targetFile, pairKey);
                    if (fileResult == DictionaryLoadResult.Loaded &&
                        CachedDictionaries.TryGetValue(pairKey, out var newlyLoaded))
                        return newlyLoaded;
                    if (fileResult == DictionaryLoadResult.Error)
                        loadError = true;
                }

                if (loadError)
                {
                    Log($"[OfflineDictionary] Pair '{pairKey}' failed to load; returning empty without caching.");
                    return EmptyDictionary;
                }

                CachedDictionaries[pairKey] = EmptyDictionary;
                return EmptyDictionary;
            }
        }

        public static bool IsKnownWord(string word)
        {
            if (string.IsNullOrWhiteSpace(word))
                return false;

            string trimmed = word.Trim();
            string clean = StripStress(trimmed);

            bool hasCyrillic = false;
            bool hasLatin = false;
            foreach (char c in clean)
            {
                if ((c >= 'а' && c <= 'я') || (c >= 'А' && c <= 'Я') || c == 'ё' || c == 'Ё')
                    hasCyrillic = true;
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                    hasLatin = true;
            }

            if (hasCyrillic)
            {
                var ruDict = GetOrLoadDictionary("ru", "en");
                if (ruDict.ContainsKey(clean) || ruDict.ContainsKey(trimmed))
                    return true;
                var ukDict = GetOrLoadDictionary("uk", "ru");
                return ukDict.ContainsKey(clean) || ukDict.ContainsKey(trimmed);
            }

            if (hasLatin)
            {
                var enDict = GetOrLoadDictionary("en", "ru");
                if (enDict.ContainsKey(clean) || enDict.ContainsKey(trimmed))
                    return true;
                foreach (var pair in CachedDictionaries)
                {
                    if (pair.Value.Count > 0 && pair.Key.EndsWith("_ru", StringComparison.OrdinalIgnoreCase))
                    {
                        if (pair.Value.ContainsKey(clean) || pair.Value.ContainsKey(trimmed))
                            return true;
                    }
                }
            }

            return false;
        }

        public static bool IsKnownWordInLanguage(string text, string langCode)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string trimmed = text.Trim();
            string clean = StripStress(trimmed);

            if (langCode.Equals("en", StringComparison.OrdinalIgnoreCase))
            {
                var enRu = GetOrLoadDictionary("en", "ru");
                return enRu.ContainsKey(clean) || enRu.ContainsKey(trimmed);
            }
            if (langCode.Equals("ru", StringComparison.OrdinalIgnoreCase))
            {
                var ruEn = GetOrLoadDictionary("ru", "en");
                return ruEn.ContainsKey(clean) || ruEn.ContainsKey(trimmed);
            }
            if (langCode.Equals("uk", StringComparison.OrdinalIgnoreCase))
            {
                var ukRu = GetOrLoadDictionary("uk", "ru");
                return ukRu.ContainsKey(clean) || ukRu.ContainsKey(trimmed);
            }

            var langDict = GetOrLoadDictionary(langCode, "en");
            if (langDict.Count > 0 && (langDict.ContainsKey(clean) || langDict.ContainsKey(trimmed)))
                return true;

            var langRuDict = GetOrLoadDictionary(langCode, "ru");
            if (langRuDict.Count > 0 && (langRuDict.ContainsKey(clean) || langRuDict.ContainsKey(trimmed)))
                return true;

            return false;
        }

        /// <summary>
        /// Compact UTF-8 chunked dictionary storing keys and values without per-entry string allocations.
        /// Eliminates hundreds of thousands of GC heap objects and avoids Large Object Heap byte arrays for text blobs.
        /// </summary>
        internal sealed class CompactDictionary
        {
            private const int ChunkShift = 16;
            private const int ChunkSize = 1 << ChunkShift; // 65,536 bytes (< 85 KB LOH threshold)
            private const int ChunkMask = ChunkSize - 1;

            private struct Entry
            {
                public uint Hash;
                public int KeyOffset;
                public ushort KeyLen;
                public int ValOffset;
                public ushort ValLen;
                public int Next;
            }

            private readonly List<byte[]> _chunks = new();
            private int _currentChunkOffset;
            private int[] _buckets;
            private Entry[] _entries;
            private int _count;

            public int Count => _count;

            public CompactDictionary(int initialCapacity = 0)
            {
                if (initialCapacity <= 0)
                {
                    _buckets = Array.Empty<int>();
                    _entries = Array.Empty<Entry>();
                    return;
                }

                int cap = NextPrime(Math.Max(64, initialCapacity));
                _buckets = new int[cap];
                Array.Fill(_buckets, -1);
                _entries = new Entry[cap];
                _chunks.Add(new byte[ChunkSize]);
            }

            public bool ContainsKey(string key) => TryGetValue(key.AsSpan(), out _);
            public bool TryGetValue(string key, out string value) => TryGetValue(key.AsSpan(), out value);

            public bool TryGetValue(ReadOnlySpan<char> key, out string value)
            {
                if (_count == 0 || key.IsEmpty)
                {
                    value = string.Empty;
                    return false;
                }

                uint hash = HashCharsOrdinalIgnoreCase(key);
                int bucketIdx = (int)(hash % (uint)_buckets.Length);

                for (int idx = _buckets[bucketIdx]; idx >= 0; idx = _entries[idx].Next)
                {
                    ref readonly Entry e = ref _entries[idx];
                    if (e.Hash == hash && EqualsUtf8AndCharsOrdinalIgnoreCase(GetSpan(e.KeyOffset, e.KeyLen), key))
                    {
                        value = Encoding.UTF8.GetString(GetSpan(e.ValOffset, e.ValLen));
                        return true;
                    }
                }

                value = string.Empty;
                return false;
            }

            public bool AddOrDetectCollision(
                ReadOnlySpan<byte> keyUtf8,
                ReadOnlySpan<byte> valUtf8,
                out bool isCollision,
                out string? existingKeyStr,
                out string? existingValStr)
            {
                isCollision = false;
                existingKeyStr = null;
                existingValStr = null;

                if (keyUtf8.Length == 0 || keyUtf8.Length > ushort.MaxValue || valUtf8.Length > ushort.MaxValue)
                    return false;

                EnsureInitialized();
                uint hash = HashUtf8OrdinalIgnoreCase(keyUtf8);
                int bucketIdx = (int)(hash % (uint)_buckets.Length);

                for (int idx = _buckets[bucketIdx]; idx >= 0; idx = _entries[idx].Next)
                {
                    ref readonly Entry e = ref _entries[idx];
                    if (e.Hash == hash && EqualsUtf8OrdinalIgnoreCase(GetSpan(e.KeyOffset, e.KeyLen), keyUtf8))
                    {
                        ReadOnlySpan<byte> existingVal = GetSpan(e.ValOffset, e.ValLen);
                        if (!existingVal.SequenceEqual(valUtf8))
                        {
                            isCollision = true;
                            existingKeyStr = Encoding.UTF8.GetString(GetSpan(e.KeyOffset, e.KeyLen));
                            existingValStr = Encoding.UTF8.GetString(existingVal);
                        }
                        return true;
                    }
                }

                int keyOffset = StoreBytes(keyUtf8);
                int valOffset = StoreBytes(valUtf8);
                InsertNewEntry(hash, keyOffset, (ushort)keyUtf8.Length, valOffset, (ushort)valUtf8.Length, bucketIdx);
                return false;
            }

            public void TryAddIfAbsent(ReadOnlySpan<byte> keyUtf8, ReadOnlySpan<byte> valUtf8)
            {
                if (keyUtf8.Length == 0 || keyUtf8.Length > ushort.MaxValue || valUtf8.Length > ushort.MaxValue)
                    return;

                EnsureInitialized();
                uint hash = HashUtf8OrdinalIgnoreCase(keyUtf8);
                int bucketIdx = (int)(hash % (uint)_buckets.Length);

                for (int idx = _buckets[bucketIdx]; idx >= 0; idx = _entries[idx].Next)
                {
                    ref readonly Entry e = ref _entries[idx];
                    if (e.Hash == hash && EqualsUtf8OrdinalIgnoreCase(GetSpan(e.KeyOffset, e.KeyLen), keyUtf8))
                        return;
                }

                int keyOffset = StoreBytes(keyUtf8);
                int valOffset = StoreBytes(valUtf8);
                InsertNewEntry(hash, keyOffset, (ushort)keyUtf8.Length, valOffset, (ushort)valUtf8.Length, bucketIdx);
            }

            public void TrimExcess()
            {
                if (_count == 0)
                {
                    _chunks.Clear();
                    _buckets = Array.Empty<int>();
                    _entries = Array.Empty<Entry>();
                    return;
                }

                if (_entries.Length > _count * 1.25)
                {
                    Array.Resize(ref _entries, _count);
                }

                // Shrink last chunk if significantly underutilized
                if (_chunks.Count > 0 && _currentChunkOffset < ChunkSize - 4096)
                {
                    int lastIdx = _chunks.Count - 1;
                    byte[] lastChunk = _chunks[lastIdx];
                    if (lastChunk.Length == ChunkSize)
                    {
                        byte[] trimmed = new byte[_currentChunkOffset];
                        Buffer.BlockCopy(lastChunk, 0, trimmed, 0, _currentChunkOffset);
                        _chunks[lastIdx] = trimmed;
                    }
                }
            }

            private void EnsureInitialized()
            {
                if (_buckets.Length == 0)
                {
                    int cap = NextPrime(64);
                    _buckets = new int[cap];
                    Array.Fill(_buckets, -1);
                    _entries = new Entry[cap];
                    _chunks.Add(new byte[ChunkSize]);
                }
            }

            private int StoreBytes(ReadOnlySpan<byte> data)
            {
                if (data.Length == 0)
                    return 0;

                if (_chunks.Count == 0 || _currentChunkOffset + data.Length > _chunks[^1].Length)
                {
                    int newChunkSize = Math.Max(ChunkSize, data.Length);
                    _chunks.Add(new byte[newChunkSize]);
                    _currentChunkOffset = 0;
                }

                int chunkIdx = _chunks.Count - 1;
                byte[] chunk = _chunks[chunkIdx];
                data.CopyTo(chunk.AsSpan(_currentChunkOffset));
                int offset = (chunkIdx << ChunkShift) | _currentChunkOffset;
                _currentChunkOffset += data.Length;
                return offset;
            }

            private ReadOnlySpan<byte> GetSpan(int offset, ushort len)
            {
                if (len == 0)
                    return ReadOnlySpan<byte>.Empty;
                int chunkIdx = offset >> ChunkShift;
                int localOff = offset & ChunkMask;
                return _chunks[chunkIdx].AsSpan(localOff, len);
            }

            private void InsertNewEntry(uint hash, int keyOffset, ushort keyLen, int valOffset, ushort valLen, int bucketIdx)
            {
                if (_count == _entries.Length)
                {
                    Resize();
                    bucketIdx = (int)(hash % (uint)_buckets.Length);
                }

                int idx = _count++;
                _entries[idx] = new Entry
                {
                    Hash = hash,
                    KeyOffset = keyOffset,
                    KeyLen = keyLen,
                    ValOffset = valOffset,
                    ValLen = valLen,
                    Next = _buckets[bucketIdx]
                };
                _buckets[bucketIdx] = idx;
            }

            private void Resize()
            {
                int newSize = NextPrime(_entries.Length * 2);
                int[] newBuckets = new int[newSize];
                Array.Fill(newBuckets, -1);

                Array.Resize(ref _entries, newSize);

                for (int i = 0; i < _count; i++)
                {
                    int bucket = (int)(_entries[i].Hash % (uint)newSize);
                    _entries[i].Next = newBuckets[bucket];
                    newBuckets[bucket] = i;
                }

                _buckets = newBuckets;
            }

            private static uint HashCharsOrdinalIgnoreCase(ReadOnlySpan<char> chars)
            {
                uint hash = 2166136261u;
                for (int i = 0; i < chars.Length; i++)
                {
                    char c = chars[i];
                    if ((uint)(c - 'a') <= 'z' - 'a')
                        c = (char)(c - 32);
                    else if (c > 0x7F)
                        c = char.ToUpperInvariant(c);

                    hash ^= c;
                    hash *= 16777619u;
                }
                return hash;
            }

            private static uint HashUtf8OrdinalIgnoreCase(ReadOnlySpan<byte> utf8)
            {
                if (Ascii.IsValid(utf8))
                {
                    uint hash = 2166136261u;
                    for (int i = 0; i < utf8.Length; i++)
                    {
                        byte b = utf8[i];
                        if ((uint)(b - 'a') <= 'z' - 'a')
                            b -= 32;
                        hash ^= b;
                        hash *= 16777619u;
                    }
                    return hash;
                }

                Span<char> stackChars = stackalloc char[256];
                char[]? rented = null;
                int charCount = Encoding.UTF8.GetCharCount(utf8);
                Span<char> chars = charCount <= stackChars.Length
                    ? stackChars
                    : (rented = ArrayPool<char>.Shared.Rent(charCount));

                try
                {
                    int written = Encoding.UTF8.GetChars(utf8, chars);
                    return HashCharsOrdinalIgnoreCase(chars.Slice(0, written));
                }
                finally
                {
                    if (rented != null)
                        ArrayPool<char>.Shared.Return(rented);
                }
            }

            private static bool EqualsUtf8AndCharsOrdinalIgnoreCase(ReadOnlySpan<byte> utf8, ReadOnlySpan<char> chars)
            {
                if (utf8.Length == chars.Length && Ascii.IsValid(utf8))
                {
                    for (int i = 0; i < utf8.Length; i++)
                    {
                        byte b = utf8[i];
                        char c = chars[i];
                        if (b == c) continue;
                        if ((uint)(b - 'a') <= 'z' - 'a') b -= 32;
                        if ((uint)(c - 'a') <= 'z' - 'a') c = (char)(c - 32);
                        if (b != c) return false;
                    }
                    return true;
                }

                Span<char> stackChars = stackalloc char[256];
                char[]? rented = null;
                int maxChars = utf8.Length;
                Span<char> decoded = maxChars <= stackChars.Length
                    ? stackChars
                    : (rented = ArrayPool<char>.Shared.Rent(maxChars));

                try
                {
                    int written = Encoding.UTF8.GetChars(utf8, decoded);
                    return decoded.Slice(0, written).Equals(chars, StringComparison.OrdinalIgnoreCase);
                }
                finally
                {
                    if (rented != null)
                        ArrayPool<char>.Shared.Return(rented);
                }
            }

            private static bool EqualsUtf8OrdinalIgnoreCase(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
            {
                if (a.SequenceEqual(b))
                    return true;

                if (a.Length == b.Length && Ascii.IsValid(a) && Ascii.IsValid(b))
                {
                    for (int i = 0; i < a.Length; i++)
                    {
                        byte ba = a[i];
                        byte bb = b[i];
                        if (ba == bb) continue;
                        if ((uint)(ba - 'a') <= 'z' - 'a') ba -= 32;
                        if ((uint)(bb - 'a') <= 'z' - 'a') bb -= 32;
                        if (ba != bb) return false;
                    }
                    return true;
                }

                Span<char> stackA = stackalloc char[256];
                Span<char> stackB = stackalloc char[256];
                char[]? rentedA = null;
                char[]? rentedB = null;

                Span<char> charsA = a.Length <= stackA.Length ? stackA : (rentedA = ArrayPool<char>.Shared.Rent(a.Length));
                Span<char> charsB = b.Length <= stackB.Length ? stackB : (rentedB = ArrayPool<char>.Shared.Rent(b.Length));

                try
                {
                    int lenA = Encoding.UTF8.GetChars(a, charsA);
                    int lenB = Encoding.UTF8.GetChars(b, charsB);
                    return charsA.Slice(0, lenA).Equals(charsB.Slice(0, lenB), StringComparison.OrdinalIgnoreCase);
                }
                finally
                {
                    if (rentedA != null) ArrayPool<char>.Shared.Return(rentedA);
                    if (rentedB != null) ArrayPool<char>.Shared.Return(rentedB);
                }
            }

            private static int NextPrime(int min)
            {
                for (int candidate = min | 1; ; candidate += 2)
                {
                    if (IsPrime(candidate))
                        return candidate;
                }
            }

            private static bool IsPrime(int candidate)
            {
                if ((candidate & 1) == 0) return candidate == 2;
                int limit = (int)Math.Sqrt(candidate);
                for (int d = 3; d <= limit; d += 2)
                {
                    if (candidate % d == 0) return false;
                }
                return true;
            }
        }
    }
}
