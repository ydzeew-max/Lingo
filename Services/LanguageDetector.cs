using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Lingo.Services
{
    /// <summary>
    /// Result of lightweight language analysis.
    /// </summary>
    public readonly struct LanguageDetection
    {
        public LanguageDetection(string code, double score, double margin, bool isReliable, string[] candidates)
        {
            Code = code;
            Score = score;
            Margin = margin;
            IsReliable = isReliable;
            Candidates = candidates;
        }

        /// <summary>
        /// Detected language code when <see cref="IsReliable"/> is true; otherwise the
        /// documented fallback code (English). Always a concrete supported code, never "auto".
        /// </summary>
        public string Code { get; }

        /// <summary>Score of the best candidate. Used only for diagnostics/tests.</summary>
        public double Score { get; }

        /// <summary>Difference between the best and the second-best candidate.</summary>
        public double Margin { get; }

        /// <summary>True when the evidence is strong enough to translate without guessing.</summary>
        public bool IsReliable { get; }

        /// <summary>Ranked candidate codes. Latin-script results are ordered by score.</summary>
        public string[] Candidates { get; }
    }

    /// <summary>
    /// Small, allocation-light language detector for the languages that actually
    /// have offline dictionaries in this application:
    /// en, ru, de, fr, es, it, pt, nl, pl, tr, uk, ar, zh, ja, ko.
    ///
    /// It uses three cheap signals and no ML models or external dependencies:
    ///  1. Unicode script ranges (Cyrillic, Arabic, Han, Kana, Hangul);
    ///  2. a compact set of high-frequency function words per Latin language;
    ///  3. language-specific characters (ß, ñ, ã, ą, ğ, œ, ...).
    ///
    /// Short ambiguous Latin strings deliberately do not become "English" with
    /// high confidence. They are reported as unreliable and the caller chooses a
    /// controlled fallback.
    /// </summary>
    public static class LanguageDetector
    {
        public const string FallbackCode = "en";

        private static readonly string[] LatinLanguages = { "en", "de", "fr", "es", "it", "pt", "nl", "pl", "tr" };
        private static readonly string[] AllLanguages = { "en", "ru", "de", "fr", "es", "it", "pt", "nl", "pl", "tr", "uk", "ar", "zh", "ja", "ko" };

        private static readonly Dictionary<string, HashSet<string>> CommonWords = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, HashSet<string>> DistinctiveWords = new(StringComparer.Ordinal);

        static LanguageDetector()
        {
            AddCommon("en",
                "the a an and or but is are was were be been being to of in on at for with from by as it this that these those " +
                "i you he she we they my your his her our their not no yes do does did have has had will would can could should " +
                "what how why when where who there here hello hi hey thanks thank please good morning evening night day love " +
                "house water book world computer cat dog friend name time today tomorrow bye goodbye welcome sorry");

            AddCommon("de",
                "der die das den dem des ein eine einer eines einem einen und oder aber ist sind war waren sein nicht kein keine " +
                "ich du er sie es wir ihr mir mich dir dich uns euch mein dein sein unser euer mit von zu im in am an auf fur aus " +
                "bei nach vor uber unter als wie was wer wo wann warum ja nein danke bitte guten morgen tag hallo tschuss liebe " +
                "lieben welt haus wasser buch katze hund freund name zeit heute morgen willkommen entschuldigung geht gut sehr " +
                "auch noch nur schon kann haben habe hat hast bin bist mochte");

            AddCommon("fr",
                "le la les un une des du de et ou mais est sont etait etre avoir ai as avons avez ont je tu il elle on nous vous " +
                "ils elles me te se mon ma mes ton ta tes son sa ses notre votre leur a au aux en dans sur sous avec sans pour " +
                "par pas ne non oui que qui quoi comment pourquoi quand ou bonjour merci salut plait bonsoir bonne nuit amour " +
                "maison eau livre monde ordinateur chat chien ami nom temps aujourdhui demain bienvenue pardon tres beaucoup");

            AddCommon("es",
                "el la los las un una unos unas de del y o pero es son era ser estar estoy esta estan tengo tiene hay he has ha " +
                "hemos han yo tu el ella nosotros vosotros ellos ellas me te se mi tu su nuestro vuestro a al en con sin por " +
                "para sobre entre no si que quien como porque cuando donde hola gracias buenos buenas dias tardes noches adios " +
                "favor amor casa agua libro mundo computadora gato perro amigo nombre tiempo hoy manana bienvenido perdon quiero amo");

            AddCommon("it",
                "il lo la i gli le un una uno di del della dei delle e o ma sono era essere avere ho hai ha abbiamo avete hanno " +
                "io tu lui lei noi voi loro mi ti si mio tuo suo nostro vostro a al alla in con senza per su tra fra non si che " +
                "chi come perche quando dove ciao buongiorno grazie prego buonasera arrivederci amore casa acqua libro mondo " +
                "computer gatto cane amico nome tempo oggi domani benvenuto scusa amo stai sono questo questa");

            AddCommon("pt",
                "o a os as um uma uns umas de do da dos das e ou mas era ser estar estou esta estao tenho tem ha eu tu ele ela " +
                "nos vos eles elas me te se meu minha teu tua seu sua nosso nossa em no na com sem por para sobre entre nao sim " +
                "que quem como porque quando onde ola oi obrigado obrigada bom dia boa tarde noite tchau favor amor casa agua " +
                "livro mundo computador gato cachorro amigo nome tempo hoje amanha bemvindo desculpe voce amo muito");

            AddCommon("nl",
                "de het een en of maar is zijn was waren wezen hebben heb hebt heeft ik jij je hij zij ze wij we jullie mij me " +
                "mijn jouw zijn haar ons hun in op aan met van voor naar bij uit over onder niet geen ja nee dat dit die deze " +
                "wat wie hoe waarom wanneer waar hallo hoi goedemorgen dank bedankt alsjeblieft alstublieft liefde huis water " +
                "boek wereld computer kat hond vriend naam tijd vandaag morgen welkom sorry hou");

            AddCommon("pl",
                "i oraz lub ale jest sa by byc miec mam masz ma mamy macie maja ja ty on ona ono my wy oni one mnie cie sie moj " +
                "moja moje twoj twoja jego jej nasz wasz ich w we na z ze do od po pod nad przez dla bez przy o nie tak ze kto " +
                "co jak dlaczego kiedy gdzie czesc dzien dobry dziekuje prosze widzenia kocham ciebie milosc dom woda ksiazka " +
                "swiat komputer kot pies przyjaciel imie czas dzisiaj jutro witaj przepraszam");

            AddCommon("tr",
                "ve veya ama fakat bir bu su o da de mi mu var yok degil ben sen biz siz onlar benim senin onun bizim sizin " +
                "onlarin bana sana ona bize size onlara ne kim nasil neden nicin nerede zaman evet hayir merhaba gunaydin " +
                "tesekkur tesekkurler lutfen hosca kal seviyorum seni ev su kitap dunya bilgisayar kedi kopek arkadas isim " +
                "bugun yarin hosgeldin ozur iyi geceler");

            AddDistinctive("en", "hello hi hey thanks thank please goodbye welcome computer friend tomorrow");
            AddDistinctive("de", "danke bitte guten tschuss wiedersehen ich nicht und ist sind eine einen dein mein dich mir mich geht sehr auch");
            AddDistinctive("fr", "bonjour merci salut bonsoir revoir plait je vous nous dans avec pour pas les des une est sont aime");
            AddDistinctive("es", "hola gracias buenos buenas dias noches adios favor quiero nosotros ellos estas");
            AddDistinctive("it", "ciao buongiorno grazie prego buonasera arrivederci favore stai sono questo questa");
            AddDistinctive("pt", "ola obrigado obrigada voce nao tchau estou muito bom boa");
            AddDistinctive("nl", "goedemorgen dank bedankt alsjeblieft alstublieft ik het een van niet geen hoe jij wij jullie");
            AddDistinctive("pl", "czesc dzien dobry dziekuje prosze widzenia kocham oraz jest");
            AddDistinctive("tr", "merhaba gunaydin tesekkur tesekkurler lutfen seviyorum seni nasilsin evet hayir degil ve bir icin cok");
        }

        private static void AddCommon(string code, string words)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string word in words.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                set.Add(NormalizeWord(word));
            CommonWords[code] = set;
        }

        private static void AddDistinctive(string code, string words)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string word in words.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                set.Add(NormalizeWord(word));
            DistinctiveWords[code] = set;
        }

        public static bool IsSupportedCode(string? code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return false;

            foreach (string supported in AllLanguages)
            {
                if (supported.Equals(code.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static string Detect(string? text)
        {
            return Analyze(text).Code;
        }

        public static LanguageDetection Analyze(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return Unreliable("empty input");

            int cyrillic = 0;
            int ukrainian = 0;
            int russian = 0;
            int arabic = 0;
            int kana = 0;
            int hangul = 0;
            int han = 0;
            int latin = 0;
            int otherLetters = 0;

            foreach (char c in text)
            {
                if (c >= '\u0400' && c <= '\u04FF')
                {
                    cyrillic++;
                    if (c == 'і' || c == 'І' || c == 'ї' || c == 'Ї' ||
                        c == 'є' || c == 'Є' || c == 'ґ' || c == 'Ґ')
                    {
                        ukrainian++;
                    }
                    else if (c == 'ы' || c == 'Ы' || c == 'э' || c == 'Э' ||
                             c == 'ё' || c == 'Ё' || c == 'ъ' || c == 'Ъ')
                    {
                        russian++;
                    }
                }
                else if (c >= '\u3040' && c <= '\u30FF')
                {
                    kana++;
                }
                else if ((c >= '\uAC00' && c <= '\uD7AF') ||
                         (c >= '\u1100' && c <= '\u11FF') ||
                         (c >= '\u3130' && c <= '\u318F'))
                {
                    hangul++;
                }
                else if ((c >= '\u4E00' && c <= '\u9FFF') ||
                         (c >= '\u3400' && c <= '\u4DBF') ||
                         (c >= '\uF900' && c <= '\uFAFF'))
                {
                    han++;
                }
                else if (c >= '\u0600' && c <= '\u06FF')
                {
                    arabic++;
                }
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                {
                    latin++;
                }
                else if (char.IsLetter(c))
                {
                    otherLetters++;
                }
            }

            int totalLetters = cyrillic + arabic + kana + hangul + han + latin + otherLetters;
            if (totalLetters == 0)
                return Unreliable("no letters");

            // Japanese is the only script where kana is an unambiguous marker, but
            // one kana alone (or one kana in a mostly Latin text) is not enough.
            if (kana > 0)
            {
                int japanese = kana + han;
                bool enoughKana = kana >= 2 || (kana >= 1 && han >= 2);

                if (enoughKana && IsDominant(japanese, totalLetters))
                    return ScriptResult("ja", japanese);

                if (latin > japanese && IsDominant(latin, totalLetters))
                    return AnalyzeLatin(text);

                return AmbiguousScript(japanese, "ja", "zh", "ko", "en");
            }

            if (hangul > 0)
            {
                int korean = hangul + han;

                if (hangul >= 2 && IsDominant(korean, totalLetters))
                    return ScriptResult("ko", korean);

                if (latin > korean && IsDominant(latin, totalLetters))
                    return AnalyzeLatin(text);

                return AmbiguousScript(korean, "ko", "zh", "ja", "en");
            }

            if (han > 0)
            {
                // Han-only text cannot be reliably separated into Chinese and
                // Japanese (or Korean Hanja) without kana/hangul evidence.
                // Never claim reliable Chinese from shared Han characters alone.
                if (latin > han && IsDominant(latin, totalLetters))
                    return AnalyzeLatin(text);

                if (han >= 2 && IsDominant(han, totalLetters))
                    return AmbiguousScript(han, "zh", "ja");

                return AmbiguousScript(han, "zh", "ja", "en");
            }

            if (arabic > 0)
            {
                if (arabic >= 2 && IsDominant(arabic, totalLetters))
                    return ScriptResult("ar", arabic);

                if (latin > arabic && IsDominant(latin, totalLetters))
                    return AnalyzeLatin(text);

                return AmbiguousScript(arabic, "ar", "ru", "en");
            }

            if (cyrillic > 0)
            {
                if (cyrillic >= 2 && IsDominant(cyrillic, totalLetters))
                {
                    if (ukrainian > 0 && russian > 0)
                        return AmbiguousScript(cyrillic, "ru", "uk");

                    if (ukrainian > 0)
                        return ScriptResult("uk", cyrillic);

                    if (russian > 0)
                        return ScriptResult("ru", cyrillic);

                    // Russian and Ukrainian share almost the whole Cyrillic range.
                    // Without a language-specific letter there is no honest way to
                    // pick one with confidence, so let the caller try both.
                    return AmbiguousScript(cyrillic, "ru", "uk");
                }

                if (latin > cyrillic && IsDominant(latin, totalLetters))
                    return AnalyzeLatin(text);

                return AmbiguousScript(cyrillic, "ru", "uk", "en");
            }

            if (latin > 0)
                return AnalyzeLatin(text);

            return Unreliable("unsupported script");
        }

        private static bool IsDominant(int evidence, int totalLetters)
        {
            // At least two thirds of the letters must belong to the script.
            return evidence > 0 && (long)evidence * 3 >= (long)totalLetters * 2;
        }

        private static LanguageDetection ScriptResult(string code, int evidence)
        {
            double score = evidence;
            return new LanguageDetection(code, score, score, true, new[] { code });
        }

        private static LanguageDetection AmbiguousScript(int evidence, params string[] candidates)
        {
            return new LanguageDetection(FallbackCode, evidence, 0, false, candidates);
        }

        private static LanguageDetection Unreliable(string reason)
        {
            // The fallback remains English to preserve the previous user-visible
            // behaviour, but IsReliable=false makes the ambiguity explicit.
            return new LanguageDetection(FallbackCode, 0, 0, false, Array.Empty<string>());
        }

        private static LanguageDetection AnalyzeLatin(string text)
        {
            var tokens = Tokenize(text);
            if (tokens.Count == 0)
                return Unreliable("no Latin words");

            var scores = new double[LatinLanguages.Length];
            int letterCount = 0;
            for (int i = 0; i < LatinLanguages.Length; i++)
            {
                string lang = LatinLanguages[i];
                var common = CommonWords[lang];
                var distinctive = DistinctiveWords[lang];

                double score = 0;
                foreach (string raw in tokens)
                {
                    string word = NormalizeWord(raw);
                    if (word.Length == 0)
                        continue;

                    if (i == 0)
                        letterCount += word.Length;

                    if (distinctive.Contains(word))
                        score += 5;
                    else if (common.Contains(word))
                        score += 3;
                }
                scores[i] = score;
            }

            AddCharacterEvidence(text, scores);

            var ranked = new List<int>(LatinLanguages.Length);
            for (int i = 0; i < LatinLanguages.Length; i++)
                ranked.Add(i);

            ranked.Sort((a, b) =>
            {
                int byScore = scores[b].CompareTo(scores[a]);
                return byScore != 0 ? byScore : a.CompareTo(b); // fixed order for ties
            });

            int best = ranked[0];
            int second = ranked[1];
            double top = scores[best];
            double margin = top - scores[second];
            int tokenCount = tokens.Count;

            // Short strings need stronger evidence. This is what prevents every
            // Latin string from being silently classified as English. A single
            // character is never enough, even if it happens to be in a word list.
            bool reliable = letterCount >= 2 && (
                (tokenCount == 1 && top >= 5 && margin >= 3) ||
                (tokenCount >= 2 && top >= 6 && margin >= 1.5) ||
                (tokenCount >= 3 && top >= 4 && margin >= 2));

            var candidates = new string[LatinLanguages.Length];
            for (int i = 0; i < ranked.Count; i++)
                candidates[i] = LatinLanguages[ranked[i]];

            return new LanguageDetection(
                reliable ? LatinLanguages[best] : FallbackCode,
                top,
                margin,
                reliable,
                candidates);
        }

        private static void AddCharacterEvidence(string text, double[] scores)
        {
            foreach (char original in text)
            {
                if (original == 'İ')
                {
                    Add(scores, "tr", 4);
                    continue;
                }

                char c = char.ToLowerInvariant(original);
                switch (c)
                {
                    case 'ß': Add(scores, "de", 5); break;
                    case 'ä': Add(scores, "de", 2); break;
                    case 'ö': Add(scores, "de", 0.5); Add(scores, "tr", 0.5); break;
                    case 'ü': Add(scores, "de", 0.5); Add(scores, "tr", 0.5); Add(scores, "fr", 0.3); Add(scores, "es", 0.3); break;

                    case 'œ': Add(scores, "fr", 5); break;
                    case 'æ': Add(scores, "fr", 4); break;
                    case 'ÿ': Add(scores, "fr", 3); break;
                    case 'ë': Add(scores, "fr", 1); Add(scores, "nl", 1); break;
                    case 'ï': Add(scores, "fr", 1); Add(scores, "nl", 0.5); break;
                    case 'ê': Add(scores, "fr", 1); Add(scores, "pt", 0.5); break;
                    case 'â': Add(scores, "fr", 1); Add(scores, "pt", 0.5); break;
                    case 'î': Add(scores, "fr", 1); break;
                    case 'ô': Add(scores, "fr", 1); Add(scores, "pt", 1); break;
                    case 'û': Add(scores, "fr", 1); break;
                    case 'ù': Add(scores, "fr", 0.5); Add(scores, "it", 0.5); break;
                    case 'à': Add(scores, "fr", 0.5); Add(scores, "it", 0.5); Add(scores, "pt", 0.5); break;
                    case 'è': Add(scores, "fr", 0.5); Add(scores, "it", 0.5); break;
                    case 'é': Add(scores, "fr", 0.5); Add(scores, "es", 0.5); Add(scores, "pt", 0.5); Add(scores, "it", 0.5); break;
                    case 'ç': Add(scores, "fr", 1); Add(scores, "pt", 1); Add(scores, "tr", 1); break;

                    case 'ñ': Add(scores, "es", 5); break;
                    case '¿': Add(scores, "es", 5); break;
                    case '¡': Add(scores, "es", 5); break;
                    case 'í': Add(scores, "es", 0.5); Add(scores, "pt", 0.5); break;
                    case 'ó': Add(scores, "es", 0.5); Add(scores, "pt", 0.5); break;
                    case 'ú': Add(scores, "es", 0.5); Add(scores, "pt", 0.5); break;

                    case 'ã': Add(scores, "pt", 5); break;
                    case 'õ': Add(scores, "pt", 5); break;

                    case 'ì': Add(scores, "it", 2); break;
                    case 'ò': Add(scores, "it", 1); break;

                    case 'ą': Add(scores, "pl", 4); break;
                    case 'ć': Add(scores, "pl", 4); break;
                    case 'ę': Add(scores, "pl", 4); break;
                    case 'ł': Add(scores, "pl", 4); break;
                    case 'ń': Add(scores, "pl", 4); break;
                    case 'ś': Add(scores, "pl", 4); break;
                    case 'ź': Add(scores, "pl", 4); break;
                    case 'ż': Add(scores, "pl", 4); break;

                    case 'ğ': Add(scores, "tr", 4); break;
                    case 'ı': Add(scores, "tr", 3); break;
                    case 'ş': Add(scores, "tr", 4); break;
                }
            }

            if (text.IndexOf("ij", StringComparison.OrdinalIgnoreCase) >= 0)
                Add(scores, "nl", 2);

            if (text.IndexOf("gli", StringComparison.OrdinalIgnoreCase) >= 0)
                Add(scores, "it", 1.5);
        }

        private static void Add(double[] scores, string code, double value)
        {
            for (int i = 0; i < LatinLanguages.Length; i++)
            {
                if (LatinLanguages[i].Equals(code, StringComparison.Ordinal))
                {
                    scores[i] += value;
                    return;
                }
            }
        }

        private static List<string> Tokenize(string text)
        {
            var tokens = new List<string>();
            var current = new StringBuilder();

            foreach (char c in text)
            {
                if (char.IsLetter(c))
                {
                    current.Append(c);
                }
                else if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }

            if (current.Length > 0)
                tokens.Add(current.ToString());

            return tokens;
        }

        /// <summary>
        /// Lower-cases, removes diacritics and folds the few letters that do not
        /// decompose in Unicode (Polish ł, Turkish dotless ı, German ß).
        /// This lets OCR text with dropped accents still match function words.
        /// </summary>
        private static string NormalizeWord(string word)
        {
            if (string.IsNullOrEmpty(word))
                return string.Empty;

            var lowered = new StringBuilder(word.Length);
            foreach (char c in word.ToLowerInvariant())
            {
                switch (c)
                {
                    case 'ł': lowered.Append('l'); break;
                    case 'ı': lowered.Append('i'); break;
                    case 'ß': lowered.Append("ss"); break;
                    default: lowered.Append(c); break;
                }
            }

            string decomposed = lowered.ToString().Normalize(NormalizationForm.FormD);
            var result = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    result.Append(c);
            }
            return result.ToString().Normalize(NormalizationForm.FormC);
        }

        /// <summary>
        /// Maps an application display name (e.g. "Deutsch (Немецкий)") or a
        /// two-letter code to the internal code.
        /// </summary>
        public static string GetCode(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return FallbackCode;

            string clean = name.Trim();
            int bracket = clean.IndexOf(" (");
            if (bracket > 0) clean = clean.Substring(0, bracket).Trim();
            bracket = clean.IndexOf(" [");
            if (bracket > 0) clean = clean.Substring(0, bracket).Trim();

            string key = clean.ToLowerInvariant();
            return key switch
            {
                "en" or "english" => "en",
                "ru" or "russian" or "русский" => "ru",
                "de" or "german" or "deutsch" => "de",
                "fr" or "french" or "français" or "francais" => "fr",
                "es" or "spanish" or "español" or "espanol" => "es",
                "it" or "italian" or "italiano" => "it",
                "pt" or "portuguese" or "português" or "portugues" => "pt",
                "nl" or "dutch" or "nederlands" => "nl",
                "pl" or "polish" or "polski" => "pl",
                "tr" or "turkish" or "türkçe" or "turkce" => "tr",
                "uk" or "ukrainian" or "українська" => "uk",
                "ar" or "arabic" or "العربية" => "ar",
                "zh" or "chinese" or "中文" => "zh",
                "ja" or "japanese" or "日本語" => "ja",
                "ko" or "korean" or "한국어" => "ko",
                _ => FallbackCode
            };
        }

        /// <summary>
        /// Display names must match the strings used by the application's
        /// language combo boxes.
        /// </summary>
        public static string GetDisplayName(string? code)
        {
            return (code ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "ru" => "Русский",
                "en" => "English",
                "de" => "Deutsch (Немецкий)",
                "fr" => "Français (Французский)",
                "es" => "Español (Испанский)",
                "it" => "Italiano (Итальянский)",
                "zh" => "中文 (Китайский)",
                "ja" => "日本語 (Японский)",
                "ko" => "한국어 (Корейский)",
                "pt" => "Português (Португальский)",
                "tr" => "Türkçe (Турецкий)",
                "ar" => "العربية (Арабский)",
                "pl" => "Polski (Польский)",
                "uk" => "Українська (Украинский)",
                "nl" => "Nederlands (Нидерландский)",
                _ => "English"
            };
        }
    }
}
