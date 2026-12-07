using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using WinRT;
using WpfColor = System.Windows.Media.Color;

namespace Lingo.Services
{
    public class OcrTextBlock
    {
        public string OriginalText { get; set; } = string.Empty;
        public string TranslatedText { get; set; } = string.Empty;
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public WpfColor BackgroundColor { get; set; } = WpfColor.FromRgb(24, 24, 24);
        public WpfColor TextColor { get; set; } = WpfColor.FromRgb(245, 245, 245);
        public double FontSize { get; set; } = 13.0;
        public int LineCount { get; set; } = 1;
    }

    public class OcrVisualResult : IDisposable
    {
        public List<OcrTextBlock> Blocks { get; set; } = new();
        public Bitmap? OriginalBitmap { get; set; }
        public string FullText { get; set; } = string.Empty;
        public string DetectedLanguage { get; set; } = "Русский";
        public string DetectedLanguageCode { get; set; } = "ru";
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            try
            {
                OriginalBitmap?.Dispose();
            }
            catch { }
            finally
            {
                OriginalBitmap = null;
                Blocks.Clear();
            }
        }
    }

    public class OcrService
    {
        [ComImport]
        [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private unsafe interface IMemoryBufferByteAccess
        {
            void GetBuffer(out byte* buffer, out uint capacity);
        }

        private static readonly ConcurrentDictionary<string, OcrEngine?> ExactEngineCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, OcrEngine?> FallbackEngineCache = new(StringComparer.OrdinalIgnoreCase);

        // Primary script-distinct languages run first to avoid simultaneously loading 6 heavy WinRT OCR models
        private static readonly (string tag, string name, string code)[] PrimaryCandidateLanguages = new[]
        {
            ("ru-RU", "Русский", "ru"),
            ("en-US", "English", "en"),
            ("zh-Hans-CN", "中文 (Китайский)", "zh")
        };

        private static readonly (string tag, string name, string code)[] SecondaryCandidateLanguages = new[]
        {
            ("de-DE", "Deutsch (Немецкий)", "de"),
            ("fr-FR", "Français (Французский)", "fr"),
            ("es-ES", "Español (Испанский)", "es")
        };

        private static readonly ColorMatrix ContrastColorMatrix = new(new float[][]
        {
            new float[] {1.26f, 0, 0, 0, 0},
            new float[] {0, 1.26f, 0, 0, 0},
            new float[] {0, 0, 1.26f, 0, 0},
            new float[] {0, 0, 0, 1, 0},
            new float[] {-0.13f, -0.13f, -0.13f, 0, 1}
        });

        private static readonly ColorMatrix InvertColorMatrix = new(new float[][]
        {
            new float[] {-1, 0,  0,  0, 0},
            new float[] { 0, -1, 0,  0, 0},
            new float[] { 0,  0, -1, 0, 0},
            new float[] { 0,  0,  0, 1, 0},
            new float[] { 1,  1,  1, 0, 1}
        });

        private static readonly Dictionary<string, string> LanguageTagMap = new(StringComparer.OrdinalIgnoreCase)
        {
            { "Автоопределение", "auto" },
            { "Auto", "auto" },
            { "Русский", "ru-RU" },
            { "Russian", "ru-RU" },
            { "Russian (Русский)", "ru-RU" },
            { "English", "en-US" },
            { "Deutsch (Немецкий)", "de-DE" },
            { "Deutsch", "de-DE" },
            { "German", "de-DE" },
            { "German (Deutsch)", "de-DE" },
            { "Français (Французский)", "fr-FR" },
            { "Français", "fr-FR" },
            { "French", "fr-FR" },
            { "French (Français)", "fr-FR" },
            { "Español (Испанский)", "es-ES" },
            { "Español", "es-ES" },
            { "Spanish", "es-ES" },
            { "Spanish (Español)", "es-ES" },
            { "Italiano (Итальянский)", "it-IT" },
            { "Italiano", "it-IT" },
            { "Italian", "it-IT" },
            { "Italian (Italiano)", "it-IT" },
            { "中文 (Китайский)", "zh-Hans-CN" },
            { "中文", "zh-Hans-CN" },
            { "Chinese", "zh-Hans-CN" },
            { "日本語 (Японский)", "ja-JP" },
            { "日本語", "ja-JP" },
            { "Japanese", "ja-JP" },
            { "한국어 (Корейский)", "ko-KR" },
            { "한국어", "ko-KR" },
            { "Korean", "ko-KR" },
            { "Português (Португальский)", "pt-PT" },
            { "Português", "pt-PT" },
            { "Portuguese", "pt-PT" },
            { "Türkçe (Турецкий)", "tr-TR" },
            { "Türkçe", "tr-TR" },
            { "Turkish", "tr-TR" },
            { "العربية (Арабский)", "ar-SA" },
            { "العربية", "ar-SA" },
            { "Arabic", "ar-SA" },
            { "Polski (Польский)", "pl-PL" },
            { "Polski", "pl-PL" },
            { "Polish", "pl-PL" },
            { "Українська (Украинский)", "uk-UA" },
            { "Українська", "uk-UA" },
            { "Ukrainian", "uk-UA" },
            { "Nederlands (Нидерландский)", "nl-NL" },
            { "Nederlands", "nl-NL" },
            { "Dutch", "nl-NL" }
        };

        public static void ClearEngineCache()
        {
            ExactEngineCache.Clear();
            FallbackEngineCache.Clear();
        }

        public async Task<OcrVisualResult> RecognizeVisualBlocksAsync(Bitmap sourceBitmap, string? preferredLang = null)
        {
            var result = new OcrVisualResult();

            if (sourceBitmap == null || sourceBitmap.Width < 2 || sourceBitmap.Height < 2)
                return result;

            try
            {
                double scale = 1.0;

                double maxDim = Math.Max(sourceBitmap.Width, sourceBitmap.Height);
                double minDim = Math.Min(sourceBitmap.Width, sourceBitmap.Height);

                if (minDim < 600 || maxDim < 1600)
                {
                    scale = Math.Min(3.0, Math.Max(1.6, 1800.0 / maxDim));
                }
                else if (maxDim > 2500)
                {
                    scale = 2400.0 / maxDim;
                }

                // Cap total pixel count (~4.2 MP / ~16 MB ARGB) to avoid oversized wide-strip allocations
                double totalTargetPixels = (sourceBitmap.Width * scale) * (sourceBitmap.Height * scale);
                const double MaxTargetPixels = 4_200_000.0;
                if (totalTargetPixels > MaxTargetPixels)
                {
                    scale *= Math.Sqrt(MaxTargetPixels / totalTargetPixels);
                }

                int targetW = Math.Max(2, (int)Math.Round(sourceBitmap.Width * scale));
                int targetH = Math.Max(2, (int)Math.Round(sourceBitmap.Height * scale));

                OcrResult? bestOcrResult;
                string detectedLanguage;
                string detectedCode;

                using (var processBitmap = new Bitmap(targetW, targetH, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(processBitmap))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.CompositingQuality = CompositingQuality.HighQuality;

                        using var attr = new ImageAttributes();
                        attr.SetColorMatrix(ContrastColorMatrix);
                        g.DrawImage(sourceBitmap, new Rectangle(0, 0, targetW, targetH), 0, 0, sourceBitmap.Width, sourceBitmap.Height, GraphicsUnit.Pixel, attr);
                    }

                    (bestOcrResult, detectedLanguage, detectedCode) = await SmartAutoDetectAndRecognizeAsync(processBitmap, preferredLang);

                    if (bestOcrResult == null || bestOcrResult.Lines == null || bestOcrResult.Lines.Count == 0)
                    {
                        using var inverted = InvertBitmap(processBitmap);
                        var (invResult, invLang, invCode) = await SmartAutoDetectAndRecognizeAsync(inverted, preferredLang);
                        if (invResult != null && invResult.Lines != null && invResult.Lines.Count > 0)
                        {
                            bestOcrResult = invResult;
                            detectedLanguage = invLang;
                            detectedCode = invCode;
                        }
                    }
                }

                result.DetectedLanguage = detectedLanguage;
                result.DetectedLanguageCode = detectedCode;

                if (bestOcrResult == null || bestOcrResult.Lines == null || bestOcrResult.Lines.Count == 0)
                    return result;

                // 1. Extract raw line bounding boxes from OCR
                var rawLineSegments = new List<RawOcrLine>(bestOcrResult.Lines.Count);

                foreach (var line in bestOcrResult.Lines)
                {
                    string rawText = line.Text?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(rawText))
                        continue;

                    double minX = double.MaxValue, minY = double.MaxValue;
                    double maxX = double.MinValue, maxY = double.MinValue;

                    if (line.Words != null && line.Words.Count > 0)
                    {
                        foreach (var word in line.Words)
                        {
                            var r = word.BoundingRect;
                            minX = Math.Min(minX, r.X);
                            minY = Math.Min(minY, r.Y);
                            maxX = Math.Max(maxX, r.X + r.Width);
                            maxY = Math.Max(maxY, r.Y + r.Height);
                        }
                    }
                    else
                    {
                        continue;
                    }

                    double origX = minX / scale;
                    double origY = minY / scale;
                    double origW = (maxX - minX) / scale;
                    double origH = (maxY - minY) / scale;

                    if (origW < 3 || origH < 3)
                        continue;

                    rawLineSegments.Add(new RawOcrLine
                    {
                        Text = rawText,
                        X = origX,
                        Y = origY,
                        Width = origW,
                        Height = origH
                    });
                }

                // 1.5. Horizontal baseline stitching
                var stitchedLines = new List<RawOcrLine>(rawLineSegments.Count);
                rawLineSegments.Sort((a, b) =>
                {
                    int cmp = a.Y.CompareTo(b.Y);
                    return cmp != 0 ? cmp : a.X.CompareTo(b.X);
                });
                var usedIndices = new HashSet<int>();
                var lineGroup = new List<RawOcrLine>(8);

                for (int i = 0; i < rawLineSegments.Count; i++)
                {
                    if (usedIndices.Contains(i)) continue;

                    var baseSeg = rawLineSegments[i];
                    usedIndices.Add(i);

                    lineGroup.Clear();
                    lineGroup.Add(baseSeg);

                    for (int j = i + 1; j < rawLineSegments.Count; j++)
                    {
                        if (usedIndices.Contains(j)) continue;
                        var other = rawLineSegments[j];

                        double minH = Math.Min(baseSeg.Height, other.Height);
                        double maxH = Math.Max(baseSeg.Height, other.Height);

                        if (minH / maxH < 0.65)
                            continue;

                        double overlapY = Math.Min(baseSeg.Y + baseSeg.Height, other.Y + other.Height) - Math.Max(baseSeg.Y, other.Y);
                        if (overlapY < minH * 0.55)
                            continue;

                        double baseMidY = baseSeg.Y + baseSeg.Height / 2.0;
                        double otherMidY = other.Y + other.Height / 2.0;
                        if (Math.Abs(baseMidY - otherMidY) > minH * 0.38)
                            continue;

                        lineGroup.Add(other);
                        usedIndices.Add(j);
                    }

                    if (lineGroup.Count > 1)
                        lineGroup.Sort((a, b) => a.X.CompareTo(b.X));

                    var currentMerged = lineGroup[0];
                    for (int k = 1; k < lineGroup.Count; k++)
                    {
                        var nextSeg = lineGroup[k];
                        double minH = Math.Min(currentMerged.Height, nextSeg.Height);
                        double gap = nextSeg.X - (currentMerged.X + currentMerged.Width);
                        double maxStitchGap = Math.Max(12.0, minH * 1.10);

                        if (gap >= -3.0 && gap <= maxStitchGap)
                        {
                            currentMerged.Text = (currentMerged.Text + " " + nextSeg.Text).Trim();
                            double rightMost = Math.Max(currentMerged.X + currentMerged.Width, nextSeg.X + nextSeg.Width);
                            currentMerged.Width = rightMost - currentMerged.X;
                            currentMerged.Height = Math.Max(currentMerged.Height, nextSeg.Height);
                            currentMerged.Y = Math.Min(currentMerged.Y, nextSeg.Y);
                        }
                        else
                        {
                            stitchedLines.Add(currentMerged);
                            currentMerged = nextSeg;
                        }
                    }
                    stitchedLines.Add(currentMerged);
                }

                var rawLines = new List<RawOcrLine>(stitchedLines.Count);
                foreach (var line in stitchedLines)
                {
                    string fixedText = OcrTextFixer.FixOcrText(line.Text);
                    if (string.IsNullOrWhiteSpace(fixedText)) continue;

                    line.Text = fixedText;
                    rawLines.Add(line);
                }

                // Calculate median text height among multi-character words
                var multiCharHeights = new List<double>(rawLines.Count);
                foreach (var l in rawLines)
                {
                    if (l.Text.Length >= 3 && CountLettersOrDigits(l.Text) >= 2)
                        multiCharHeights.Add(l.Height);
                }
                double medianTextH = 16.0;
                if (multiCharHeights.Count > 0)
                {
                    multiCharHeights.Sort();
                    medianTextH = multiCharHeights[multiCharHeights.Count / 2];
                }

                // 2. Strict Filtering of Graphic False Positives & Noise
                var validLines = new List<RawOcrLine>(rawLines.Count);
                foreach (var line in rawLines)
                {
                    int letterOrDigitCount = CountLettersOrDigits(line.Text);
                    if (letterOrDigitCount == 0)
                        continue;

                    if (letterOrDigitCount <= 1 || line.Text.Length <= 1)
                    {
                        char singleChar = line.Text.Trim()[0];
                        bool isCommonIconChar = singleChar is 'O' or 'О' or '0' or 'o' or 'C' or 'с' or 'Q' or 'D' or 'I' or 'l' or '|' or '®' or '©';

                        double aspect = line.Width / Math.Max(1.0, line.Height);
                        bool isSquareAspect = aspect >= 0.68 && aspect <= 1.45;
                        bool isAbnormallyTall = line.Height >= 20.0 || (multiCharHeights.Count > 0 && line.Height > medianTextH * 1.45);

                        if ((isSquareAspect && line.Height >= 14.0) || (isCommonIconChar && (isSquareAspect || isAbnormallyTall)))
                            continue;

                        double minDistance = GetMinDistanceToText(line, rawLines);
                        if (minDistance > 45.0)
                            continue;
                    }

                    if (line.Text.Length <= 2 && letterOrDigitCount <= 2)
                    {
                        double minDistance = GetMinDistanceToText(line, rawLines);
                        if (minDistance > 45.0)
                            continue;
                    }

                    validLines.Add(line);
                }

                // 3. Line-by-Line Mapping
                validLines.Sort((a, b) => a.Y.CompareTo(b.Y));

                var blocks = new List<OcrTextBlock>(validLines.Count);
                var fullTextSb = new StringBuilder();

                foreach (var line in validLines)
                {
                    fullTextSb.AppendLine(line.Text);

                    const double padX = 2.0;
                    const double padY = 0.5;

                    double origX = Math.Max(0, line.X - padX);
                    double origY = Math.Max(0, line.Y - padY);
                    double origW = Math.Min(sourceBitmap.Width - origX, line.Width + padX * 2);
                    double origH = Math.Min(sourceBitmap.Height - origY, line.Height + padY * 2);

                    blocks.Add(new OcrTextBlock
                    {
                        OriginalText = line.Text,
                        X = origX,
                        Y = origY,
                        Width = origW,
                        Height = origH,
                        FontSize = Math.Max(10.0, origH * 0.76),
                        LineCount = 1
                    });
                }

                result.FullText = fullTextSb.ToString().Trim();

                // 4. Prevent adjacent lines from colliding vertically
                blocks.Sort((a, b) => a.Y.CompareTo(b.Y));

                for (int i = 0; i < blocks.Count - 1; i++)
                {
                    var a = blocks[i];
                    var b = blocks[i + 1];

                    double overlapX = Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X));
                    if (overlapX > 4.0 && (a.Y + a.Height) > b.Y)
                    {
                        double splitY = (a.Y + a.Height + b.Y) / 2.0;
                        a.Height = Math.Max(4.0, splitY - a.Y);
                        double oldBottomB = b.Y + b.Height;
                        b.Y = splitY;
                        b.Height = Math.Max(4.0, oldBottomB - b.Y);
                    }
                }

                // 5. Estimate opaque background color and contrasting text color
                var data = sourceBitmap.LockBits(
                    new Rectangle(0, 0, sourceBitmap.Width, sourceBitmap.Height),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppPArgb);
                try
                {
                    unsafe
                    {
                        byte* scan0 = (byte*)data.Scan0;
                        int stride = data.Stride;
                        int bmpW = sourceBitmap.Width;
                        int bmpH = sourceBitmap.Height;

                        foreach (var block in blocks)
                        {
                            var (bgColor, textColor) = EstimateBlockColorsFast(
                                scan0, stride, bmpW, bmpH,
                                (int)block.X, (int)block.Y, (int)block.Width, (int)block.Height);

                            block.BackgroundColor = bgColor;
                            block.TextColor = textColor;
                        }
                    }
                }
                finally
                {
                    sourceBitmap.UnlockBits(data);
                }

                result.Blocks = blocks;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Visual OCR error: {ex.Message}");
            }

            return result;
        }

        private static int CountLettersOrDigits(string text)
        {
            int count = 0;
            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c)) count++;
            }
            return count;
        }

        private static double GetMinDistanceToText(RawOcrLine line, List<RawOcrLine> rawLines)
        {
            double minDistance = double.MaxValue;
            foreach (var other in rawLines)
            {
                if (ReferenceEquals(line, other)) continue;
                if (other.Text.Length < 3 && CountLettersOrDigits(other.Text) < 2) continue;

                double dx = Math.Max(0, Math.Max(line.X - (other.X + other.Width), other.X - (line.X + line.Width)));
                double dy = Math.Max(0, Math.Max(line.Y - (other.Y + other.Height), other.Y - (line.Y + line.Height)));
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist < minDistance) minDistance = dist;
            }
            return minDistance;
        }

        private async Task<(OcrResult? result, string langName, string langCode)> SmartAutoDetectAndRecognizeAsync(Bitmap bitmap, string? preferredLang)
        {
            using var softwareBitmap = await ConvertBitmapToSoftwareBitmapAsync(bitmap);
            if (softwareBitmap == null)
                return (null, "Русский", "ru");

            bool isAutoLanguage =
                string.IsNullOrWhiteSpace(preferredLang) ||
                preferredLang.StartsWith("Авто", StringComparison.OrdinalIgnoreCase) ||
                preferredLang.Equals("auto", StringComparison.OrdinalIgnoreCase);

            if (!isAutoLanguage)
            {
                string explicitLanguage = preferredLang!;
                string prefTag = MapToLanguageTag(explicitLanguage);
                string code = prefTag.Split('-')[0];

                var directOcr = await RunOcrOnSoftwareBitmapAsync(softwareBitmap, prefTag, allowFallback: false);
                return (directOcr, explicitLanguage, code);
            }

            var (bestResult, bestName, bestCode) = await RunCandidateBatchAsync(softwareBitmap, PrimaryCandidateLanguages);

            // Only load secondary Latin engines if primary engines recognized zero lines
            if (bestResult == null)
            {
                var (secResult, secName, secCode) = await RunCandidateBatchAsync(softwareBitmap, SecondaryCandidateLanguages);
                if (secResult != null)
                {
                    bestResult = secResult;
                    bestName = secName;
                    bestCode = secCode;
                }
            }

            if (bestResult == null)
            {
                var profileOcr = await RunOcrOnSoftwareBitmapAsync(softwareBitmap, null);
                if (profileOcr != null && profileOcr.Lines != null && profileOcr.Lines.Count > 0)
                {
                    bestResult = profileOcr;
                }
            }

            if (bestResult != null && bestResult.Lines != null && bestResult.Lines.Count > 0)
            {
                string recognizedText = string.Join(" ", bestResult.Lines.Select(l => l.Text ?? string.Empty));
                var detection = LanguageDetector.Analyze(recognizedText);
                if (detection.IsReliable && LanguageDetector.IsSupportedCode(detection.Code))
                {
                    bestCode = detection.Code;
                    bestName = LanguageDetector.GetDisplayName(detection.Code);
                }
            }

            return (bestResult, bestName, bestCode);
        }

        private static async Task<(OcrResult? result, string name, string code)> RunCandidateBatchAsync(
            SoftwareBitmap softwareBitmap,
            (string tag, string name, string code)[] candidates)
        {
            OcrResult? bestResult = null;
            double bestScore = -9999;
            string bestName = "Русский";
            string bestCode = "ru";

            var candidateTasks = new List<(Task<OcrResult?> Task, string Name, string Code)>(candidates.Length);
            foreach (var cand in candidates)
            {
                var engine = GetExactOcrEngine(cand.tag);
                if (engine == null)
                    continue;

                candidateTasks.Add((RunOcrWithEngineAsync(engine, softwareBitmap), cand.name, cand.code));
            }

            if (candidateTasks.Count == 0)
                return (null, bestName, bestCode);

            await Task.WhenAll(candidateTasks.Select(t => t.Task));

            foreach (var (task, name, code) in candidateTasks)
            {
                try
                {
                    var ocr = task.Result;
                    if (ocr != null && ocr.Lines != null && ocr.Lines.Count > 0)
                    {
                        string allText = string.Join(" ", ocr.Lines.Select(l => l.Text ?? ""));
                        double score = EvaluateTextQuality(allText, code);

                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestResult = ocr;
                            bestName = name;
                            bestCode = code;
                        }
                    }
                }
                catch { }
            }

            return (bestResult, bestName, bestCode);
        }

        private static double EvaluateTextQuality(string text, string targetLangCode)
        {
            if (string.IsNullOrWhiteSpace(text))
                return -500;

            int cyrillicCount = 0;
            int latinCount = 0;
            int digitCount = 0;
            int symbolCount = 0;
            int wordsWithDigits = 0;

            string[] words = text.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);

            foreach (var word in words)
            {
                bool hasLetter = false;
                bool hasDigit = false;
                foreach (char c in word)
                {
                    if ((c >= 'а' && c <= 'я') || (c >= 'А' && c <= 'Я') || c == 'ё' || c == 'Ё')
                    {
                        cyrillicCount++;
                        hasLetter = true;
                    }
                    else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                    {
                        latinCount++;
                        hasLetter = true;
                    }
                    else if (char.IsDigit(c))
                    {
                        digitCount++;
                        hasDigit = true;
                    }
                    else if (!char.IsPunctuation(c))
                    {
                        symbolCount++;
                    }
                }

                if (hasLetter && hasDigit)
                    wordsWithDigits++;
            }

            int totalLetters = cyrillicCount + latinCount;
            if (totalLetters == 0)
                return -500;

            double score = (totalLetters * 12) - (symbolCount * 6) - (wordsWithDigits * 100) - (digitCount * 20);

            if (targetLangCode == "ru")
            {
                if (cyrillicCount > 0)
                {
                    score += cyrillicCount * 40;
                    score += latinCount * 20;
                }
                else if (latinCount > 0)
                {
                    score -= 200;
                }
            }
            else if (targetLangCode == "en")
            {
                if (latinCount > 0)
                    score += latinCount * 20;
                if (cyrillicCount > 0)
                    score -= 300;
            }

            return score;
        }

        public async Task<string> RecognizeBitmapAsync(Bitmap bitmap, string? sourceLang = null)
        {
            using var visual = await RecognizeVisualBlocksAsync(bitmap, sourceLang);
            return visual.FullText;
        }

        public async Task<string> RecognizeImageFileAsync(string filePath, string? sourceLang = null)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return string.Empty;

            try
            {
                using var bitmap = ImageHelper.LoadBitmapSafely(filePath);
                if (bitmap == null) return string.Empty;
                return await RecognizeBitmapAsync(bitmap, sourceLang);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"File OCR error: {ex.Message}");
                return string.Empty;
            }
        }

        private static unsafe SoftwareBitmap? ConvertBitmapToSoftwareBitmap(Bitmap bitmap)
        {
            try
            {
                int w = bitmap.Width;
                int h = bitmap.Height;
                var softwareBitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);

                var data = bitmap.LockBits(
                    new Rectangle(0, 0, w, h),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppPArgb);
                try
                {
                    using var buffer = softwareBitmap.LockBuffer(BitmapBufferAccessMode.Write);
                    using var reference = buffer.CreateReference();
                    var planeDesc = buffer.GetPlaneDescription(0);

                    var byteAccess = reference.As<IMemoryBufferByteAccess>();
                    byteAccess.GetBuffer(out byte* dstBase, out uint capacity);

                    byte* srcBase = (byte*)data.Scan0;
                    int srcStride = data.Stride;
                    int dstStride = planeDesc.Stride;
                    int rowBytes = Math.Min(w * 4, Math.Min(srcStride, dstStride));

                    if (dstStride == srcStride && planeDesc.StartIndex == 0 && (long)dstStride * h <= capacity)
                    {
                        Buffer.MemoryCopy(srcBase, dstBase, capacity, (long)dstStride * h);
                    }
                    else
                    {
                        byte* dstStart = dstBase + planeDesc.StartIndex;
                        for (int y = 0; y < h; y++)
                        {
                            Buffer.MemoryCopy(srcBase + (long)y * srcStride, dstStart + (long)y * dstStride, rowBytes, rowBytes);
                        }
                    }

                    return softwareBitmap;
                }
                catch
                {
                    softwareBitmap.Dispose();
                    throw;
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }
            }
            catch
            {
                return null;
            }
        }

        private static async Task<SoftwareBitmap?> ConvertBitmapToSoftwareBitmapAsync(Bitmap bitmap)
        {
            var direct = ConvertBitmapToSoftwareBitmap(bitmap);
            if (direct != null)
                return direct;

            try
            {
                using var ms = new MemoryStream();
                bitmap.Save(ms, ImageFormat.Bmp);
                ms.Position = 0;

                using var randomAccessStream = ms.AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(randomAccessStream);
                return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            }
            catch
            {
                return null;
            }
        }

        private static async Task<OcrResult?> RunOcrWithEngineAsync(OcrEngine engine, SoftwareBitmap softwareBitmap)
        {
            try
            {
                return await engine.RecognizeAsync(softwareBitmap);
            }
            catch
            {
                return null;
            }
        }

        private static async Task<OcrResult?> RunOcrOnSoftwareBitmapAsync(
            SoftwareBitmap softwareBitmap,
            string? sourceLang,
            bool allowFallback = true)
        {
            try
            {
                var engine = allowFallback ? GetOcrEngine(sourceLang) : GetExactOcrEngine(sourceLang);
                if (engine == null)
                    return null;

                return await engine.RecognizeAsync(softwareBitmap);
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap InvertBitmap(Bitmap original)
        {
            var inverted = new Bitmap(original.Width, original.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(inverted))
            {
                using var attributes = new ImageAttributes();
                attributes.SetColorMatrix(InvertColorMatrix);
                g.DrawImage(original, new Rectangle(0, 0, original.Width, original.Height), 0, 0, original.Width, original.Height, GraphicsUnit.Pixel, attributes);
            }
            return inverted;
        }

        private struct ColorBucket
        {
            public int Key;
            public int Count;
            public long SumR;
            public long SumG;
            public long SumB;
        }

        private static unsafe (WpfColor bg, WpfColor text) EstimateBlockColorsFast(
            byte* scan0, int stride, int bmpW, int bmpH, int x, int y, int w, int h)
        {
            try
            {
                x = Math.Max(0, Math.Min(bmpW - 1, x));
                y = Math.Max(0, Math.Min(bmpH - 1, y));
                w = Math.Max(1, Math.Min(bmpW - x, w));
                h = Math.Max(1, Math.Min(bmpH - y, h));

                const int MaxBuckets = 48;
                ColorBucket* buckets = stackalloc ColorBucket[MaxBuckets];
                int bucketCount = 0;

                void AddSample(byte r, byte g, byte b)
                {
                    int key = ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4);
                    for (int i = 0; i < bucketCount; i++)
                    {
                        if (buckets[i].Key == key)
                        {
                            buckets[i].Count++;
                            buckets[i].SumR += r;
                            buckets[i].SumG += g;
                            buckets[i].SumB += b;
                            return;
                        }
                    }

                    if (bucketCount < MaxBuckets)
                    {
                        buckets[bucketCount++] = new ColorBucket
                        {
                            Key = key,
                            Count = 1,
                            SumR = r,
                            SumG = g,
                            SumB = b
                        };
                    }
                }

                int sampleTopY = Math.Max(0, y - 1);
                int sampleBottomY = Math.Min(bmpH - 1, y + h);
                int stepX = Math.Max(1, w / 24);
                byte* rowTop = scan0 + sampleTopY * stride;
                byte* rowBot = scan0 + sampleBottomY * stride;

                for (int px = x; px < x + w; px += stepX)
                {
                    if (px < bmpW)
                    {
                        byte* pTop = rowTop + px * 4;
                        AddSample(pTop[2], pTop[1], pTop[0]);

                        byte* pBottom = rowBot + px * 4;
                        AddSample(pBottom[2], pBottom[1], pBottom[0]);
                    }
                }

                int sampleLeftX = Math.Max(0, x - 1);
                int sampleRightX = Math.Min(bmpW - 1, x + w);
                int stepY = Math.Max(1, h / 8);

                for (int py = y; py < y + h; py += stepY)
                {
                    if (py < bmpH)
                    {
                        byte* row = scan0 + py * stride;
                        byte* pLeft = row + sampleLeftX * 4;
                        AddSample(pLeft[2], pLeft[1], pLeft[0]);

                        byte* pRight = row + sampleRightX * 4;
                        AddSample(pRight[2], pRight[1], pRight[0]);
                    }
                }

                if (bucketCount > 0)
                {
                    int bestIdx = 0;
                    for (int i = 1; i < bucketCount; i++)
                    {
                        if (buckets[i].Count > buckets[bestIdx].Count)
                            bestIdx = i;
                    }

                    int domCount = buckets[bestIdx].Count;
                    byte avgR = (byte)(buckets[bestIdx].SumR / domCount);
                    byte avgG = (byte)(buckets[bestIdx].SumG / domCount);
                    byte avgB = (byte)(buckets[bestIdx].SumB / domCount);

                    double luminance = (0.299 * avgR + 0.587 * avgG + 0.114 * avgB) / 255.0;
                    WpfColor bgColor = WpfColor.FromRgb(avgR, avgG, avgB);

                    // Zero-allocation foreground text color estimation (high-contrast pass + general contrast fallback)
                    long highFgR = 0, highFgG = 0, highFgB = 0;
                    int highFgCount = 0;
                    long allFgR = 0, allFgG = 0, allFgB = 0;
                    int allFgCount = 0;

                    int sampleStepX = Math.Max(1, w / 60);
                    int sampleStepY = Math.Max(1, h / 12);

                    for (int py = y + 1; py < y + h - 1; py += sampleStepY)
                    {
                        byte* row = scan0 + py * stride;
                        for (int px = x + 1; px < x + w - 1; px += sampleStepX)
                        {
                            if (px < bmpW && py < bmpH)
                            {
                                byte* p = row + px * 4;
                                byte b = p[0];
                                byte g = p[1];
                                byte r = p[2];
                                int dR = r - avgR;
                                int dG = g - avgG;
                                int dB = b - avgB;
                                int distSq = dR * dR + dG * dG + dB * dB;

                                if (distSq > 1296) // > 36^2
                                {
                                    allFgR += r;
                                    allFgG += g;
                                    allFgB += b;
                                    allFgCount++;

                                    if (distSq > 4900) // > 70^2 (core glyph stroke)
                                    {
                                        highFgR += r;
                                        highFgG += g;
                                        highFgB += b;
                                        highFgCount++;
                                    }
                                }
                            }
                        }
                    }

                    WpfColor textColor;
                    if (allFgCount >= 4)
                    {
                        byte textR, textG, textB;
                        if (highFgCount >= 3)
                        {
                            textR = (byte)(highFgR / highFgCount);
                            textG = (byte)(highFgG / highFgCount);
                            textB = (byte)(highFgB / highFgCount);
                        }
                        else
                        {
                            textR = (byte)(allFgR / allFgCount);
                            textG = (byte)(allFgG / allFgCount);
                            textB = (byte)(allFgB / allFgCount);
                        }

                        double textLum = (0.299 * textR + 0.587 * textG + 0.114 * textB) / 255.0;
                        if (luminance < 0.45 && textLum < 0.45)
                        {
                            double boost = 0.65 / Math.Max(0.1, textLum);
                            textR = (byte)Math.Clamp((int)(textR * boost), 0, 255);
                            textG = (byte)Math.Clamp((int)(textG * boost), 0, 255);
                            textB = (byte)Math.Clamp((int)(textB * boost), 0, 255);
                        }
                        textColor = WpfColor.FromRgb(textR, textG, textB);
                    }
                    else
                    {
                        textColor = luminance > 0.52 ? WpfColor.FromRgb(15, 15, 15) : WpfColor.FromRgb(250, 250, 250);
                    }

                    return (bgColor, textColor);
                }
            }
            catch { }

            return (WpfColor.FromRgb(24, 24, 24), WpfColor.FromRgb(250, 250, 250));
        }

        private static OcrEngine? GetExactOcrEngine(string? langName)
        {
            if (string.IsNullOrWhiteSpace(langName) || langName.Equals("auto", StringComparison.OrdinalIgnoreCase))
                return null;

            string key = langName.Trim();
            return ExactEngineCache.GetOrAdd(key, k =>
            {
                try
                {
                    string tag = MapToLanguageTag(k);
                    var targetLang = new Language(tag);

                    if (OcrEngine.IsLanguageSupported(targetLang))
                        return OcrEngine.TryCreateFromLanguage(targetLang);

                    string prefix = tag.Split('-')[0];
                    var availableMatch = OcrEngine.AvailableRecognizerLanguages
                        .FirstOrDefault(l => l.LanguageTag.Equals(tag, StringComparison.OrdinalIgnoreCase) ||
                                             l.LanguageTag.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                                             l.LanguageTag.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase));

                    if (availableMatch != null)
                        return OcrEngine.TryCreateFromLanguage(availableMatch);
                }
                catch { }

                return null;
            });
        }

        private static OcrEngine? GetOcrEngine(string? langName)
        {
            string key = string.IsNullOrWhiteSpace(langName) ? "auto" : langName.Trim();
            return FallbackEngineCache.GetOrAdd(key, k =>
            {
                try
                {
                    if (k.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    {
                        var prof = OcrEngine.TryCreateFromUserProfileLanguages();
                        if (prof != null) return prof;
                        var firstLang = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                        if (firstLang != null) return OcrEngine.TryCreateFromLanguage(firstLang);
                        return null;
                    }

                    string tag = MapToLanguageTag(k);

                    var targetLang = new Language(tag);
                    if (OcrEngine.IsLanguageSupported(targetLang))
                    {
                        var engine = OcrEngine.TryCreateFromLanguage(targetLang);
                        if (engine != null) return engine;
                    }

                    string prefix = tag.Split('-')[0];
                    var availableMatch = OcrEngine.AvailableRecognizerLanguages
                        .FirstOrDefault(l => l.LanguageTag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

                    if (availableMatch != null)
                    {
                        var engine = OcrEngine.TryCreateFromLanguage(availableMatch);
                        if (engine != null) return engine;
                    }

                    var profileEngine = OcrEngine.TryCreateFromUserProfileLanguages();
                    if (profileEngine != null) return profileEngine;

                    var first = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                    if (first != null)
                        return OcrEngine.TryCreateFromLanguage(first);
                }
                catch { }

                return null;
            });
        }

        private static string MapToLanguageTag(string? langName)
        {
            if (string.IsNullOrWhiteSpace(langName))
                return "ru-RU";

            string trimmedName = langName.Trim();

            if (trimmedName.Contains('-'))
                return trimmedName;

            if (LanguageTagMap.TryGetValue(trimmedName, out var tag))
                return tag;

            if (LanguageDetector.IsSupportedCode(trimmedName) &&
                LanguageTagMap.TryGetValue(LanguageDetector.GetDisplayName(trimmedName), out var codeTag))
            {
                return codeTag;
            }

            int idx = langName.IndexOf(" (");
            if (idx > 0)
            {
                string shortName = langName.Substring(0, idx).Trim();
                if (LanguageTagMap.TryGetValue(shortName, out var shortTag))
                    return shortTag;
            }

            idx = langName.IndexOf(" [");
            if (idx > 0)
            {
                string shortName = langName.Substring(0, idx).Trim();
                if (LanguageTagMap.TryGetValue(shortName, out var shortTag))
                    return shortTag;
            }

            return "ru-RU";
        }

        private class RawOcrLine
        {
            public string Text { get; set; } = string.Empty;
            public double X { get; set; }
            public double Y { get; set; }
            public double Width { get; set; }
            public double Height { get; set; }
        }
    }
}
